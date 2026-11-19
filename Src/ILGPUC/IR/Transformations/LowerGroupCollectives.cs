// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LowerGroupCollectives.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime;
using ILGPU.Util;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using System;
using System.Runtime.CompilerServices;

namespace ILGPUC.IR.Transformations;

/// <summary>
/// Lowers <see cref="GroupReduce"/> and <see cref="GroupScan"/> nodes into
/// sequences of shared memory allocation, warp-level reduction, barriers,
/// and cross-warp combining. The produced <see cref="WarpReduce"/> and
/// <see cref="WarpScan"/> nodes are subsequently lowered to shuffle
/// sequences by <see cref="LowerWarpCollectives"/>.
///
/// Must run after <see cref="AcceleratorSpecializer"/> (warp size known).
///
/// <para>
/// Algorithm of a group reduction (3 barriers, no conditional stores, no
/// atomics):
/// <list type="number">
/// <item>Allocate a slot for every warp of the largest group, init all to
/// identity via benign race</item>
/// <item>Barrier</item>
/// <item>Per-warp AllReduce; all lanes store result to shared[warpIdx]</item>
/// <item>Barrier</item>
/// <item>Each lane combines the slots laneIdx, laneIdx + warpDim, ...</item>
/// <item>Barrier</item>
/// <item>Warp reduce across the results</item>
/// </list>
/// </para>
/// <para>
/// A group can have more warps than a warp has lanes, such as 1024 threads in
/// warps of 8 or 16 lanes on OpenCL devices, so every lane combines one slot per
/// round, and the slots of all rounds cover the warps of the largest group of
/// the target. If the warp size is unknown at compile time, the rounds assume
/// warps of at least <see cref="MinUnknownWarpSize"/> lanes, and further lanes
/// take part with the identity.
/// </para>
/// <para>
/// Only the result of the first warp is complete: a last warp with fewer lanes
/// than the group has warps reads only some of the slots. A group all-reduce,
/// a group scan and a group radix sort therefore let the first warp publish
/// its results to a second set of slots, and every thread reads the slot of
/// its warp after one more barrier.
/// </para>
/// <para>
/// Each call site allocates its own shared global, which the next call from
/// the same call site, such as in the next iteration of a loop, reuses. The
/// final barrier keeps a fast warp from storing the identity of that call to
/// a slot that a slower warp has not read yet.
/// </para>
/// </summary>
/// <param name="args">The transformation args.</param>
/// <param name="specification">The target architecture specification.</param>
sealed class LowerGroupCollectives(
    TransformationArgs args,
    ArchitectureSpecification specification) : Transformation(args)
{
    /// <summary>
    /// The number of lanes of a warp that the lowering assumes if the warp size
    /// is unknown at compile time, such as the sub-group size of an OpenCL
    /// device, which its driver picks: the smallest sub-group size of the Intel
    /// GPUs.
    /// </summary>
    private const int MinUnknownWarpSize = 8;

    /// <summary>
    /// The number of lanes of a warp that combine the per-warp slots.
    /// </summary>
    private readonly int _lanes = GetLanes(specification);

    /// <summary>
    /// True if the warp size is unknown at compile time, so that a warp may
    /// have more lanes than <see cref="_lanes"/>.
    /// </summary>
    private readonly bool _masksLanes = !specification.WarpSize.HasValue;

    /// <summary>
    /// The number of per-warp slots that every lane combines.
    /// </summary>
    private readonly int _rounds = GetRounds(specification);

    /// <summary>
    /// The number of per-warp slots: one per lane and round, which covers every
    /// warp of the largest group of the target.
    /// </summary>
    private readonly int _scratchSlots =
        GetRounds(specification) * GetLanes(specification);

    /// <summary>
    /// Returns the number of lanes of a warp that combine the per-warp slots.
    /// </summary>
    private static int GetLanes(ArchitectureSpecification specification) =>
        specification.WarpSize ?? MinUnknownWarpSize;

    /// <summary>
    /// Returns the number of per-warp slots that every lane combines, so that
    /// the lanes of a warp cover every warp of the largest group of the target.
    /// </summary>
    private static int GetRounds(ArchitectureSpecification specification)
    {
        int lanes = GetLanes(specification);
        int maxWarps =
            (specification.MaxNumThreadsPerGroup + lanes - 1) / lanes;
        return Math.Max((maxWarps + lanes - 1) / lanes, 1);
    }

    /// <summary>
    /// Maps IR values that need lowering.
    /// </summary>
    protected override void OnMap(ModuleTransform transform)
    {
        base.OnMap(transform);

        DeferBlockValueMapping = true;
        MapBasicBlockValue<GroupReduce>(LowerReduce);
        MapBasicBlockValue<GroupScan>(LowerScan);
        MapBasicBlockValue<GroupRadixSort>(LowerRadixSort);
        MapBasicBlockValue<PredicateBarrier>(LowerPredicateBarrier);
        MapBasicBlockValue<Broadcast>(LowerBroadcast);
    }

    /// <summary>
    /// Lowers a group-level <see cref="Broadcast"/> on backends without a
    /// native group broadcast (CUDA, ROCm and Metal): every warp shuffles the
    /// value of the lane matching the origin's lane, stores it to
    /// shared[warpIdx], and all threads read the slot of the origin's warp.
    /// </summary>
    private Value? LowerBroadcast(
        BasicBlockTransform transform,
        Broadcast broadcast)
    {
        if (broadcast.Kind != BroadcastKind.GroupLevel ||
            specification.AcceleratorType is not (AcceleratorType.Cuda or
                AcceleratorType.ROCm or AcceleratorType.Metal))
        {
            return broadcast;
        }

        var location = broadcast.Location;
        var variable = transform.Rewrite(broadcast.Variable).AsNotNull();
        var origin = transform.Rewrite(broadcast.Origin).AsNotNull();
        var warpIdx = transform.CreateSubGroupIndexValue(location);
        var warpDim = transform.CreateSubGroupDimensionValue(location);
        var originWarp = transform.CreateArithmetic(
            location,
            origin,
            warpDim,
            BinaryArithmeticKind.Div).AsNotNull();
        var originLane = transform.CreateArithmetic(
            location,
            origin,
            warpDim,
            BinaryArithmeticKind.Rem).AsNotNull();

        // One slot per warp of the group
        var slots = transform.CreatePrimitiveValue(location, _scratchSlots);
        var sharedGlobal = transform.ModuleBuilder.CreateGlobal(
            location,
            variable.Type,
            MemoryAddressSpace.Shared,
            slots);
        var view = transform.CreateNewView(location, sharedGlobal, slots).AsNotNull();

        // All lanes of a warp store the same value to its slot
        var warpValue = transform.CreateShuffle(
            location,
            variable,
            originLane,
            ShuffleKind.Generic).AsNotNull();
        var storeAddr = transform.CreateLoadElementAddress(
            location,
            view,
            warpIdx).AsNotNull();
        transform.CreateStore(location, storeAddr, warpValue);
        transform.CreateBarrier(location, BarrierKind.GroupLevel);

        var readAddr = transform.CreateLoadElementAddress(
            location,
            view,
            originWarp).AsNotNull();
        var result = transform.CreateLoad(location, readAddr).AsNotNull();

        // A later broadcast from the same call site, such as in the next
        // iteration of a loop, must not overwrite the slots before they are read
        transform.CreateBarrier(location, BarrierKind.GroupLevel);
        return result;
    }

    /// <summary>
    /// Lowers a <see cref="GroupReduce"/> to shared memory + warp reduce
    /// + barrier sequences.
    /// </summary>
    private Value? LowerReduce(
        BasicBlockTransform transform,
        GroupReduce reduce)
    {
        if (!reduce.HasIntrinsicOperation)
            throw CollectiveDiagnostics.UnsupportedOperation(reduce);

        return CreateGroupReduce(
            transform,
            reduce.Location,
            transform.Rewrite(reduce.Variable).AsNotNull(),
            transform.Rewrite(reduce.Identity).AsNotNull(),
            reduce.IntrinsicOp!.Value,
            reduce.IntrinsicFlags,
            reduce.Kind == GroupReduceKind.AllReduce);
    }

    /// <summary>
    /// Lowers a group-level <see cref="PredicateBarrier"/> on backends without
    /// a native group vote (Metal) to a group all-reduce over the predicate,
    /// which ends with a barrier. A predicate barrier whose result is unused is
    /// lowered to the barrier alone.
    /// </summary>
    private Value? LowerPredicateBarrier(
        BasicBlockTransform transform,
        PredicateBarrier barrier)
    {
        if (barrier.Kind != PredicateBarrierKind.GroupLevel ||
            specification.AcceleratorType != AcceleratorType.Metal)
        {
            return barrier;
        }

        var location = barrier.Location;
        if (!barrier.HasUses)
        {
            // A discarded result needs only the barrier
            transform.CreateBarrier(location, BarrierKind.GroupLevel);
            return barrier.PredicateKind == PredicateBarrierPredicateKind.PopCount
                ? transform.CreatePrimitiveValue(location, 0)
                : transform.CreatePrimitiveValue(location, false);
        }

        var predicate = transform.Rewrite(barrier.Predicate).AsNotNull();
        var one = transform.CreatePrimitiveValue(location, 1);
        var zero = transform.CreatePrimitiveValue(location, 0);
        var data = transform.CreatePredicate(location, predicate, one, zero)
            .AsNotNull();

        var (op, identity) = barrier.PredicateKind switch
        {
            PredicateBarrierPredicateKind.PopCount =>
                (BinaryArithmeticKind.Add, zero),
            PredicateBarrierPredicateKind.And =>
                (BinaryArithmeticKind.Min, one),
            _ => (BinaryArithmeticKind.Max, zero),
        };
        // The barrier that ends the group reduction synchronizes all threads of
        // the group, as a predicate barrier does
        var result = CreateGroupReduce(
            transform,
            location,
            data,
            identity,
            op,
            ArithmeticFlags.None,
            allReduce: true);

        return barrier.PredicateKind == PredicateBarrierPredicateKind.PopCount
            ? result
            : transform.CreateCompare(
                location,
                result,
                zero,
                CompareKind.NotEqual).AsNotNull();
    }

    /// <summary>
    /// Emits a group reduction of <paramref name="data"/> using shared memory,
    /// warp reductions and barriers, which reduce with the operation and its
    /// flags.
    /// </summary>
    private Value CreateGroupReduce(
        BasicBlockTransform transform,
        Location location,
        Value data,
        Value identity,
        BinaryArithmeticKind op,
        ArithmeticFlags flags,
        bool allReduce)
    {
        // Obtain thread indices
        var laneIdx = transform.CreateSubGroupLaneIndexValue(location);
        var warpIdx = transform.CreateSubGroupIndexValue(location);

        // --- Shared memory allocation ---
        var view = CreateScratchView(transform, location, data.Type, allReduce);

        // --- Step 0: Initialize all slots to identity ---
        // Each thread writes identity to the slots of its lane.
        // Multiple warps write the same value to the same slot = benign
        // race on SIMT architectures (all writers agree on value).
        var laneSlot = CreateLaneSlot(transform, location, laneIdx);
        InitializeWarpSlots(transform, location, view, laneSlot, identity);
        transform.CreateBarrier(location, BarrierKind.GroupLevel);

        // --- Step 1: Per-warp AllReduce ---
        // All lanes in each warp get their warp's aggregated result.
        var warpResult = transform.CreateWarpReduce(
            location, data, op, flags, WarpReduceKind.AllReduce).AsNotNull();

        // --- Step 2: Store per-warp result ---
        // All lanes in a warp store the same value to shared[warpIdx].
        // Identical stores to the same address = safe on SIMT.
        var storeAddr = transform.CreateLoadElementAddress(
            location,
            view,
            warpIdx).AsNotNull();
        transform.CreateStore(location, storeAddr, warpResult);
        transform.CreateBarrier(location, BarrierKind.GroupLevel);

        // --- Step 3: Final reduce across per-warp results ---
        // Each thread combines the slots of its lane:
        //   slot < numWarps → reads a real warp result
        //   slot >= numWarps → reads identity (from step 0, not overwritten)
        // WarpReduce combines them; identity in unused slots is neutral. The
        // first warp has a lane for every slot, so only its result is complete.
        var slots = LoadWarpSlots(
            transform,
            location,
            view,
            laneIdx,
            laneSlot,
            identity);
        var val = slots[0];
        for (int round = 1; round < slots.Length; ++round)
        {
            val = transform.CreateArithmetic(
                location,
                val,
                slots[round],
                op,
                flags).AsNotNull();
        }

        if (!allReduce)
        {
            // The next reduce from this call site, such as in the next iteration
            // of a loop, must not overwrite the slots before all warps have read
            // them
            transform.CreateBarrier(location, BarrierKind.GroupLevel);

            // Only the first thread needs the result
            return transform.CreateWarpReduce(
                location,
                val,
                op,
                flags,
                WarpReduceKind.Reduce).AsNotNull();
        }

        var total = transform.CreateWarpReduce(
            location,
            val,
            op,
            flags,
            WarpReduceKind.AllReduce).AsNotNull();

        // --- Step 4: The first warp publishes the total to all warps ---
        var totals = new Value[_rounds];
        Array.Fill(totals, total);
        var result = PublishFromFirstWarp(
            transform,
            location,
            view,
            laneIdx,
            laneSlot,
            warpIdx,
            totals);

        // Keep the rule that a group reduction or scan ends with a barrier after
        // its last read of its shared memory. The published slots alone would not
        // need it: the next call from this call site stores to the per-warp slots
        // after the publishing barrier of this call, and to the published slots
        // after its own second barrier.
        transform.CreateBarrier(location, BarrierKind.GroupLevel);
        return result;
    }

    /// <summary>
    /// Allocates the shared memory of a group reduction or scan: one slot per
    /// lane and round, which covers every warp of the largest group, and if the
    /// first warp publishes its results, a second set of slots for them, a slot
    /// that takes the stores of the other warps, and
    /// <paramref name="publishedTotals"/> slots for values that the first warp
    /// publishes to all warps.
    /// </summary>
    /// <remarks>
    /// The slot count is a compile-time constant, so the backend emitters
    /// produce a fixed-size shared array declaration (e.g.
    /// <c>__shared__ int scratch[32]</c>). A runtime-sized length produces a
    /// scalar global on C-family backends, which then breaks the downstream
    /// GEP/Load/Store emission.
    /// </remarks>
    private Value CreateScratchView(
        BasicBlockTransform transform,
        Location location,
        TypeValue elementType,
        bool publishes,
        int publishedTotals = 0)
    {
        var slots = transform.CreatePrimitiveValue(
            location,
            publishes
                ? 2 * _scratchSlots + 1 + publishedTotals
                : _scratchSlots);
        var sharedGlobal = transform.ModuleBuilder.CreateGlobal(
            location,
            elementType,
            MemoryAddressSpace.Shared,
            slots);
        return transform.CreateNewView(location, sharedGlobal, slots).AsNotNull();
    }

    /// <summary>
    /// Returns the per-warp slot that the current lane combines in the first
    /// round. Lanes beyond <see cref="_lanes"/> of a warp whose size is unknown
    /// at compile time share the slots of the lanes below it.
    /// </summary>
    private Value CreateLaneSlot(
        BasicBlockTransform transform,
        Location location,
        Value laneIdx) =>
        _masksLanes
            ? transform.CreateArithmetic(
                location,
                laneIdx,
                transform.CreatePrimitiveValue(location, _lanes),
                BinaryArithmeticKind.Rem).AsNotNull()
            : laneIdx;

    /// <summary>
    /// Returns the slot <paramref name="offset"/> slots after the slot that the
    /// current lane combines in the first round.
    /// </summary>
    private static Value CreateSlot(
        BasicBlockTransform transform,
        Location location,
        Value laneSlot,
        int offset) =>
        offset == 0
            ? laneSlot
            : transform.CreateArithmetic(
                location,
                laneSlot,
                transform.CreatePrimitiveValue(location, offset),
                BinaryArithmeticKind.Add).AsNotNull();

    /// <summary>
    /// Returns true if the current lane is one of the <see cref="_lanes"/> lanes
    /// that combine the per-warp slots, or null if every lane is.
    /// </summary>
    private Value? CreateIsCombiningLane(
        BasicBlockTransform transform,
        Location location,
        Value laneIdx) =>
        _masksLanes
            ? transform.CreateCompare(
                location,
                laneIdx,
                transform.CreatePrimitiveValue(location, _lanes),
                CompareKind.LessThan).AsNotNull()
            : null;

    /// <summary>
    /// Stores <paramref name="value"/> to the per-warp slots of the current
    /// lane in every round.
    /// </summary>
    private void InitializeWarpSlots(
        BasicBlockTransform transform,
        Location location,
        Value view,
        Value laneSlot,
        Value value)
    {
        for (int round = 0; round < _rounds; ++round)
        {
            var slot = CreateSlot(transform, location, laneSlot, round * _lanes);
            var address = transform.CreateLoadElementAddress(
                location,
                view,
                slot).AsNotNull();
            transform.CreateStore(location, address, value);
        }
    }

    /// <summary>
    /// Loads the per-warp slots of the current lane, one per round: the slots
    /// laneIdx, laneIdx + lanes, laneIdx + 2 * lanes and so on. Lanes beyond
    /// <see cref="_lanes"/> of a warp whose size is unknown at compile time get
    /// <paramref name="identity"/>.
    /// </summary>
    private Value[] LoadWarpSlots(
        BasicBlockTransform transform,
        Location location,
        Value view,
        Value laneIdx,
        Value laneSlot,
        Value identity)
    {
        var isCombiningLane = CreateIsCombiningLane(transform, location, laneIdx);
        var slots = new Value[_rounds];
        for (int round = 0; round < _rounds; ++round)
        {
            var slot = CreateSlot(transform, location, laneSlot, round * _lanes);
            var address = transform.CreateLoadElementAddress(
                location,
                view,
                slot).AsNotNull();
            Value value = transform.CreateLoad(location, address).AsNotNull();
            if (isCombiningLane is not null)
            {
                value = transform.CreatePredicate(
                    location,
                    isCombiningLane,
                    value,
                    identity).AsNotNull();
            }
            slots[round] = value;
        }
        return slots;
    }

    /// <summary>
    /// Computes the exclusive prefix of every per-warp slot that the current lane
    /// loaded, one per round, and optionally the total of all slots. The rounds
    /// cover consecutive warps, so the total of the earlier rounds is the prefix
    /// of a round.
    /// </summary>
    private static (Value[] Prefixes, Value? Total) CreateCrossWarpScan(
        BasicBlockTransform transform,
        Location location,
        Value[] slots,
        BinaryArithmeticKind op,
        ArithmeticFlags flags,
        Value identity,
        bool computesTotal)
    {
        var prefixes = new Value[slots.Length];
        Value? total = null;
        for (int round = 0; round < slots.Length; ++round)
        {
            var prefix = transform.CreateWarpScan(
                location,
                slots[round],
                op,
                flags,
                WarpScanKind.Exclusive,
                identity).AsNotNull();
            prefixes[round] = total is null
                ? prefix
                : transform.CreateArithmetic(
                    location,
                    total,
                    prefix,
                    op,
                    flags).AsNotNull();

            if (round + 1 == slots.Length && !computesTotal)
                break;
            var roundTotal = transform.CreateWarpReduce(
                location,
                slots[round],
                op,
                flags,
                WarpReduceKind.AllReduce).AsNotNull();
            total = total is null
                ? roundTotal
                : transform.CreateArithmetic(
                    location,
                    total,
                    roundTotal,
                    op,
                    flags).AsNotNull();
        }
        return (prefixes, total);
    }

    /// <summary>
    /// Publishes the values that the first warp computed from the per-warp slots
    /// of <paramref name="view"/>, one per round, and returns the value for the
    /// warp of the current thread.
    /// </summary>
    /// <remarks>
    /// The other warps compute their values from the lanes they have, which miss
    /// slots if the last warp has fewer lanes than the group has warps (for
    /// example 33 threads in warps of 32). So lane i of the first warp stores
    /// its value of every round to the published slot of the warp of the per-warp
    /// slot it combined, the other warps store theirs to the last slot, which
    /// nobody reads, and after a barrier every thread loads the published slot of
    /// its warp. No thread reads a slot that another thread writes before the
    /// barrier.
    /// </remarks>
    private BasicBlockValue PublishFromFirstWarp(
        BasicBlockTransform transform,
        Location location,
        Value view,
        Value laneIdx,
        Value laneSlot,
        Value warpIdx,
        Value[] values)
    {
        var published = transform.CreatePrimitiveValue(location, _scratchSlots);
        var isFirstWarp = transform.CreateCompare(
            location,
            warpIdx,
            transform.CreatePrimitiveValue(location, 0),
            CompareKind.Equal).AsNotNull();
        var isCombiningLane = CreateIsCombiningLane(transform, location, laneIdx);
        for (int round = 0; round < values.Length; ++round)
        {
            var publishedSlot = round == 0
                ? transform.CreateArithmetic(
                    location,
                    laneSlot,
                    published,
                    BinaryArithmeticKind.Add).AsNotNull()
                : CreateSlot(
                    transform,
                    location,
                    laneSlot,
                    _scratchSlots + round * _lanes);
            var unreadSlot = transform.CreatePrimitiveValue(
                location,
                2 * _scratchSlots);
            var storeSlot = transform.CreatePredicate(
                location,
                isFirstWarp,
                publishedSlot,
                unreadSlot).AsNotNull();
            if (isCombiningLane is not null)
            {
                storeSlot = transform.CreatePredicate(
                    location,
                    isCombiningLane,
                    storeSlot,
                    unreadSlot).AsNotNull();
            }
            var storeAddr = transform.CreateLoadElementAddress(
                location,
                view,
                storeSlot).AsNotNull();
            transform.CreateStore(location, storeAddr, values[round]);
        }
        transform.CreateBarrier(location, BarrierKind.GroupLevel);

        var readSlot = transform.CreateArithmetic(
            location,
            warpIdx,
            published,
            BinaryArithmeticKind.Add).AsNotNull();
        var readAddr = transform.CreateLoadElementAddress(
            location,
            view,
            readSlot).AsNotNull();
        return transform.CreateLoad(location, readAddr).AsNotNull();
    }

    /// <summary>
    /// Lowers a <see cref="GroupScan"/> to shared memory + warp scan
    /// + warp reduce + barrier + shuffle sequences.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Algorithm (4 barriers):
    /// <list type="number">
    /// <item>Allocate a slot for every warp of the largest group, as many
    /// published slots and one more, init the per-warp slots to identity via
    /// benign race</item>
    /// <item>Barrier</item>
    /// <item>Per-warp <see cref="WarpScan"/>(Inclusive) +
    /// <see cref="WarpReduce"/>(AllReduce) for per-warp total; all
    /// lanes store total to shared[warpIdx] (benign race)</item>
    /// <item>Barrier</item>
    /// <item>Each thread loads the per-warp totals of its lane, one per round
    /// (shared[laneIdx], shared[laneIdx + warpDim], ...), and computes the
    /// cross-warp prefix of each with a <see cref="WarpScan"/>(Exclusive)
    /// plus the totals of the earlier rounds</item>
    /// <item>Lane i of the first warp stores the prefix of warp i (and of
    /// warps i + warpDim, ...) to its published slot; the other warps store to
    /// the last slot</item>
    /// <item>Barrier</item>
    /// <item>Each thread loads the published slot of its warp (this warp's
    /// prefix) and combines it with the per-warp scan result</item>
    /// <item>Barrier</item>
    /// </list>
    /// </para>
    /// </remarks>
    private Value? LowerScan(
        BasicBlockTransform transform,
        GroupScan scan)
    {
        if (!scan.HasIntrinsicOperation)
            throw CollectiveDiagnostics.UnsupportedOperation(scan);

        var location = scan.Location;
        var data = transform.Rewrite(scan.Variable).AsNotNull();
        var identity = transform.Rewrite(scan.Identity).AsNotNull();
        var op = scan.IntrinsicOp!.Value;
        var flags = scan.IntrinsicFlags;

        // Obtain thread indices
        var laneIdx = transform.CreateSubGroupLaneIndexValue(location);
        var warpIdx = transform.CreateSubGroupIndexValue(location);

        // --- Shared memory allocation ---
        var view = CreateScratchView(transform, location, data.Type, true);

        // --- Step 0: Initialize all slots to identity (benign race) ---
        var laneSlot = CreateLaneSlot(transform, location, laneIdx);
        InitializeWarpSlots(transform, location, view, laneSlot, identity);
        transform.CreateBarrier(location, BarrierKind.GroupLevel);

        // --- Step 1: Per-warp scan ---
        // Use the requested scan kind directly. LowerWarpCollectives
        // handles the Inclusive→Exclusive conversion internally.
        var warpScanKind = scan.Kind == GroupScanKind.Inclusive
            ? WarpScanKind.Inclusive
            : WarpScanKind.Exclusive;
        var perWarpResult = transform.CreateWarpScan(
            location,
            data,
            op,
            flags,
            warpScanKind,
            identity).AsNotNull();

        // --- Step 2: Per-warp total + store to shared ---
        // AllReduce gives every lane in the warp the same total,
        // enabling benign-race stores (same pattern as LowerReduce).
        var warpTotal = transform.CreateWarpReduce(
            location,
            data,
            op,
            flags,
            WarpReduceKind.AllReduce).AsNotNull();
        var storeAddr = transform.CreateLoadElementAddress(
            location,
            view,
            warpIdx).AsNotNull();
        transform.CreateStore(location, storeAddr, warpTotal);
        transform.CreateBarrier(location, BarrierKind.GroupLevel);

        // --- Step 3: Cross-warp exclusive prefix ---
        // Slots beyond numWarps still hold identity from Step 0.
        var warpTotals = LoadWarpSlots(
            transform,
            location,
            view,
            laneIdx,
            laneSlot,
            identity);
        var (exclusivePrefixes, _) = CreateCrossWarpScan(
            transform,
            location,
            warpTotals,
            op,
            flags,
            identity,
            computesTotal: false);

        // --- Step 4: The first warp publishes the prefix of every warp ---
        // Lane W of the first warp holds the prefix of warp W. A last warp
        // with fewer lanes than the group has warps has no lane W of its own.
        var myWarpPrefix = PublishFromFirstWarp(
            transform,
            location,
            view,
            laneIdx,
            laneSlot,
            warpIdx,
            exclusivePrefixes);

        // Keep the rule that a group reduction or scan ends with a barrier after
        // its last read of its shared memory. The published slots alone would not
        // need it: the next call from this call site stores to the per-warp slots
        // after the publishing barrier of this call, and to the published slots
        // after its own second barrier.
        transform.CreateBarrier(location, BarrierKind.GroupLevel);

        // --- Step 5: Combine prefix with per-warp result ---
        return transform.CreateArithmetic(
            location,
            myWarpPrefix,
            perWarpResult,
            op,
            flags);
    }

    /// <summary>
    /// Lowers a <see cref="GroupRadixSort"/> into a shared-memory-based
    /// radix sort using group-wide exclusive scans and reductions to compute
    /// target positions, with shared memory scatter for the data exchange.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Algorithm (1 barrier, then 3 barriers per bit, fully unrolled over
    /// NumBits):
    /// <list type="number">
    /// <item>Init the per-warp slots of the scratch to 0 via benign race,
    /// barrier (once for all bits)</item>
    /// <item>Extract the current bit from the element of each thread</item>
    /// <item>Per-warp scan and total of the isZero flags; all lanes store the
    /// total to scratch[warpIdx], barrier</item>
    /// <item>Group exclusive scan of isZero flags (rank among 0-keyed
    /// elements) and the total count of zeros, which the first warp publishes,
    /// barrier</item>
    /// <item>Compute target: key==0 → rank0, key==1 → totalZeros +
    /// (threadIdx - rank0)</item>
    /// <item>Scatter through shared memory, barrier, read back</item>
    /// </list>
    /// </para>
    /// <para>
    /// The group exclusive scan and all-reduce are inlined as WarpScan +
    /// WarpReduce + shared memory + barrier sequences (same pattern as
    /// <see cref="LowerScan"/> and <see cref="LowerReduce"/>), so
    /// <see cref="LowerWarpCollectives"/> can further lower them to
    /// shuffle sequences. They share one set of per-warp totals, from which the
    /// first warp computes the prefix of every warp and the total, and
    /// publishes both to all warps with one barrier.
    /// </para>
    /// <para>
    /// The ranks of a bit are a permutation of the threads, so the scatter
    /// stores to the slot of every thread, and each thread reads back only its
    /// own slot. The element of the next bit is therefore the value read back,
    /// and the threads never store their elements to the shared data array
    /// before a scatter. Every store to the shared memory of the sort has a
    /// barrier between it and every access of another thread to the same slot:
    /// <list type="bullet">
    /// <item>The scatter of a bit and its read-back are separated by the
    /// scatter barrier, the read-back and the scatter of the next bit by the
    /// two barriers of the next bit.</item>
    /// <item>The per-warp slots are stored after the init barrier and after
    /// the barrier of the published values of the previous bit, which follows
    /// every load of them. Slots beyond the number of warps keep the 0 of the
    /// init, as no warp stores to them.</item>
    /// <item>The published slots are stored after the per-warp barrier of the
    /// bit, which follows the scatter barrier of the previous bit and so every
    /// load of the published slots.</item>
    /// <item>The next call from the same call site, such as in the next
    /// iteration of a loop, stores the init after the scatter barrier of the
    /// last bit, which follows every load of the scratch, and scatters after
    /// its own first three barriers.</item>
    /// </list>
    /// </para>
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private Value? LowerRadixSort(
        BasicBlockTransform transform,
        GroupRadixSort sort)
    {
        var location = sort.Location;
        var data = transform.Rewrite(sort.Variable).AsNotNull();
        var defaultValue = transform.Rewrite(sort.DefaultValue).AsNotNull();
        var extractMethod = transform.Rewrite(sort.ExtractRadixBitsMethod)
            .AsNotNull();
        int numBits = sort.NumBits;

        var laneIdx = transform.CreateSubGroupLaneIndexValue(location);
        var warpIdx = transform.CreateSubGroupIndexValue(location);
        var threadIdx = transform.CreateGroupIndexValue(location);
        var zero = transform.CreatePrimitiveValue(location, 0);
        var one = transform.CreatePrimitiveValue(location, 1);
        var bitMaskOne = transform.CreatePrimitiveValue(location, 1);
        var extractTarget = (Method)extractMethod;

        // --- Allocate shared data array (group dimension elements) ---
        // Shared memory is allocated statically: the backing storage holds an
        // element for every thread of the largest group of the target, while
        // the view of the runtime group dimension drives the index
        // computations.
        var groupDim = transform.CreateGroupDimensionValue(location);
        var sharedDataGlobal = transform.ModuleBuilder.CreateScaledGlobal(
            location,
            data.Type,
            MemoryAddressSpace.Shared,
            1,
            GlobalArrayScale.GroupThreads);
        var sharedData = transform.CreateNewView(
            location, sharedDataGlobal, groupDim).AsNotNull();

        // --- Allocate shared scratch for scan/reduce ---
        // The per-warp totals, the published prefix of every warp, the slot
        // that the other warps store to, and the published total
        var intType = transform.ModuleBuilder.GetPrimitiveType(
            BasicValueType.Int32);
        var sharedScratch = CreateScratchView(
            transform,
            location,
            intType,
            publishes: true,
            publishedTotals: 1);
        var laneSlot = CreateLaneSlot(transform, location, laneIdx);
        var unreadSlot = transform.CreatePrimitiveValue(
            location,
            2 * _scratchSlots);
        var totalSlot = transform.CreatePrimitiveValue(
            location,
            2 * _scratchSlots + 1);
        var isFirstWarp = transform.CreateCompare(
            location,
            warpIdx,
            zero,
            CompareKind.Equal).AsNotNull();
        var storeTotalSlot = transform.CreatePredicate(
            location,
            isFirstWarp,
            totalSlot,
            unreadSlot).AsNotNull();
        var storeTotalAddr = transform.CreateLoadElementAddress(
            location, sharedScratch, storeTotalSlot).AsNotNull();
        var readTotalAddr = transform.CreateLoadElementAddress(
            location, sharedScratch, totalSlot).AsNotNull();
        var readBackAddr = transform.CreateLoadElementAddress(
            location, sharedData, threadIdx).AsNotNull();

        // --- Step 1: Init the per-warp slots to 0 (benign race) ---
        // Once for all bits: every bit stores only to the slots of the warps,
        // so the slots beyond the number of warps keep the 0
        if (numBits > 0)
        {
            InitializeWarpSlots(transform, location, sharedScratch, laneSlot, zero);
            transform.CreateBarrier(location, BarrierKind.GroupLevel);
        }

        var element = data;

        // Outer loop: one bit at a time (fully unrolled)
        for (int bitIdx = 0; bitIdx < numBits; ++bitIdx)
        {
            var bitIdxValue = transform.CreatePrimitiveValue(location, bitIdx);

            // --- Step 2: Extract bit ---
            // The element of a thread is the value that it read back from its
            // own slot after the previous scatter, so it needs no store
            var callBuilder = transform.CreateCall(location, extractTarget);
            callBuilder.Add(element);
            callBuilder.Add(bitIdxValue);
            callBuilder.Add(bitMaskOne);
            Value key = callBuilder.Seal();

            var keyIsZero = transform.CreateCompare(
                location, key, zero, CompareKind.Equal);
            var isZero = transform.CreatePredicate(
                location, keyIsZero, one, zero).AsNotNull();

            // --- Step 3: Group exclusive scan and all-reduce of isZero (Add) ---
            // Inlined group scan pattern (same as LowerScan, with the init
            // above): per-warp scan, store totals, barrier, cross-warp prefix
            // and total, which the first warp publishes, combine. The stores
            // to the per-warp slots follow the publish barrier of the previous
            // bit, after which no thread loads them.
            var warpExclScan = transform.CreateWarpScan(
                location, isZero, BinaryArithmeticKind.Add,
                ArithmeticFlags.None, WarpScanKind.Exclusive, zero).AsNotNull();
            var warpTotal = transform.CreateWarpReduce(
                location, isZero, BinaryArithmeticKind.Add,
                ArithmeticFlags.None, WarpReduceKind.AllReduce).AsNotNull();
            var storeScratchAddr = transform.CreateLoadElementAddress(
                location, sharedScratch, warpIdx).AsNotNull();
            transform.CreateStore(location, storeScratchAddr, warpTotal);
            transform.CreateBarrier(location, BarrierKind.GroupLevel);

            // Slots beyond the number of warps still hold 0 from the init. The
            // first warp has a lane for every slot, so only its prefixes and its
            // total are complete.
            var warpTotals = LoadWarpSlots(
                transform, location, sharedScratch, laneIdx, laneSlot, zero);
            var (crossWarpPrefixes, firstWarpTotal) = CreateCrossWarpScan(
                transform, location, warpTotals, BinaryArithmeticKind.Add,
                ArithmeticFlags.None, zero, computesTotal: true);

            // --- Step 4: The first warp publishes the prefixes and the total ---
            // Its lanes store the total to the total slot, the other warps to
            // the slot that nobody reads. The barrier of the publish orders
            // this store before the load of the total. These stores follow the
            // per-warp barrier of this bit, and so the scatter barrier of the
            // previous bit, which follows its loads of the published slots.
            transform.CreateStore(
                location,
                storeTotalAddr,
                firstWarpTotal.AsNotNull());
            var myWarpPrefix = PublishFromFirstWarp(
                transform,
                location,
                sharedScratch,
                laneIdx,
                laneSlot,
                warpIdx,
                crossWarpPrefixes);
            var totalZeros = transform.CreateLoad(
                location, readTotalAddr).AsNotNull();
            var rank0 = transform.CreateArithmetic(
                location, myWarpPrefix, warpExclScan,
                BinaryArithmeticKind.Add).AsNotNull();

            // --- Step 5: Compute target position ---
            // key==0: target = rank0
            // key==1: target = totalZeros + (threadIdx - rank0)
            var rank1 = transform.CreateArithmetic(
                location, threadIdx, rank0,
                BinaryArithmeticKind.Sub).AsNotNull();
            var rank1Offset = transform.CreateArithmetic(
                location, totalZeros, rank1,
                BinaryArithmeticKind.Add).AsNotNull();
            var target = transform.CreatePredicate(
                location, keyIsZero, rank0, rank1Offset).AsNotNull();

            // --- Step 6: Scatter through shared memory ---
            // The targets are a permutation of the threads, so every slot that
            // a thread reads back is stored here. The scatter follows the two
            // barriers of this bit, and so the read-backs of the previous bit.
            var targetAddr = transform.CreateLoadElementAddress(
                location, sharedData, target).AsNotNull();
            transform.CreateStore(location, targetAddr, element);
            transform.CreateBarrier(location, BarrierKind.GroupLevel);

            // --- Step 7: Read back sorted element ---
            // No barrier before the next bit: it stores to the scratch only
            // after the publish barrier of this bit, and to the shared data
            // array only after its own two barriers
            element = transform.CreateLoad(location, readBackAddr).AsNotNull();
        }

        return element;
    }
}
