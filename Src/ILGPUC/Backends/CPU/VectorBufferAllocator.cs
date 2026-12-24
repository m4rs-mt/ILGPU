// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: VectorBufferAllocator.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR;
using ILGPUC.IR.Analyses;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ILGPUC.Backends.CPU;

/// <summary>
/// Metadata describing pre-allocated buffer pool slots and their assignments.
/// </summary>
/// <param name="Slots">
/// Distinct pool slots: (elementType, slotIndex) pairs used by the launcher
/// to emit pool declarations (e.g., <c>var pool_float_0 = new float[simdWidth]</c>).
/// </param>
/// <param name="ValueAssignments">
/// Maps IR values to their pool parameter names (e.g., <c>"pool_float_0"</c>).
/// </param>
/// <param name="BroadcastAssignments">
/// Maps broadcast temp variable names (e.g., <c>"_bcast_tmp_3"</c>)
/// to their pool parameter names.
/// </param>
sealed record BufferPoolMetadata(
    List<(string ElementType, int SlotIndex)> Slots,
    Dictionary<Value, string> ValueAssignments,
    Dictionary<string, string> BroadcastAssignments);

/// <summary>
/// Performs SSA value liveness analysis and linear-scan register allocation
/// to assign vector buffer pool slots, minimizing total buffer count by
/// sharing storage for values with non-overlapping live ranges.
/// </summary>
sealed class VectorBufferAllocator
{
    /// <summary>
    /// True when <c>ILGPU_DUMP_POOL_STATS=1</c> is set, enabling a per-allocation
    /// dump of pool statistics to stderr. Like <c>ILGPUC_STATICFIELD_TRACE</c>,
    /// the variable is resolved once at type initialization, so flipping it
    /// mid-run has no effect; restarting the process is required.
    /// </summary>
    private static readonly bool DumpPoolStats =
        Environment.GetEnvironmentVariable("ILGPU_DUMP_POOL_STATS") == "1";

    private readonly Method _method;
    private readonly CodePlacement _codePlacement;
    private readonly VectorizationAnalysis _analysis;
    private readonly CPULanguageConfiguration _config;

    /// <summary>
    /// Constructs a new vector buffer allocator.
    /// </summary>
    public VectorBufferAllocator(
        Method method,
        CodePlacement codePlacement,
        VectorizationAnalysis analysis,
        CPULanguageConfiguration config)
    {
        _method = method;
        _codePlacement = codePlacement;
        _analysis = analysis;
        _config = config;
    }

    /// <summary>
    /// Runs liveness analysis and linear-scan allocation, returning pool metadata.
    /// </summary>
    public BufferPoolMetadata Allocate()
    {
        // Step 1: Build a linear position map for all values
        var positionMap = BuildPositionMap();

        // Step 2: Compute live intervals for vector buffer values
        int maxPosition = positionMap.Count > 0
            ? positionMap.Values.Max() : 0;
        var intervals = ComputeLiveIntervals(positionMap, maxPosition);

        // Step 3: Group by element type and run linear-scan allocation
        return LinearScanAllocate(intervals);
    }

    /// <summary>
    /// Assigns a sequential position number to every value by iterating blocks
    /// in reverse post order.
    /// </summary>
    private Dictionary<Value, int> BuildPositionMap()
    {
        var map = new Dictionary<Value, int>();
        int pos = 0;

        foreach (var block in _method.Blocks)
        {
            if (!_codePlacement.TryGetPlacedBlock(block, out var placedBlock))
                continue;

            for (int j = 0; j < placedBlock.Count; j++)
            {
                var value = placedBlock[j];
                map[value] = pos++;
            }
        }

        return map;
    }

    /// <summary>
    /// Represents a live interval for a buffer value or broadcast temporary.
    /// <paramref name="DefPos"/> retains the unadjusted definition position
    /// and <paramref name="PinInfo"/> names the pinning mechanism that
    /// stretched the interval towards <c>[0, maxPosition]</c> (<c>-</c> when
    /// unpinned); both feed only the pool-statistics dump, never allocation.
    /// </summary>
    private readonly record struct LiveInterval(
        string ElementType,
        int Start,
        int End,
        Value? Value,
        string? BroadcastName,
        int DefPos,
        string PinInfo);

    /// <summary>
    /// Computes live intervals for all non-scalar vector values that would
    /// normally be allocated as <c>new T[SIMDWidth]</c>.
    /// </summary>
    private List<LiveInterval> ComputeLiveIntervals(
        Dictionary<Value, int> positionMap,
        int maxPosition)
    {
        var intervals = new List<LiveInterval>();

        foreach (var block in _method.Blocks)
        {
            if (!_codePlacement.TryGetPlacedBlock(block, out var placedBlock))
                continue;

            for (int j = 0; j < placedBlock.Count; j++)
            {
                var value = placedBlock[j];

                // Apply the same skip logic as EmitVariableDeclarations
                if (!NeedsVectorBuffer(value))
                    continue;

                var elemType = GetElementType(value);
                if (elemType == null)
                    continue;

                int defPos = positionMap[value];
                int lastUse = ComputeLastUse(
                    value, positionMap, defPos, maxPosition);

                // Provenance bookkeeping for the pool-statistics dump only.
                // None of these branches alters the recorded bounds below.
                string pinInfo = lastUse >= maxPosition ? "last-use-ext" : "-";

                // For loop-carried phi values (multi-argument phis): extend
                // both start and end to cover the entire method. The
                // linear-scan allocator treats code as a single linear
                // sequence but loops re-execute header block values on
                // every iteration. Without extending the phi's range to
                // [0, maxPosition], header intermediates can reuse the
                // phi's buffer and clobber it mid-iteration.
                int effectiveStart = defPos;
                if (value is PhiValue phi2 && phi2.NumArguments > 1)
                {
                    effectiveStart = 0;
                    lastUse = maxPosition;
                    pinInfo = JoinPinInfo(pinInfo, "multi-arg-phi");
                }

                // Any value whose live range touches a loop keeps its slot for
                // the whole method.
                //
                // The position axis is flat, but execution is not: a loop
                // re-executes its header and body on every iteration. A slot
                // handed to a value defined inside the loop is rewritten on the
                // next iteration, so a loop-invariant value sharing that slot
                // (wordShift, bitShift, a base index) is destroyed before its
                // outstanding read inside the body ever happens. Only reserving
                // the slot outright is sound while the position axis stays flat.
                if (SpansLoopBoundary(value, block))
                {
                    effectiveStart = 0;
                    lastUse = maxPosition;
                    pinInfo = JoinPinInfo(pinInfo, "span-loop");
                }

                intervals.Add(new LiveInterval(
                    elemType, effectiveStart, lastUse, value, null,
                    defPos, pinInfo));

                // Check for broadcast temporaries
                var bcastName = GetBroadcastTempName(value);
                if (bcastName != null)
                {
                    var bcastElemType = GetBroadcastElementType(value);
                    if (bcastElemType != null)
                    {
                        // Broadcast temp is only used at the definition point
                        // (filled then immediately consumed by the operation)
                        intervals.Add(new LiveInterval(
                            bcastElemType, defPos, defPos, null, bcastName,
                            defPos, "-"));
                    }
                }
            }
        }

        return intervals;
    }

    /// <summary>
    /// Determines if a value needs a vector buffer (matches the logic in
    /// <see cref="CPUMethodEmitter.EmitVariableDeclarations"/>).
    /// </summary>
    private bool NeedsVectorBuffer(Value value)
    {
        if (value.Type is VoidType or KindType)
            return false;
        if (value is Parameter)
            return false;
        if (value is PrimitiveValue)
            return false;
        if (value is LoadElementAddress lea && IsLeaFusable(lea))
            return false;
        if (value is GroupIndexValue or SubGroupIndexValue
            or SubGroupLaneIndexValue)
            return false;
        if (value is Store)
            return false;
        if (value is PureValue && value.Uses.HasExactlyOne
            && _analysis.IsScalar(value))
            return false;
        if (_analysis.IsScalar(value) && value is
            (Load or BinaryArithmeticValue or CompareValue
             or GenericAtomic or ConvertValue))
            return false;

        // Only vector values with array allocations
        if (_analysis.IsScalar(value))
            return false;

        // Must be a type that gets allocated as T[]
        return value.Type is PrimitiveType
            || value is CompareValue
            || value.Type is PointerType;
    }

    /// <summary>
    /// Gets the element type name for a vector buffer value.
    /// </summary>
    private string? GetElementType(Value value)
    {
        if (value is CompareValue)
            return "bool";
        if (value.Type is PointerType)
            return "nint";
        if (value.Type is PrimitiveType pt)
            return _config.GetPrimitiveTypeName(pt.BasicValueType);
        return null;
    }

    /// <summary>
    /// Gets the broadcast temp variable name if this value needs one,
    /// or null if not.
    /// </summary>
    private string? GetBroadcastTempName(Value value)
    {
        if (value is BinaryArithmeticValue bin && !_analysis.IsScalar(bin))
        {
            bool lScalar = _analysis.IsScalar(bin.Left);
            bool rScalar = _analysis.IsScalar(bin.Right);
            if (lScalar != rScalar)
                return $"_bcast_{GetVarNameForValue(value)}";
        }
        else if (value is CompareValue cmp && !_analysis.IsScalar(cmp))
        {
            bool lScalar = _analysis.IsScalar(cmp.Left);
            bool rScalar = _analysis.IsScalar(cmp.Right);
            if (lScalar != rScalar)
                return $"_bcast_{GetVarNameForValue(value)}";
        }

        return null;
    }

    /// <summary>
    /// Gets the element type for a broadcast temporary.
    /// </summary>
    private string? GetBroadcastElementType(Value value)
    {
        if (value is BinaryArithmeticValue bin)
        {
            if (bin.Type is PrimitiveType pt)
                return _config.GetPrimitiveTypeName(pt.BasicValueType);
        }
        else if (value is CompareValue cmp)
        {
            // Broadcast temp uses the operand type, not bool
            if (cmp.Left.Type is PrimitiveType cpt)
                return _config.GetPrimitiveTypeName(cpt.BasicValueType);
            return "int";
        }

        return null;
    }

    /// <summary>
    /// Generates a stable variable name for a value (matches GenerationContext logic).
    /// </summary>
    private static string GetVarNameForValue(Value value) =>
        $"tmp_{value.Id}";

    /// <summary>
    /// Memoized membership test: does this block lie on a control-flow cycle?
    /// </summary>
    private readonly Dictionary<BasicBlock, bool> _cycleCache = new();

    /// <summary>
    /// Memoized existential owner scans, keyed by value. Each scan flattens
    /// the transitive use chain into the set of owning blocks it reaches and
    /// folds a boolean over that set, so the answer is independent of
    /// use-enumeration order and safe to cache across the whole pass.
    /// </summary>
    private readonly Dictionary<Value, bool> _mayCrossCycleCache = new();

    /// <summary>
    /// Memoized loop-header reachability scans, keyed by value. Order-
    /// independent for the same reason as <see cref="_mayCrossCycleCache"/>.
    /// </summary>
    private readonly Dictionary<Value, bool> _mayReachHeaderCache = new();

    /// <summary>
    /// True when the value is defined or used on the far side of a loop
    /// boundary, meaning its slot has to survive a loop re-entry.
    /// </summary>
    private bool SpansLoopBoundary(Value value, BasicBlock defBlock)
    {
        if (BlockInCycle(defBlock))
            return true;

        foreach (var use in value.Uses)
        {
            // A use may sit behind a chain of pure values; walk to every
            // reachable owner. Pinning when any owner lies on a cycle, or when
            // no owner can be attributed, keeps the live range honest: assuming
            // the value dies inside the loop would shorten it on nothing but an
            // enumeration-order accident.
            if (MayCrossCycle(use.Target))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A block lies on a cycle exactly when it is reachable from one of its
    /// own successors, which is also the condition for the block to execute
    /// more than once.
    /// </summary>
    private bool BlockInCycle(BasicBlock block)
    {
        if (_cycleCache.TryGetValue(block, out bool cached))
            return cached;

        bool found = false;

        // Depth-first walk back to the seed block. The visited set doubles as
        // the terminator: a cyclic CFG would otherwise spin forever.
        var visited = new HashSet<BasicBlock>();
        var stack = new List<BasicBlock>();
        foreach (var succ in block.Successors)
        {
            if (ReferenceEquals(succ, block))
                found = true;
            visited.Add(succ);
            stack.Add(succ);
        }

        bool result = found;
        while (!result && stack.Count > 0)
        {
            int lastIndex = stack.Count - 1;
            var current = stack[lastIndex];
            stack.RemoveAt(lastIndex);
            foreach (var next in current.Successors)
            {
                if (ReferenceEquals(next, block))
                {
                    result = true;
                    break;
                }
                if (visited.Add(next))
                    stack.Add(next);
            }
        }

        _cycleCache[block] = result;
        return result;
    }

    /// <summary>
    /// Existential owner scan: does this value's slot have to survive a loop
    /// re-entry? Where the former single-owner lookup answered with whichever
    /// block came first in use-enumeration order, this folds over EVERY
    /// transitively-reachable owner. The flattened owner set is independent of
    /// use-enumeration order, so the result is safe to memoize across the
    /// whole allocation pass.
    /// </summary>
    /// <remarks>
    /// The walk is unbounded but terminating: a visited set expands every
    /// value at most once, so diamond-shaped use chains cost linear time
    /// instead of re-walking each interleaving. A hop limit would be
    /// arbitrary: a chain of pure values is only as long as the expression it
    /// belongs to, and cutting it short reports a legitimately-owned value as
    /// unowned, which shortens its live range and recycles its slot
    /// underneath the very consumer that still reads it.
    /// </remarks>
    private bool MayCrossCycle(Value value)
    {
        if (!_mayCrossCycleCache.TryGetValue(value, out bool crosses))
        {
            var owners = new List<BasicBlock>();
            CollectOwningBlocks(value, [], owners);

            crosses = owners.Count == 0;
            foreach (var block in owners)
            {
                if (BlockInCycle(block))
                {
                    crosses = true;
                    break;
                }
            }
            _mayCrossCycleCache[value] = crosses;
        }
        return crosses;
    }

    /// <summary>
    /// Flattens the transitive use chain rooted at <paramref name="value"/>
    /// into the blocks that own it. Descends through pure values only — both a
    /// BasicBlockValue and a bare BasicBlock met through a use chain are owners
    /// and leaves, so neither is walked into — and marks visited values
    /// permanently, so cyclic use graphs terminate and diamond-shaped chains
    /// expand once per node rather than once per interleaving.
    /// </summary>
    private static void CollectOwningBlocks(
        Value value, HashSet<Value> seen, List<BasicBlock> owners)
    {
        if (!seen.Add(value))
            return;

        if (value is BasicBlockValue bbv)
        {
            owners.Add(bbv.BasicBlock);
            return;
        }

        // BasicBlock is a SIBLING of BasicBlockValue, not a subclass: a use
        // chain arriving at a block did so through a block-owned slot (typically
        // a conditional termination). Attribute the block itself as the owner —
        // the value's liveness spans exactly that block's execution — instead
        // of descending into the block's own phis, which consume other values
        // and would misattribute ownership or leave the set empty.
        if (value is BasicBlock block)
        {
            owners.Add(block);
            return;
        }

        foreach (var u in value.Uses)
            CollectOwningBlocks(u.Target, seen, owners);
    }

    /// <summary>
    /// Existential loop-header scan: is any transitively-reachable owner of
    /// this value a loop header? Like <see cref="MayCrossCycle"/> it folds
    /// over every reachable owner instead of trusting the first one
    /// encountered, so the answer no longer hinges on use-enumeration order.
    /// Unlike the cycle-crossing scan, an unattributable use extends no live
    /// range here rather than forcing a pin.
    /// </summary>
    private bool MayReachLoopHeader(Value value)
    {
        if (!_mayReachHeaderCache.TryGetValue(value, out bool reaches))
        {
            var owners = new List<BasicBlock>();
            CollectOwningBlocks(value, [], owners);

            reaches = false;
            foreach (var block in owners)
            {
                if (IsLoopHeader(block))
                {
                    reaches = true;
                    break;
                }
            }
            _mayReachHeaderCache[value] = reaches;
        }
        return reaches;
    }

    /// <summary>
    /// True when a block is a loop header: one of its successors' successors
    /// points back to it, marking a back-edge that re-emits the header on every
    /// iteration.
    /// </summary>
    /// <remarks>
    /// Deliberately narrower than <see cref="BlockInCycle"/>: this two-hop
    /// back-edge test recognizes loop headers for live-range extension, while
    /// BlockInCycle recognizes membership in any cycle for boundary-spanning
    /// pinning. A block on a longer cycle is thus pinned by the latter but
    /// not treated as a header by the former. The asymmetry predates the
    /// existential-scan consolidation and is deliberately preserved: pinning
    /// is the safety net, header recognition only widens live ranges.
    /// </remarks>
    private static bool IsLoopHeader(BasicBlock block)
    {
        foreach (var succ in block.Successors)
        {
            foreach (var succSucc in succ.Successors)
            {
                if (succSucc == block)
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Computes the last use position for a value by scanning its uses.
    /// For phi values (loop-carried variables), also includes the positions
    /// of the phi's source values so the live range covers the full loop body
    /// including back-edge updates.
    /// </summary>
    private int ComputeLastUse(
        Value value,
        Dictionary<Value, int> positionMap,
        int defPos,
        int maxPosition)
    {
        int lastUse = defPos;

        foreach (var use in value.Uses)
        {
            if (positionMap.TryGetValue(use.Target, out int usePos))
            {
                if (usePos > lastUse)
                    lastUse = usePos;
            }

            // Fusable LEAs are inlined into their consuming Load/Store.
            // The value feeding into the LEA is needed until that
            // Load/Store executes — follow through to LEA consumers.
            if (use.Target is LoadElementAddress lea)
            {
                foreach (var leaUse in lea.Uses)
                {
                    if (positionMap.TryGetValue(leaUse.Target, out int leaUsePos)
                        && leaUsePos > lastUse)
                    {
                        lastUse = leaUsePos;
                    }
                }
            }

            // PureValues that are not in the position map (scalar single-use
            // values skipped by NeedsVectorBuffer) still consume their operands.
            // Follow through transitive PureValue uses to find the ultimate
            // positioned consumer so the operand's pool slot isn't freed early.
            if (!positionMap.ContainsKey(use.Target) && use.Target is PureValue pv)
            {
                int transitive = ComputeTransitiveLastUse(
                    pv, positionMap, lastUse);
                if (transitive > lastUse)
                    lastUse = transitive;
            }

            // BasicBlock termination values (branch conditions, return values)
            // are children of the BasicBlock, which isn't in the position map.
            // Extend the live range to the block's maximum positioned value.
            if (use.Target is BasicBlock bb)
            {
                // Find the last positioned value in this block
                foreach (var bbUse in bb.Uses)
                {
                    if (positionMap.TryGetValue(bbUse.Target, out int bbUsePos)
                        && bbUsePos > lastUse)
                    {
                        lastUse = bbUsePos;
                    }
                }
                // If no positioned uses found but the block has values,
                // use maxPosition as a safe upper bound
                if (lastUse == defPos)
                    lastUse = maxPosition;
            }
        }

        // For PhiValue: extend the live range to include the positions of
        // all phi source values. In loops, the back-edge source (e.g.
        // i+step) is at a later position in the loop body. Without this,
        // the allocator may reuse the phi's buffer for intermediate header
        // values that execute before the back-edge update.
        if (value is PhiValue phi)
        {
            for (int i = 0; i < phi.NumArguments; i++)
            {
                var src = phi.Arguments[i];
                if (positionMap.TryGetValue(src, out int srcPos))
                {
                    if (srcPos > lastUse)
                        lastUse = srcPos;
                }
            }
        }

        // If this value is a source argument of a multi-argument phi
        // (loop-carried), extend the live range to the maximum position.
        // The loop handler emits back-edge Selects that read this value
        // AFTER all header block values have been emitted, but those
        // Selects are not in the position map. Extending to maxPosition
        // ensures the buffer isn't reused by later header values (like
        // comparison broadcasts) before the Select consumes it.
        foreach (var use in value.Uses)
        {
            if (use.Target is PhiValue usePhi && usePhi.NumArguments > 1)
            {
                lastUse = maxPosition;
                break;
            }
        }

        // If this value is used by a value in a loop header block
        // (a block that has a back-edge: one of its successors'
        // successors points back to itself), the header is re-emitted
        // on each loop iteration. The value must survive the entire
        // loop to remain valid across re-emissions.
        if (lastUse < maxPosition)
        {
            // Fold over every reachable owner: if ANY of them is a loop header
            // the value survives the whole loop. Trusting only the first owner
            // found would truncate the range whenever a competing owner sorts
            // ahead of the header in use-enumeration order.
            foreach (var use in value.Uses)
            {
                if (MayReachLoopHeader(use.Target))
                {
                    lastUse = maxPosition;
                    break;
                }
            }
        }

        return lastUse;
    }

    /// <summary>
    /// Follows PureValue use chains to find the maximum position of the
    /// ultimate positioned consumer. PureValues that are not in the position
    /// map (e.g., scalar single-use values) create invisible gaps in the use
    /// chain — without this follow-through, the operand's live range ends
    /// too early and its pool slot is reused prematurely.
    /// </summary>
    private static int ComputeTransitiveLastUse(
        PureValue pv,
        Dictionary<Value, int> positionMap,
        int fallback,
        int depth = 8)
    {
        if (depth <= 0)
            return fallback;

        int result = fallback;
        foreach (var use in pv.Uses)
        {
            if (positionMap.TryGetValue(use.Target, out int pos))
            {
                if (pos > result)
                    result = pos;
            }
            else if (use.Target is PureValue childPv)
            {
                int childPos = ComputeTransitiveLastUse(
                    childPv, positionMap, fallback, depth - 1);
                if (childPos > result)
                    result = childPos;
            }
        }
        return result;
    }

    /// <summary>
    /// Joins two pin-info fragments with '+', collapsing '-' markers so the
    /// dump prints '<c>-</c>' only when no mechanism pinned the interval.
    /// </summary>
    private static string JoinPinInfo(string left, string addition)
    {
        if (left == "-" || left.Length == 0)
            return addition;
        return left + "+" + addition;
    }

    /// <summary>
    /// Runs linear-scan allocation: groups intervals by element type,
    /// sorts by start position (descending end position breaking ties),
    /// and assigns each interval to the tightest fitting free slot.
    /// </summary>
    private BufferPoolMetadata LinearScanAllocate(List<LiveInterval> intervals)
    {
        var slotSet = new HashSet<(string, int)>();
        var valueAssignments = new Dictionary<Value, string>();
        var broadcastAssignments = new Dictionary<string, string>();

        // Statistics collected purely for the optional pool-stats dump. Left
        // unallocated until the first entry proves the dump is on, so the
        // default path pays neither the collections nor their growth.
        List<(LiveInterval Interval, int Slot)>? dumpEntries = null;
        Dictionary<(string, int), int>? slotOccupancy = null;

        // Group by element type. Within a group, intervals are processed in
        // increasing START order; END DESCENDING is only a tie-break among
        // intervals that start at the same position, letting the longer of two
        // co-starters claim the roomier slot.
        var groups = intervals
            .GroupBy(i => i.ElementType)
            .ToDictionary(g => g.Key,
                g => g.OrderBy(i => i.Start)
                      .ThenByDescending(i => i.End)
                      .ToList());

        foreach (var (elemType, sortedIntervals) in groups)
        {
            // Each slot tracks its last end position
            var slotEnds = new List<int>();

            foreach (var interval in sortedIntervals)
            {
                // Among slots whose last interval ended strictly before this
                // one starts, pick the one that ended latest (best fit: the
                // smallest gap, leaving looser slots for longer intervals).
                // Strict inequality is required because broadcast temps
                // (which write to the slot) are emitted at the same position
                // as the operation that uses the previous slot value.
                // Equality would allow the broadcast to overwrite data that
                // hasn't been consumed yet.
                int assignedSlot = -1;
                for (int s = 0; s < slotEnds.Count; s++)
                {
                    if (slotEnds[s] < interval.Start &&
                        (assignedSlot < 0 || slotEnds[s] > slotEnds[assignedSlot]))
                    {
                        assignedSlot = s;
                    }
                }

                if (assignedSlot >= 0)
                    slotEnds[assignedSlot] = interval.End;

                if (assignedSlot < 0)
                {
                    assignedSlot = slotEnds.Count;
                    slotEnds.Add(interval.End);
                }

                var poolName = $"pool_{elemType}_{assignedSlot}";
                slotSet.Add((elemType, assignedSlot));

                if (interval.Value != null)
                    valueAssignments[interval.Value] = poolName;
                if (interval.BroadcastName != null)
                    broadcastAssignments[interval.BroadcastName] = poolName;

                // Only pay for bookkeeping nobody reads unless the dump is on.
                if (DumpPoolStats)
                {
                    dumpEntries ??= [];
                    slotOccupancy ??= [];
                    dumpEntries.Add((interval, assignedSlot));
                    slotOccupancy[(elemType, assignedSlot)] =
                        slotOccupancy.GetValueOrDefault((elemType, assignedSlot)) + 1;
                }
            }
        }

        var slots = slotSet
            .OrderBy(s => s.Item1)
            .ThenBy(s => s.Item2)
            .ToList();

        if (DumpPoolStats)
            // The collections stay null when no assignment ever ran; substitute
            // empties so the dump cannot NRE on a method with zero intervals.
            DumpPoolStatistics(dumpEntries ?? [], slotOccupancy ?? [], slots.Count);

        return new BufferPoolMetadata(slots, valueAssignments, broadcastAssignments);
    }

    /// <summary>
    /// Writes a per-value and per-method summary of the pool allocation to
    /// stderr. Diagnostics only: runs after every slot assignment has been
    /// decided, so it cannot perturb the allocation outcome.
    /// </summary>
    private void DumpPoolStatistics(
        List<(LiveInterval Interval, int Slot)> dumpEntries,
        Dictionary<(string, int), int> slotOccupancy,
        int slotCount)
    {
        foreach (var (interval, slot) in dumpEntries)
        {
            var ident = interval.Value != null
                ? interval.Value.GetType().Name + ":" +
                  interval.Value.ToReferenceString()
                : "broadcast:" + interval.BroadcastName;
            // Null-propagate the block too: a synthetic value can legitimately
            // arrive without one, and the outer `as` guard only protects the
            // cast, not the member access behind it.
            var defBlock = (interval.Value as BasicBlockValue)
                ?.BasicBlock?.Name ?? "?";

            Console.Error.WriteLine(
                $"[pool-stats] {_method.Name}: {ident} " +
                $"elem={interval.ElementType} block={defBlock} " +
                $"def-pos={interval.DefPos} last-use={interval.End} " +
                $"start={interval.Start} pinned={interval.PinInfo} " +
                $"slot={slot}");
        }

        // BufferPool.Clear emits one Array.Clear per distinct slot, so the
        // clear count is the slot count and is unaffected by sharing; a slot
        // hosting several intervals saves an allocation, not a clear.
        int reusedSlots = slotOccupancy.Values.Sum(n => Math.Max(0, n - 1));

        // Count only real values. Broadcast temporaries occupy slots too, but
        // they are not program values and the per-entry lines above label them
        // separately, so folding them in here would inflate the total.
        int valueCount = dumpEntries.Count(e => e.Interval.Value is not null);

        Console.Error.WriteLine(
            $"[pool-stats] {_method.Name}: SUMMARY values={valueCount} " +
            $"slots={slotCount} reused={reusedSlots} " +
            $"array-clears={slotCount}");
    }

    /// <summary>
    /// Returns true if a LoadElementAddress is only consumed by Load/Store.
    /// </summary>
    private static bool IsLeaFusable(LoadElementAddress lea)
    {
        foreach (var use in lea.Uses)
        {
            if (use.Target is not (Load or Store))
                return false;
        }
        return true;
    }
}
