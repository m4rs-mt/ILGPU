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
using ILGPU.Runtime.OpenCL;
using ILGPU.Util;
using ILGPUC.IR.Analyses;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace ILGPUC.IR.Transformations;

/// <summary>
/// Lowers <see cref="GroupReduce"/> and <see cref="GroupScan"/> nodes into
/// sequences of shared memory allocation, warp-level reduction, barriers,
/// and cross-warp combining. The produced <see cref="WarpReduce"/> and
/// <see cref="WarpScan"/> nodes are subsequently lowered to shuffle
/// sequences by <see cref="LowerWarpCollectives"/>.
///
/// The pass takes the warp size from the architecture specification, and runs
/// before <see cref="AcceleratorSpecializer"/>, which later resolves the
/// sub-group values that the lowering creates, and between two runs of
/// <see cref="LowerWarpCollectives"/>.
///
/// <para>
/// Algorithm of a group reduction (3 barriers, no conditional stores, no
/// atomics):
/// <list type="number">
/// <item>Allocate a slot for every warp of the largest group, init all to
/// the neutral element of the operation (the identity of the reduction if it
/// is the neutral element) via benign race, unless the init is left out
/// (see below)</item>
/// <item>Barrier</item>
/// <item>Per-warp AllReduce; all lanes store result to shared[warpIdx]</item>
/// <item>Barrier</item>
/// <item>Each lane combines the slots laneIdx, laneIdx + warpDim, ...</item>
/// <item>Barrier</item>
/// <item>Warp reduce across the results</item>
/// </list>
/// If every thread of a group starts the kernel
/// (<see cref="ArchitectureSpecification.AllThreadsReachGroupCollectives"/>),
/// and no branch that may differ between the threads of a group, such as an
/// early return, decides whether a thread reaches the collective
/// (<see cref="GroupDivergence"/>), every warp of the group stores its slot,
/// so the init and its barrier are left out, and the loads replace the slots of
/// the warps beyond the group by the identity (see
/// <see cref="PrepareWarpSlots"/>): 2 barriers. On targets with an
/// <see cref="ArchitectureSpecification.ExactGroupThreadCount"/>, such as Metal,
/// the number of threads of the group bounds the warps, which is smaller than
/// the group dimension in the last group of an implicitly grouped launch.
/// </para>
/// <para>
/// A group can have more warps than a warp has lanes, such as 1024 threads in
/// warps of 8 or 16 lanes on OpenCL devices, so every lane combines one slot per
/// round, and the slots of all rounds cover the warps of the largest group of
/// the target.
/// </para>
/// <para>
/// If the warp size is unknown at compile time, the slots cover the warps of
/// the largest group in warps of <see cref="MinUnknownWarpSize"/> lanes, and a
/// loop runs as many rounds as the warps of the group need in warps of the size
/// of the device: in round k, lane i combines the slot k * warpDim + i. The
/// loops split the blocks of the collectives, so the collectives are then
/// lowered one per block and pass over the module (see
/// <see cref="TransformInternal(Module)"/>).
/// </para>
/// <para>
/// Only the result of the first warp is complete: a last warp with fewer lanes
/// than the group has warps reads only some of the slots. A group all-reduce,
/// a group scan and a group radix sort therefore let the first warp publish
/// its results to a second set of slots, and every thread reads the slot of
/// its warp after one more barrier.
/// </para>
/// <para>
/// If every group of the target is one warp
/// (<see cref="ArchitectureSpecification.SingleWarpGroups"/>), such as on the
/// CPU and in the single-warp variants of GPU kernels, a group reduction, scan
/// or radix sort is the warp collective. On the CPU, it is followed by one
/// group barrier, so that the kernel still synchronizes its groups. In a GPU
/// warp, a group reduction or scan has no barrier, and orders no memory; a
/// predicate barrier keeps its group barrier. A group broadcast of a GPU warp
/// is a warp broadcast, without shared memory and barriers.
/// </para>
/// <para>
/// Each call site allocates its own shared global, which the next call from
/// the same call site, such as in the next iteration of a loop, reuses. The
/// final barrier of a group reduction keeps a fast warp from storing the
/// identity of that call to a slot that a slower warp has not read yet. A
/// group all-reduce, a group scan and a group radix sort need no final
/// barrier: the next call stores to a slot only after a barrier that follows
/// every load of it in this call.
/// </para>
/// </summary>
/// <param name="args">The transformation args.</param>
/// <param name="specification">The target architecture specification.</param>
sealed class LowerGroupCollectives(
    TransformationArgs args,
    ArchitectureSpecification specification) : Transformation(args)
{
    #region Nested Types

    /// <summary>
    /// Emits the code of one round of a loop over the per-warp slots.
    /// </summary>
    /// <param name="loop">The block of the loop.</param>
    /// <param name="slot">
    /// The per-warp slot of the current lane in this round, or the first slot if
    /// the lane has none.
    /// </param>
    /// <param name="hasSlot">True if the current lane has a slot.</param>
    /// <param name="carried">The values that the previous round computed.</param>
    /// <returns>The values for the next round.</returns>
    private delegate Value[] RoundBody(
        BasicBlockTransform loop,
        Value slot,
        Value hasSlot,
        Value[] carried);

    #endregion

    /// <summary>
    /// The number of lanes of a warp that the lowering assumes if the warp size
    /// is unknown at compile time, such as the sub-group size of an OpenCL
    /// device, which its driver picks: the smallest sub-group size of the Intel
    /// GPUs. The OpenCL backend requires the same size from the devices that
    /// run its generic target.
    /// </summary>
    internal const int MinUnknownWarpSize = 8;

    /// <summary>
    /// The number of key bits that a pass of a group radix sort sorts by: a
    /// digit of 2 bits has 4 values, whose counts fit into the four bytes of an
    /// int per warp and into two 16-bit fields of two ints per group. A last
    /// pass of an odd number of bits sorts by one bit.
    /// </summary>
    private const int RadixDigitBits = 2;

    /// <summary>
    /// The largest number of lanes of a warp whose counts of the digit values of
    /// a group radix sort fit into the bytes of an int. Warps of more lanes, such
    /// as the SIMD lanes of a wide CPU or a sub-group of an OpenCL device of a
    /// size unknown at compile time, count in 16-bit fields of a long.
    /// </summary>
    private const int MaxByteCountLanes = 255;

    /// <summary>
    /// The largest number of passes over the module that lower the collectives
    /// of a warp size unknown at compile time, one collective per block and pass.
    /// </summary>
    private const int MaxSitePasses = 256;

    /// <summary>
    /// The number of lanes of a warp that combine the per-warp slots.
    /// </summary>
    private readonly int _lanes = GetLanes(specification);

    /// <summary>
    /// True if the warp size is unknown at compile time, so that a loop runs
    /// the rounds in warps of the size of the device.
    /// </summary>
    private readonly bool _loopsOverRounds = !specification.WarpSize.HasValue;

    /// <summary>
    /// The number of per-warp slots that every lane combines if the warp size is
    /// known at compile time.
    /// </summary>
    private readonly int _rounds = GetRounds(specification);

    /// <summary>
    /// The number of per-warp slots: one per lane and round, which covers every
    /// warp of the largest group of the target.
    /// </summary>
    private readonly int _scratchSlots =
        GetRounds(specification) * GetLanes(specification);

    /// <summary>
    /// True if every group of the target is one warp, so that the group
    /// collectives are warp collectives.
    /// </summary>
    private readonly bool _singleWarp = specification.SingleWarpGroups;

    /// <summary>
    /// True if a group reduction or scan of a single-warp group ends with a group
    /// barrier: on the CPU (see <see cref="CreateSingleWarpBarrier"/>). The
    /// single-warp variants of GPU kernels need none, as their warp collectives
    /// use no shared memory, so that a group reduction or scan orders shared
    /// memory only in groups of more than one warp.
    /// </summary>
    private readonly bool _singleWarpCollectiveBarriers =
        specification.AcceleratorType == AcceleratorType.CPU;

    /// <summary>
    /// True if a group broadcast is a warp broadcast: in the single-warp
    /// variants of GPU kernels, whose groups are one warp. The CPU emits its
    /// group broadcasts natively.
    /// </summary>
    private readonly bool _warpBroadcasts =
        specification.SingleWarpGroups &&
        specification.AcceleratorType != AcceleratorType.CPU;

    /// <summary>
    /// True if every thread of a group starts the kernel, so that every warp of
    /// the group stores its per-warp slot of a collective that no divergent
    /// branch skips, and the slots of the warps beyond the group need no
    /// initialization (see <see cref="PrepareWarpSlots"/>).
    /// </summary>
    private readonly bool _initFree = specification.AllThreadsReachGroupCollectives;

    /// <summary>
    /// True if the target emits group broadcasts and votes as native work-group
    /// functions, which every work-item of a group must reach, but some
    /// work-items of an implicitly grouped launch do not (see
    /// <see cref="ArchitectureSpecification.AllThreadsReachGroupCollectives"/>),
    /// as on OpenCL: its implicitly grouped kernels lower them like the group
    /// reductions and scans.
    /// </summary>
    private readonly bool _lowersWorkGroupFunctions =
        specification.AcceleratorType == AcceleratorType.OpenCL &&
        !specification.AllThreadsReachGroupCollectives;

    /// <summary>
    /// The entry point of the module whose collectives are lowered.
    /// </summary>
    private Method? _entryPoint;

    /// <summary>
    /// The divergence analysis of <see cref="_entryPoint"/>, created on demand.
    /// </summary>
    private GroupDivergence? _divergence;

    /// <summary>
    /// True if the number of threads of the current group bounds the warps of
    /// the group instead of the group dimension (see
    /// <see cref="ArchitectureSpecification.ExactGroupThreadCount"/>).
    /// </summary>
    private readonly bool _countsGroupThreads = specification.ExactGroupThreadCount;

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
    /// True if the target is OpenCL C below 2.0, which has no work-group
    /// functions (<c>work_group_broadcast</c>, <c>work_group_reduce_add</c>,
    /// <c>work_group_all</c> and <c>work_group_any</c>), or a fallback variant for
    /// devices without them, whose specification has no work-group reduction and
    /// scan features: group broadcasts and group predicate barriers are lowered as
    /// on the other backends.
    /// </summary>
    private readonly bool _lacksWorkGroupFunctions =
        specification.Capabilities is CLAcceleratorCapabilities { CVersion: var version }
        && version != default
        && (version < CLCVersion.CL20 ||
            (specification.GroupFeatures &
                (GroupCollectiveFeatures.WorkGroupReduce |
                    GroupCollectiveFeatures.WorkGroupScan)) == 0);

    /// <summary>
    /// Maps IR values that need lowering.
    /// </summary>
    protected override void OnMap(ModuleTransform transform)
    {
        base.OnMap(transform);

        DeferBlockValueMapping = true;
        MapBasicBlockValue<GroupReduce>(
            (blockTransform, reduce) => LowerReduce(ref blockTransform, reduce));
        MapBasicBlockValue<GroupScan>(
            (blockTransform, scan) => LowerScan(ref blockTransform, scan));
        MapBasicBlockValue<GroupRadixSort>(
            (blockTransform, sort) => LowersRadixSortInSite
                ? sort
                : LowerRadixSort(ref blockTransform, sort));
        MapBasicBlockValue<PredicateBarrier>(
            (blockTransform, barrier) =>
                LowerPredicateBarrier(ref blockTransform, barrier));
        MapBasicBlockValue<Broadcast>(LowerBroadcast);
    }

    /// <summary>
    /// True if a group radix sort branches, so that only the first warp scans
    /// the counts of the warps (see <see cref="LowerRadixSort"/>), which splits
    /// its block: not if every group is one warp or the kernel ranks with native
    /// group collectives (see <see cref="UsesNativeGroupCollectives"/>).
    /// </summary>
    private bool LowersRadixSortInSite =>
        !_singleWarp &&
        !UsesNativeGroupCollectives(
            GroupCollectiveFeatures.WorkGroupReduce |
            GroupCollectiveFeatures.WorkGroupScan);

    /// <summary>
    /// Lowers the collectives of the module. If the warp size is unknown at
    /// compile time, the loops over the rounds split the block of a collective,
    /// so every pass over the module lowers the first collective of every block,
    /// and the next pass the collectives that its split moved to a new block.
    /// A block with more collectives in sequence than <see cref="MaxSitePasses"/>
    /// is rejected. If the warp size is known, the collectives are lowered in
    /// place, except for group radix sorts whose first warp branches (see
    /// <see cref="LowersRadixSortInSite"/>), which are then lowered as such
    /// passes.
    /// </summary>
    protected override Module TransformInternal(Module module)
    {
        var current = module;
        if (!_loopsOverRounds)
        {
            SetModule(module);
            current = base.TransformInternal(module);
            if (!LowersRadixSortInSite)
                return current;
        }

        for (int pass = 0; FindSite(current) is { } site; ++pass)
        {
            // Every pass lowers a radix sort per block, and a known warp size
            // needs no loops over the rounds
            if (pass == MaxSitePasses && _loopsOverRounds)
                throw CollectiveDiagnostics.TooManyInSequence(site, MaxSitePasses);
            SetModule(current);
            current = Transformer.Create(
                transformArgs => new LowerGroupCollectiveSites(transformArgs, this))
                .Apply(Properties, TypeInformationManager, current);
        }
        return current;
    }

    /// <summary>
    /// Sets the module whose collectives are lowered next.
    /// </summary>
    private void SetModule(Module module)
    {
        _entryPoint = module.EntryPoint;
        _divergence = null;
    }

    /// <summary>
    /// Returns true if the per-warp slots of the given collective need no
    /// initialization: every thread of a group starts the kernel, and every
    /// thread that starts it reaches the collective as often as the others, as
    /// no branch that may differ between the threads of a group, such as an
    /// early return of the threads beyond an extent, decides whether it reaches
    /// the collective. A collective in a method other than the kernel, which may
    /// be called by some threads only, keeps the initialization.
    /// </summary>
    private bool IsInitFree(BasicBlockValue site)
    {
        if (!_initFree)
            return false;
        var method = site.BasicBlock.Method;
        if (method != _entryPoint)
            return false;
        _divergence ??= new GroupDivergence(method);
        return _divergence.IsReachedByAllThreads(site.BasicBlock);
    }

    /// <summary>
    /// Returns the first collective to lower in the module, or null if there is
    /// none.
    /// </summary>
    private BasicBlockValue? FindSite(Module module)
    {
        foreach (var method in module.Methods)
        {
            foreach (var block in method.Blocks)
            {
                foreach (var value in block.Values)
                {
                    if (value is BasicBlockValue site && IsSite(site))
                        return site;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Returns true if the given value is a collective that this pass lowers.
    /// </summary>
    internal bool IsSite(Value value) =>
        value switch
        {
            GroupReduce reduce => !KeepsNativeReduce(reduce),
            GroupScan scan => !KeepsNativeScan(scan),
            GroupRadixSort => true,
            PredicateBarrier barrier => LowersPredicateBarrier(barrier),
            Broadcast broadcast => LowersBroadcast(broadcast),
            _ => false,
        };

    /// <summary>
    /// Lowers a collective of a warp size unknown at compile time: splits its
    /// block at the collective, emits the lowering in a new block, whose loops
    /// add more blocks, and continues with the rest of the block after the last
    /// of them.
    /// </summary>
    /// <remarks>
    /// The lowering starts in a new block, as the result of a collective that
    /// stayed in the split block would take the place of the collective there,
    /// before the barriers of its lowering.
    /// </remarks>
    internal void LowerSite(MethodTransform transform, BasicBlockValue site)
    {
        var location = site.Location;
        var oldBlock = site.BasicBlock;
        var preHeader = transform.GetBasicBlockTransform(oldBlock);
        var current = transform.CreateBasicBlock(location, "groupCollective")
            .AsNotNullCast<BasicBlockTransform>();
        var exit = transform.CreateBasicBlock(location, "groupCollectiveExit")
            .AsNotNullCast<BasicBlockTransform>();

        // Move the values after the collective to the exit block
        preHeader.UpdateLastByTerminatingAfter(site);
        transform.AppendTo(exit, toAppend: site.Next);
        preHeader.CreateUnconditionalTermination(current.BasicBlock);

        var result = site switch
        {
            GroupReduce reduce => LowerReduce(ref current, reduce),
            GroupScan scan => LowerScan(ref current, scan),
            GroupRadixSort sort => LowerRadixSort(ref current, sort),
            PredicateBarrier barrier => LowerPredicateBarrier(ref current, barrier),
            Broadcast broadcast => LowerBroadcast(current, broadcast),
            _ => throw new NotSupportedException(),
        };
        current.CreateUnconditionalTermination(exit.BasicBlock);

        transform.CompleteBlockSplit(preHeader, exit, oldBlock);
        transform.Replace(site, result);
    }

    /// <summary>
    /// Returns true if a group-level <see cref="Broadcast"/> needs lowering:
    /// on backends without a native group broadcast (CUDA, ROCm, Metal and
    /// OpenCL C below 2.0), in groups of one GPU warp (see
    /// <see cref="_warpBroadcasts"/>), and on targets whose native broadcast not
    /// every thread reaches (see <see cref="_lowersWorkGroupFunctions"/>).
    /// </summary>
    private bool LowersBroadcast(Broadcast broadcast) =>
        broadcast.Kind == BroadcastKind.GroupLevel &&
        (_warpBroadcasts ||
            _lowersWorkGroupFunctions ||
            _lacksWorkGroupFunctions ||
            specification.AcceleratorType is AcceleratorType.Cuda or
                AcceleratorType.ROCm or AcceleratorType.Metal);

    /// <summary>
    /// Lowers a group-level <see cref="Broadcast"/> on backends without a
    /// native group broadcast (CUDA, ROCm, Metal and OpenCL C below 2.0): the
    /// origin thread stores its value to the first of two slots, the other
    /// threads store theirs to the second slot, which nobody reads, and after a
    /// barrier all threads read the first slot. In a group of one GPU warp, whose
    /// thread indices are the indices of its lanes, it is a warp broadcast from
    /// the lane of the origin, which uses no shared memory and needs no barrier:
    /// it synchronizes no threads and orders no memory accesses.
    /// </summary>
    private Value? LowerBroadcast(
        BasicBlockTransform transform,
        Broadcast broadcast)
    {
        if (!LowersBroadcast(broadcast))
            return broadcast;

        var location = broadcast.Location;
        var variable = transform.Rewrite(broadcast.Variable).AsNotNull();
        var origin = transform.Rewrite(broadcast.Origin).AsNotNull();
        if (_warpBroadcasts)
        {
            return transform.CreateBroadcast(
                location,
                variable,
                origin,
                BroadcastKind.WarpLevel);
        }

        var zero = transform.CreatePrimitiveValue(location, 0);
        var one = transform.CreatePrimitiveValue(location, 1);

        // The slot of the origin's value and the slot that nobody reads
        var slots = transform.CreatePrimitiveValue(location, 2);
        var sharedGlobal = transform.ModuleBuilder.CreateGlobal(
            location,
            variable.Type,
            MemoryAddressSpace.Shared,
            slots);
        var view = transform.CreateNewView(location, sharedGlobal, slots).AsNotNull();

        var isOrigin = transform.CreateCompare(
            location,
            transform.CreateGroupIndexValue(location),
            origin,
            CompareKind.Equal).AsNotNull();
        var storeSlot = transform.CreatePredicate(location, isOrigin, zero, one)
            .AsNotNull();
        var storeAddr = transform.CreateLoadElementAddress(
            location,
            view,
            storeSlot).AsNotNull();
        transform.CreateStore(location, storeAddr, variable);
        transform.CreateBarrier(location, BarrierKind.GroupLevel);

        var readAddr = transform.CreateLoadElementAddress(
            location,
            view,
            zero).AsNotNull();
        var result = transform.CreateLoad(location, readAddr).AsNotNull();

        // A later broadcast from the same call site, such as in the next
        // iteration of a loop, must not overwrite the slot before it is read
        transform.CreateBarrier(location, BarrierKind.GroupLevel);
        return result;
    }

    /// <summary>
    /// Emits the group barrier of a group collective of a target whose groups
    /// are one warp. The warp collective needs no barrier, as it uses no shared
    /// memory, but the barrier keeps the kernel a kernel that synchronizes its
    /// groups, which on the CPU limits a group to the lanes of one call and
    /// costs nothing.
    /// </summary>
    private static void CreateSingleWarpBarrier(
        BasicBlockTransform transform,
        Location location) =>
        transform.CreateBarrier(location, BarrierKind.GroupLevel);

    /// <summary>
    /// Returns true if the kernel uses the given native group collectives of
    /// the target: only if every thread of a group reaches the group
    /// collectives (<see cref="_initFree"/>), as the OpenCL work-group
    /// functions must be reached by every work-item of the work-group. In
    /// implicitly grouped launches, the work-items beyond the extent return
    /// before the kernel body, so a partial last work-group keeps the generic
    /// lowering, which initializes the slots of the warps that reach no
    /// collective.
    /// </summary>
    private bool UsesNativeGroupCollectives(GroupCollectiveFeatures features) =>
        !_singleWarp &&
        _initFree &&
        specification.HasGroupFeatures(features);

    /// <summary>
    /// Returns true if the target reduces or scans a group natively with the
    /// given operation and type, as the OpenCL work-group functions do for an
    /// addition, a minimum or a maximum of 32- and 64-bit integers and of
    /// floats (half and double ones need the extensions that their kernels
    /// require anyway), and the kernel uses them (see
    /// <see cref="UsesNativeGroupCollectives"/>). Other operations keep the
    /// generic lowering, and so do exclusive minimum and maximum scans of floats
    /// (see <see cref="IsNativeExclusiveIdentity"/>). 8- and 16-bit integers are
    /// widened to 32 bits in the IR and use the native functions.
    /// </summary>
    private bool HasNativeGroupCollective(
        GroupCollectiveFeatures feature,
        BinaryArithmeticKind? operation,
        BasicValueType type) =>
        UsesNativeGroupCollectives(feature) &&
        operation is BinaryArithmeticKind.Add or BinaryArithmeticKind.Min or
            BinaryArithmeticKind.Max &&
        type is BasicValueType.Int32 or BasicValueType.Int64 or
            BasicValueType.Float16 or BasicValueType.Float32 or
            BasicValueType.Float64;

    /// <summary>
    /// Returns true if the backend emits the given group reduction as a native
    /// group reduction, which does not use the identity. Its result is valid in
    /// every thread, so it also serves a reduction whose result only the first
    /// thread uses.
    /// </summary>
    private bool HasNativeReduce(GroupReduce reduce) =>
        HasNativeGroupCollective(
            GroupCollectiveFeatures.WorkGroupReduce,
            reduce.IntrinsicOp,
            reduce.BasicValueType);

    /// <summary>
    /// Returns true if the given group reduction stays a node for the backend,
    /// which emits a native group reduction: if its identity is the neutral
    /// element of the operation. A native reduction of any other identity is
    /// lowered to the native reduction of the neutral element, which the
    /// identity is applied to (see <see cref="LowerReduce"/>).
    /// </summary>
    private bool KeepsNativeReduce(GroupReduce reduce) =>
        HasNativeReduce(reduce) &&
        NeutralElements.IsNeutral(
            reduce.Identity,
            reduce.IntrinsicOp!.Value,
            reduce.BasicValueType,
            reduce.IsUnsigned);

    /// <summary>
    /// Returns true if the backend emits the given group scan as a native group
    /// scan, which does not use the identity: an inclusive scan, and an
    /// exclusive scan of an addition or of a minimum or maximum of integers.
    /// </summary>
    private bool HasNativeScan(GroupScan scan) =>
        HasNativeGroupCollective(
            GroupCollectiveFeatures.WorkGroupScan,
            scan.IntrinsicOp,
            scan.BasicValueType) &&
        (scan.Kind == GroupScanKind.Inclusive ||
            scan.IntrinsicOp == BinaryArithmeticKind.Add ||
            scan.BasicValueType is BasicValueType.Int32 or BasicValueType.Int64);

    /// <summary>
    /// Returns true if the given group scan stays a node for the backend, which
    /// emits a native group scan: if its identity is the neutral element of the
    /// operation, and for an exclusive scan the one that the native scan gives
    /// the first thread. A native scan of any other identity is lowered to the
    /// native scan of the neutral element, which the identity is applied to
    /// (see <see cref="LowerScan"/>).
    /// </summary>
    private bool KeepsNativeScan(GroupScan scan) =>
        HasNativeScan(scan) &&
        NeutralElements.IsNeutral(
            scan.Identity,
            scan.IntrinsicOp!.Value,
            scan.BasicValueType,
            scan.IsUnsigned) &&
        (scan.Kind == GroupScanKind.Inclusive ||
            IsNativeExclusiveIdentity(
                scan.Identity,
                scan.IntrinsicOp!.Value,
                scan.BasicValueType,
                scan.IsUnsigned));

    /// <summary>
    /// Returns true if the given identity is the value that a native exclusive
    /// scan gives the first thread: 0 for an addition, the largest value of the
    /// type for a minimum, and the smallest value for a maximum. Exclusive
    /// minimums and maximums of floats always take the generic path, which is a
    /// deliberately conservative choice: OpenCL gives the first thread +INF for
    /// a minimum and -INF for a maximum, but it does not specify how the native
    /// scans treat NaNs and signed zeros, so the generic path, which defines
    /// them, keeps the result the same on every device.
    /// </summary>
    private static bool IsNativeExclusiveIdentity(
        Value identity,
        BinaryArithmeticKind operation,
        BasicValueType type,
        bool isUnsigned)
    {
        if (identity is not PrimitiveValue value)
            return false;
        return (operation, type) switch
        {
            (BinaryArithmeticKind.Add, BasicValueType.Int32) => value.Int32Value == 0,
            (BinaryArithmeticKind.Add, BasicValueType.Int64) => value.Int64Value == 0,
            (BinaryArithmeticKind.Add, BasicValueType.Float16) =>
                BitConverter.HalfToInt16Bits(value.Float16Value) == 0,
            (BinaryArithmeticKind.Add, BasicValueType.Float32) =>
                BitConverter.SingleToInt32Bits(value.Float32Value) == 0,
            (BinaryArithmeticKind.Add, BasicValueType.Float64) =>
                BitConverter.DoubleToInt64Bits(value.Float64Value) == 0,
            (BinaryArithmeticKind.Min, BasicValueType.Int32) =>
                value.Int32Value == (isUnsigned ? -1 : int.MaxValue),
            (BinaryArithmeticKind.Min, BasicValueType.Int64) =>
                value.Int64Value == (isUnsigned ? -1 : long.MaxValue),
            (BinaryArithmeticKind.Max, BasicValueType.Int32) =>
                value.Int32Value == (isUnsigned ? 0 : int.MinValue),
            (BinaryArithmeticKind.Max, BasicValueType.Int64) =>
                value.Int64Value == (isUnsigned ? 0 : long.MinValue),
            _ => false,
        };
    }

    /// <summary>
    /// Lowers a <see cref="GroupReduce"/> to shared memory + warp reduce
    /// + barrier sequences. The slots of the warps beyond the group hold the
    /// neutral element of the operation instead of an identity that is not, and
    /// the identity is applied once to the result, as the warp reductions of a
    /// group of one warp and the native group reductions do not use it.
    /// </summary>
    private Value? LowerReduce(
        ref BasicBlockTransform transform,
        GroupReduce reduce)
    {
        if (!reduce.HasIntrinsicOperation)
            throw CollectiveDiagnostics.UnsupportedOperation(reduce);
        if (KeepsNativeReduce(reduce))
            return reduce;

        var location = reduce.Location;
        var data = transform.Rewrite(reduce.Variable).AsNotNull();
        var reduceIdentity = transform.Rewrite(reduce.Identity).AsNotNull();
        var op = reduce.IntrinsicOp!.Value;
        var flags = reduce.IntrinsicFlags;
        var identity = CreateInnerIdentity(
            transform,
            location,
            op,
            reduce.BasicValueType,
            reduce.IsUnsigned,
            reduceIdentity);
        var result = HasNativeReduce(reduce)
            ? transform.CreateGroupReduce(
                location,
                data,
                op,
                flags,
                reduce.Kind,
                identity).AsNotNull()
            : CreateGroupReduce(
                ref transform,
                location,
                data,
                identity,
                op,
                flags,
                reduce.Kind == GroupReduceKind.AllReduce,
                reduce,
                synchronizes: _singleWarpCollectiveBarriers);

        // Apply an identity that is not the neutral element once, to the
        // result, which every thread of an all-reduce has
        return identity == reduceIdentity
            ? result
            : transform.CreateArithmetic(
                location,
                reduceIdentity,
                result,
                op,
                flags).AsNotNull();
    }

    /// <summary>
    /// Returns true if a group-level <see cref="PredicateBarrier"/> needs
    /// lowering: on backends without a native group vote (Metal and OpenCL C
    /// below 2.0), and on targets whose native vote not every thread reaches (see
    /// <see cref="_lowersWorkGroupFunctions"/>).
    /// </summary>
    private bool LowersPredicateBarrier(PredicateBarrier barrier) =>
        barrier.Kind == PredicateBarrierKind.GroupLevel &&
        (_lacksWorkGroupFunctions ||
            specification.AcceleratorType == AcceleratorType.Metal ||
            _lowersWorkGroupFunctions);

    /// <summary>
    /// Lowers a group-level <see cref="PredicateBarrier"/> on backends without
    /// a native group vote (Metal and OpenCL C below 2.0) to a group all-reduce
    /// over the predicate. A predicate barrier whose result is unused is lowered
    /// to the barrier alone.
    /// </summary>
    private Value? LowerPredicateBarrier(
        ref BasicBlockTransform transform,
        PredicateBarrier barrier)
    {
        if (!LowersPredicateBarrier(barrier))
            return barrier;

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
        // Every thread reaches the first barrier of the group all-reduce after
        // its earlier memory operations, and the result after the last barrier,
        // so the all-reduce synchronizes all threads of the group, as a
        // predicate barrier does, also in a group of one warp
        var result = CreateGroupReduce(
            ref transform,
            location,
            data,
            identity,
            op,
            ArithmeticFlags.None,
            allReduce: true,
            barrier,
            synchronizes: true);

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
    /// flags. In a single-warp group, it is a warp reduction, which is followed
    /// by a group barrier if <paramref name="synchronizes"/> is true.
    /// </summary>
    private Value CreateGroupReduce(
        ref BasicBlockTransform transform,
        Location location,
        Value data,
        Value identity,
        BinaryArithmeticKind op,
        ArithmeticFlags flags,
        bool allReduce,
        BasicBlockValue site,
        bool synchronizes)
    {
        if (_singleWarp)
        {
            var singleWarpResult = transform.CreateWarpReduce(
                location,
                data,
                op,
                flags,
                allReduce ? WarpReduceKind.AllReduce : WarpReduceKind.Reduce)
                .AsNotNull();
            if (synchronizes)
                CreateSingleWarpBarrier(transform, location);
            return singleWarpResult;
        }

        // Obtain thread indices
        var laneIdx = transform.CreateSubGroupLaneIndexValue(location);
        var warpIdx = transform.CreateSubGroupIndexValue(location);

        // --- Shared memory allocation ---
        var view = CreateScratchView(transform, location, data.Type, allReduce);

        // --- Step 0: Initialize all slots to identity, or mask them ---
        var numWarps = PrepareWarpSlots(
            ref transform,
            location,
            view,
            laneIdx,
            identity,
            site);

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
        //   slot >= numWarps → reads identity (from step 0, or masked)
        // WarpReduce combines them; identity in unused slots is neutral. The
        // first warp has a lane for every slot, so only its result is complete.
        var val = CombineWarpSlots(
            ref transform,
            location,
            view,
            laneIdx,
            identity,
            numWarps,
            op,
            flags);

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
        var result = PublishTotalFromFirstWarp(
            transform,
            location,
            view,
            warpIdx,
            total);

        // No barrier after the load of the published total: the next call from
        // this call site, such as in the next iteration of a loop, stores to the
        // per-warp slots only after the publishing barrier of this call, which
        // follows every load of them, and to the published slots only after its
        // own per-warp barrier, which follows every load of the published total
        return result;
    }

    /// <summary>
    /// Allocates the shared memory of a group reduction or scan: one slot per
    /// lane and round, which covers every warp of the largest group, and if the
    /// first warp publishes its results, a second set of slots for them, a slot
    /// that takes the stores of the other warps,
    /// <paramref name="publishedTotals"/> slots for values that the first warp
    /// publishes to all warps, and <paramref name="publishedSets"/> - 1 more
    /// sets of published slots after them.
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
        int publishedTotals = 0,
        int publishedSets = 1)
    {
        var slots = transform.CreatePrimitiveValue(
            location,
            publishes
                ? (1 + publishedSets) * _scratchSlots + 1 + publishedTotals
                : _scratchSlots);
        var sharedGlobal = transform.ModuleBuilder.CreateGlobal(
            location,
            elementType,
            MemoryAddressSpace.Shared,
            slots);
        return transform.CreateNewView(location, sharedGlobal, slots).AsNotNull();
    }

    /// <summary>
    /// Returns the slot <paramref name="offset"/> slots after the slot that the
    /// current lane combines in the first round.
    /// </summary>
    private static Value CreateSlot(
        BasicBlockTransform transform,
        Location location,
        Value laneIdx,
        int offset) =>
        offset == 0
            ? laneIdx
            : transform.CreateArithmetic(
                location,
                laneIdx,
                transform.CreatePrimitiveValue(location, offset),
                BinaryArithmeticKind.Add).AsNotNull();

    /// <summary>
    /// Emits a loop over the rounds of the per-warp slots for a warp size unknown
    /// at compile time, and continues <paramref name="transform"/> in the block
    /// after it. Round k gives lane i the slot k * warpDim + i, and the rounds
    /// run until they cover the warps of the group, so every lane of a warp runs
    /// the same rounds. Lanes whose slot is beyond the per-warp slots have none.
    /// </summary>
    /// <remarks>
    /// The values that a round passes to the next live in local variables, which
    /// <see cref="SSAConstruction"/> turns into phi values. The loop contains no
    /// barrier, so a short last warp, whose warp dimension can be smaller, may
    /// run other rounds than the others; only the first warp publishes results.
    /// </remarks>
    /// <returns>The values that the last round computed.</returns>
    private Value[] CreateRoundLoop(
        ref BasicBlockTransform transform,
        Location location,
        Value[] initialValues,
        RoundBody body)
    {
        var method = transform.MethodTransform;
        var intType = transform.ModuleBuilder.GetPrimitiveType(BasicValueType.Int32);
        var zero = transform.CreatePrimitiveValue(location, 0);

        // The first slot of the round and the carried values
        var firstVariable = transform.CreateAlloca(location, intType).AsNotNull();
        transform.CreateStore(location, firstVariable, zero);
        var variables = new Value[initialValues.Length];
        for (int i = 0; i < variables.Length; ++i)
        {
            variables[i] = transform.CreateAlloca(
                location,
                initialValues[i].Type).AsNotNull();
            transform.CreateStore(location, variables[i], initialValues[i]);
        }

        var loop = method.CreateBasicBlock(location, "groupCollectiveRound")
            .AsNotNullCast<BasicBlockTransform>();
        var exit = method.CreateBasicBlock(location, "groupCollectiveRoundsDone")
            .AsNotNullCast<BasicBlockTransform>();
        transform.CreateUnconditionalTermination(loop.BasicBlock);

        // The slot of the lane in this round
        var first = loop.CreateLoad(location, firstVariable).AsNotNull();
        var carried = new Value[variables.Length];
        for (int i = 0; i < carried.Length; ++i)
            carried[i] = loop.CreateLoad(location, variables[i]).AsNotNull();
        var slot = loop.CreateArithmetic(
            location,
            first,
            loop.CreateSubGroupLaneIndexValue(location),
            BinaryArithmeticKind.Add).AsNotNull();
        var hasSlot = loop.CreateCompare(
            location,
            slot,
            loop.CreatePrimitiveValue(location, _scratchSlots),
            CompareKind.LessThan).AsNotNull();
        var safeSlot = loop.CreatePredicate(location, hasSlot, slot, zero)
            .AsNotNull();

        var next = body(loop, safeSlot, hasSlot, carried);
        for (int i = 0; i < variables.Length; ++i)
            loop.CreateStore(location, variables[i], next[i]);

        // The next round, if the warps of the group need it:
        // first + warpDim < ceil(groupDim / warpDim)
        // The bound is the group dimension, while PrepareWarpSlots counts the
        // warps by the group thread count of an implicit launch. This is
        // consistent: a slot that a round reaches beyond the threads of the
        // group is masked and holds the identity, so it does not change a result.
        var warpDim = loop.CreateSubGroupDimensionValue(location);
        var nextFirst = loop.CreateArithmetic(
            location,
            first,
            warpDim,
            BinaryArithmeticKind.Add).AsNotNull();
        loop.CreateStore(location, firstVariable, nextFirst);
        var groupDimPlusWarp = loop.CreateArithmetic(
            location,
            loop.CreateGroupDimensionValue(location),
            warpDim,
            BinaryArithmeticKind.Add).AsNotNull();
        var numWarps = loop.CreateArithmetic(
            location,
            loop.CreateArithmetic(
                location,
                groupDimPlusWarp,
                loop.CreatePrimitiveValue(location, 1),
                BinaryArithmeticKind.Sub).AsNotNull(),
            warpDim,
            BinaryArithmeticKind.Div).AsNotNull();
        var hasNextRound = loop.CreateCompare(
            location,
            nextFirst,
            numWarps,
            CompareKind.LessThan).AsNotNull();
        loop.CreateConditionalTermination(
            hasNextRound,
            loop.BasicBlock,
            exit.BasicBlock);

        transform = exit;
        var results = new Value[variables.Length];
        for (int i = 0; i < results.Length; ++i)
            results[i] = exit.CreateLoad(location, variables[i]).AsNotNull();
        return results;
    }

    /// <summary>
    /// Stores <paramref name="value"/> to the per-warp slots of the current
    /// lane in every round.
    /// </summary>
    /// <remarks>
    /// If the warp size is unknown at compile time, the lanes without a slot in
    /// a round store the value to the first slot, which every thread initializes
    /// with the same value.
    /// </remarks>
    private void InitializeWarpSlots(
        ref BasicBlockTransform transform,
        Location location,
        Value view,
        Value laneIdx,
        Value value)
    {
        if (_loopsOverRounds)
        {
            CreateRoundLoop(
                ref transform,
                location,
                [],
                (loop, slot, _, _) =>
                {
                    var address = loop.CreateLoadElementAddress(
                        location,
                        view,
                        slot).AsNotNull();
                    loop.CreateStore(location, address, value);
                    return [];
                });
            return;
        }

        for (int round = 0; round < _rounds; ++round)
        {
            var slot = CreateSlot(transform, location, laneIdx, round * _lanes);
            var address = transform.CreateLoadElementAddress(
                location,
                view,
                slot).AsNotNull();
            transform.CreateStore(location, address, value);
        }
    }

    /// <summary>
    /// Prepares the per-warp slots of a group collective before the warps store
    /// to them. If every thread of a group reaches the collective (see
    /// <see cref="IsInitFree"/>), every warp of the group stores its slot, so
    /// the slots need no initialization: the loads replace the slots of the
    /// warps beyond the group by the identity. This saves the stores of the
    /// identity and a barrier, and returns the number of warps of the group,
    /// which bounds the slots to load. Otherwise, the warps of the threads beyond
    /// the extent of an implicitly grouped launch, or of the threads that return
    /// before the collective, may store no slot, so every thread stores the
    /// identity to the slots of its lane, followed by a barrier, and this returns
    /// null.
    /// </summary>
    /// <remarks>
    /// Multiple warps write the same value to the same slot, which is a benign
    /// race on SIMT architectures (all writers agree on value).
    /// </remarks>
    private Value? PrepareWarpSlots(
        ref BasicBlockTransform transform,
        Location location,
        Value view,
        Value laneIdx,
        Value identity,
        BasicBlockValue site)
    {
        if (!IsInitFree(site))
        {
            InitializeWarpSlots(ref transform, location, view, laneIdx, identity);
            transform.CreateBarrier(location, BarrierKind.GroupLevel);
            return null;
        }

        // ceil(groupThreads / warpDim): the first warp has the full warp
        // dimension, and only its results are complete
        var warpDim = _loopsOverRounds
            ? transform.CreateSubGroupDimensionValue(location)
            : transform.CreatePrimitiveValue(location, _lanes);
        var groupThreads = _countsGroupThreads
            ? transform.CreateGroupThreadCountValue(location)
            : transform.CreateGroupDimensionValue(location);
        var groupThreadsPlusWarp = transform.CreateArithmetic(
            location,
            groupThreads,
            warpDim,
            BinaryArithmeticKind.Add).AsNotNull();
        return transform.CreateArithmetic(
            location,
            transform.CreateArithmetic(
                location,
                groupThreadsPlusWarp,
                transform.CreatePrimitiveValue(location, 1),
                BinaryArithmeticKind.Sub).AsNotNull(),
            warpDim,
            BinaryArithmeticKind.Div).AsNotNull();
    }

    /// <summary>
    /// Returns <paramref name="value"/>, the per-warp slot
    /// <paramref name="slot"/>, or <paramref name="identity"/> if the slot
    /// belongs to no warp of the group (see <see cref="PrepareWarpSlots"/>).
    /// </summary>
    /// <remarks>
    /// In a launch without initialization of the slots, the loads of the slots
    /// beyond the number of warps read shared memory that no warp has stored.
    /// This is intended: the select discards such a value, so its content does
    /// not matter, and the load itself is in bounds, as the slots cover every warp
    /// of the largest group.
    /// </remarks>
    private static Value MaskWarpSlot(
        BasicBlockTransform transform,
        Location location,
        Value slot,
        Value value,
        Value identity,
        Value? numWarps)
    {
        if (numWarps is null)
            return value;
        var isWarp = transform.CreateCompare(
            location,
            slot,
            numWarps,
            CompareKind.LessThan).AsNotNull();
        return transform.CreatePredicate(location, isWarp, value, identity)
            .AsNotNull();
    }

    /// <summary>
    /// Loads the per-warp slot of the current lane in a round of a loop over the
    /// rounds, or <paramref name="identity"/> if the lane has none or the slot
    /// belongs to no warp of the group.
    /// </summary>
    private static Value LoadRoundSlot(
        BasicBlockTransform loop,
        Location location,
        Value view,
        Value slot,
        Value hasSlot,
        Value identity,
        Value? numWarps)
    {
        var address = loop.CreateLoadElementAddress(location, view, slot).AsNotNull();
        var value = loop.CreateLoad(location, address).AsNotNull();
        return loop.CreatePredicate(
            location,
            hasSlot,
            MaskWarpSlot(loop, location, slot, value, identity, numWarps),
            identity).AsNotNull();
    }

    /// <summary>
    /// Loads the per-warp slots of the current lane, one per round: the slots
    /// laneIdx, laneIdx + lanes, laneIdx + 2 * lanes and so on, or
    /// <paramref name="identity"/> for a slot that belongs to no warp of the
    /// group.
    /// </summary>
    private Value[] LoadWarpSlots(
        BasicBlockTransform transform,
        Location location,
        Value view,
        Value laneIdx,
        Value identity,
        Value? numWarps)
    {
        var slots = new Value[_rounds];
        for (int round = 0; round < _rounds; ++round)
        {
            var slot = CreateSlot(transform, location, laneIdx, round * _lanes);
            var address = transform.CreateLoadElementAddress(
                location,
                view,
                slot).AsNotNull();
            slots[round] = MaskWarpSlot(
                transform,
                location,
                slot,
                transform.CreateLoad(location, address).AsNotNull(),
                identity,
                numWarps);
        }
        return slots;
    }

    /// <summary>
    /// Combines the per-warp slots of the current lane with the operation, one
    /// per round.
    /// </summary>
    private Value CombineWarpSlots(
        ref BasicBlockTransform transform,
        Location location,
        Value view,
        Value laneIdx,
        Value identity,
        Value? numWarps,
        BinaryArithmeticKind op,
        ArithmeticFlags flags)
    {
        if (_loopsOverRounds)
        {
            return CreateRoundLoop(
                ref transform,
                location,
                [identity],
                (loop, slot, hasSlot, carried) =>
                [
                    loop.CreateArithmetic(
                        location,
                        carried[0],
                        LoadRoundSlot(
                            loop,
                            location,
                            view,
                            slot,
                            hasSlot,
                            identity,
                            numWarps),
                        op,
                        flags).AsNotNull(),
                ])[0];
        }

        var slots = LoadWarpSlots(
            transform,
            location,
            view,
            laneIdx,
            identity,
            numWarps);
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
        return val;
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
    /// Emits a loop over the rounds of the per-warp slots for a warp size unknown
    /// at compile time, which computes the exclusive prefix of every per-warp
    /// slot, and in which the lanes of the first warp store the prefix of the
    /// slot of every round to its published slot. The other warps and the lanes
    /// without a slot store to the slot that nobody reads.
    /// </summary>
    /// <returns>The total of all per-warp slots.</returns>
    private Value ScanWarpSlotsInRounds(
        ref BasicBlockTransform transform,
        Location location,
        Value view,
        Value warpIdx,
        Value identity,
        Value? numWarps,
        BinaryArithmeticKind op,
        ArithmeticFlags flags) =>
        ScanSplitWarpSlotsInRounds(
            ref transform,
            location,
            view,
            warpIdx,
            identity,
            numWarps,
            op,
            flags,
            (_, value) => [value],
            [_scratchSlots])[0];

    /// <summary>
    /// Emits a loop over the rounds of the per-warp slots for a warp size unknown
    /// at compile time, which splits every per-warp slot into parts, computes the
    /// exclusive prefix of every part, and in which the lanes of the first warp
    /// store the prefixes of part i to the published slots from
    /// <paramref name="publishedBases"/>[i] on. If
    /// <paramref name="inFirstWarp"/>, only the first warp runs the loop.
    /// </summary>
    /// <returns>The totals of the parts of all per-warp slots.</returns>
    private Value[] ScanSplitWarpSlotsInRounds(
        ref BasicBlockTransform transform,
        Location location,
        Value view,
        Value warpIdx,
        Value identity,
        Value? numWarps,
        BinaryArithmeticKind op,
        ArithmeticFlags flags,
        Func<BasicBlockTransform, Value, Value[]> split,
        int[] publishedBases,
        bool inFirstWarp = false)
    {
        Value? isFirstWarp = inFirstWarp
            ? null
            : transform.CreateCompare(
                location,
                warpIdx,
                transform.CreatePrimitiveValue(location, 0),
                CompareKind.Equal).AsNotNull();
        var initial = new Value[publishedBases.Length];
        Array.Fill(initial, identity);
        return CreateRoundLoop(
            ref transform,
            location,
            initial,
            (loop, slot, hasSlot, carried) =>
            {
                var parts = split(
                    loop,
                    LoadRoundSlot(
                        loop,
                        location,
                        view,
                        slot,
                        hasSlot,
                        identity,
                        numWarps));
                var unreadSlot = loop.CreatePrimitiveValue(location, 2 * _scratchSlots);
                var next = new Value[parts.Length];
                for (int i = 0; i < parts.Length; ++i)
                {
                    var prefix = loop.CreateArithmetic(
                        location,
                        carried[i],
                        loop.CreateWarpScan(
                            location,
                            parts[i],
                            op,
                            flags,
                            WarpScanKind.Exclusive,
                            identity).AsNotNull(),
                        op,
                        flags).AsNotNull();

                    var publishedSlot = loop.CreateArithmetic(
                        location,
                        slot,
                        loop.CreatePrimitiveValue(location, publishedBases[i]),
                        BinaryArithmeticKind.Add).AsNotNull();
                    var storeSlot = loop.CreatePredicate(
                        location,
                        hasSlot,
                        isFirstWarp is null
                            ? publishedSlot
                            : loop.CreatePredicate(
                                location,
                                isFirstWarp,
                                publishedSlot,
                                unreadSlot).AsNotNull(),
                        unreadSlot).AsNotNull();
                    var storeAddr = loop.CreateLoadElementAddress(
                        location,
                        view,
                        storeSlot).AsNotNull();
                    loop.CreateStore(location, storeAddr, prefix);

                    var roundTotal = loop.CreateWarpReduce(
                        location,
                        parts[i],
                        op,
                        flags,
                        WarpReduceKind.AllReduce).AsNotNull();
                    next[i] = loop.CreateArithmetic(
                        location,
                        carried[i],
                        roundTotal,
                        op,
                        flags).AsNotNull();
                }
                return next;
            });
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
        Value warpIdx,
        Value[] values)
    {
        StoreFromFirstWarp(
            transform,
            location,
            view,
            laneIdx,
            warpIdx,
            values,
            _scratchSlots);
        return LoadPublishedSlot(
            transform,
            location,
            view,
            warpIdx,
            transform.CreatePrimitiveValue(location, _scratchSlots));
    }

    /// <summary>
    /// Stores the values of the lanes of the first warp, one per round, to the
    /// published slots from <paramref name="publishedBase"/> on, and those of
    /// the other warps to the slot that nobody reads (see
    /// <see cref="PublishFromFirstWarp"/>). If <paramref name="inFirstWarp"/>,
    /// only the first warp runs the stores.
    /// </summary>
    private void StoreFromFirstWarp(
        BasicBlockTransform transform,
        Location location,
        Value view,
        Value laneIdx,
        Value warpIdx,
        Value[] values,
        int publishedBase,
        bool inFirstWarp = false)
    {
        Value? isFirstWarp = inFirstWarp
            ? null
            : transform.CreateCompare(
                location,
                warpIdx,
                transform.CreatePrimitiveValue(location, 0),
                CompareKind.Equal).AsNotNull();
        for (int round = 0; round < values.Length; ++round)
        {
            var publishedSlot = CreateSlot(
                transform,
                location,
                laneIdx,
                publishedBase + round * _lanes);
            var storeSlot = isFirstWarp is null
                ? publishedSlot
                : transform.CreatePredicate(
                    location,
                    isFirstWarp,
                    publishedSlot,
                    transform.CreatePrimitiveValue(
                        location,
                        2 * _scratchSlots)).AsNotNull();
            var storeAddr = transform.CreateLoadElementAddress(
                location,
                view,
                storeSlot).AsNotNull();
            transform.CreateStore(location, storeAddr, values[round]);
        }
    }

    /// <summary>
    /// Branches to a new block that only the first warp runs, and continues
    /// <paramref name="transform"/> in the block after it, which every warp
    /// reaches. The condition is the same in all lanes of a warp, so the warp
    /// collectives of the new block run in whole warps.
    /// </summary>
    /// <returns>
    /// The block of the first warp, which the caller terminates with a branch
    /// to the block of <paramref name="transform"/>.
    /// </returns>
    private static BasicBlockTransform CreateFirstWarpBranch(
        ref BasicBlockTransform transform,
        Location location,
        Value isFirstWarp)
    {
        var method = transform.MethodTransform;
        var firstWarp = method.CreateBasicBlock(location, "groupCollectiveFirstWarp")
            .AsNotNullCast<BasicBlockTransform>();
        var allWarps = method.CreateBasicBlock(location, "groupCollectiveAllWarps")
            .AsNotNullCast<BasicBlockTransform>();
        transform.CreateConditionalTermination(
            isFirstWarp,
            firstWarp.BasicBlock,
            allWarps.BasicBlock);
        transform = allWarps;
        return firstWarp;
    }

    /// <summary>
    /// Publishes the total that the first warp computed to all warps: its lanes
    /// store it to the first published slot, the other warps to the slot that
    /// nobody reads, and after a barrier every thread loads the first published
    /// slot.
    /// </summary>
    private BasicBlockValue PublishTotalFromFirstWarp(
        BasicBlockTransform transform,
        Location location,
        Value view,
        Value warpIdx,
        Value total)
    {
        var published = transform.CreatePrimitiveValue(location, _scratchSlots);
        var isFirstWarp = transform.CreateCompare(
            location,
            warpIdx,
            transform.CreatePrimitiveValue(location, 0),
            CompareKind.Equal).AsNotNull();
        var storeSlot = transform.CreatePredicate(
            location,
            isFirstWarp,
            published,
            transform.CreatePrimitiveValue(location, 2 * _scratchSlots)).AsNotNull();
        var storeAddr = transform.CreateLoadElementAddress(
            location,
            view,
            storeSlot).AsNotNull();
        transform.CreateStore(location, storeAddr, total);
        transform.CreateBarrier(location, BarrierKind.GroupLevel);

        var readAddr = transform.CreateLoadElementAddress(
            location,
            view,
            published).AsNotNull();
        return transform.CreateLoad(location, readAddr).AsNotNull();
    }

    /// <summary>
    /// Emits the barrier after the first warp has published its values, and
    /// loads the published slot of the warp of the current thread, which is
    /// <paramref name="published"/> slots after its per-warp slot.
    /// </summary>
    private static BasicBlockValue LoadPublishedSlot(
        BasicBlockTransform transform,
        Location location,
        Value view,
        Value warpIdx,
        Value published,
        bool barrier = true)
    {
        if (barrier)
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
    /// Returns the identity of the warp scans, reductions and per-warp slots
    /// that a group scan or reduction is lowered to: the identity of the
    /// collective if it is the neutral element of its operation (either zero for
    /// a float addition), and the neutral element otherwise, so that a
    /// non-neutral identity is not applied once per warp scan or unused slot,
    /// but once to the result (see <see cref="ApplyScanIdentity"/> and
    /// <see cref="LowerReduce"/>).
    /// </summary>
    private static Value CreateInnerIdentity(
        BasicBlockTransform transform,
        Location location,
        BinaryArithmeticKind operation,
        BasicValueType type,
        bool isUnsigned,
        Value collectiveIdentity)
    {
        if (NeutralElements.Get(operation, type, isUnsigned) is not
            PrimitiveValueBox neutral)
        {
            return collectiveIdentity;
        }
        return NeutralElements.IsNeutral(collectiveIdentity, operation, type, isUnsigned)
            ? collectiveIdentity
            : transform.CreatePrimitiveValue(location, neutral);
    }

    /// <summary>
    /// Returns the result of a lowered group scan whose inner scans started at
    /// the neutral element instead of its identity (see
    /// <see cref="CreateInnerIdentity"/>): the identity combined with the
    /// result of the inner scans, so that the scan applies the identity exactly
    /// once. The first thread of an exclusive scan gets the identity, and every
    /// other thread the identity combined with the values of the threads before
    /// it; an inclusive scan combines the identity with the values of the first
    /// thread up to this thread.
    /// </summary>
    /// <param name="transform">The current transform.</param>
    /// <param name="scan">The group scan.</param>
    /// <param name="scanIdentity">The identity of the scan.</param>
    /// <param name="identity">The identity of the inner scans.</param>
    /// <param name="result">The result of the inner scans.</param>
    private static Value ApplyScanIdentity(
        BasicBlockTransform transform,
        GroupScan scan,
        Value scanIdentity,
        Value identity,
        Value result) =>
        identity == scanIdentity
            ? result
            : transform.CreateArithmetic(
                scan.Location,
                scanIdentity,
                result,
                scan.IntrinsicOp!.Value,
                scan.IntrinsicFlags).AsNotNull();

    /// <summary>
    /// Lowers a <see cref="GroupScan"/> to shared memory + warp scan
    /// + warp reduce + barrier + shuffle sequences.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Algorithm (3 barriers):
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
    /// </list>
    /// </para>
    /// <para>
    /// If the warp size is unknown at compile time, steps 3 and 4 are a loop over
    /// the rounds (see <see cref="ScanWarpSlotsInRounds"/>).
    /// </para>
    /// </remarks>
    private Value? LowerScan(
        ref BasicBlockTransform transform,
        GroupScan scan)
    {
        if (!scan.HasIntrinsicOperation)
            throw CollectiveDiagnostics.UnsupportedOperation(scan);
        if (KeepsNativeScan(scan))
            return scan;

        var location = scan.Location;
        var data = transform.Rewrite(scan.Variable).AsNotNull();
        var scanIdentity = transform.Rewrite(scan.Identity).AsNotNull();
        var identity = CreateInnerIdentity(
            transform,
            location,
            scan.IntrinsicOp!.Value,
            scan.BasicValueType,
            scan.IsUnsigned,
            scanIdentity);
        var op = scan.IntrinsicOp!.Value;
        var flags = scan.IntrinsicFlags;
        var warpScanKind = scan.Kind == GroupScanKind.Inclusive
            ? WarpScanKind.Inclusive
            : WarpScanKind.Exclusive;

        if (identity != scanIdentity && HasNativeScan(scan))
        {
            // The native scan of the neutral element, which an exclusive scan
            // gives the first thread as +0.0 for a float addition
            var nativeIdentity =
                scan.Kind == GroupScanKind.Exclusive && op == BinaryArithmeticKind.Add
                    ? transform.CreatePrimitiveValue(
                        location,
                        new PrimitiveValueBox(scan.BasicValueType, 0L))
                    : identity;
            var nativeResult = transform.CreateGroupScan(
                location,
                data,
                op,
                flags,
                scan.Kind,
                nativeIdentity).AsNotNull();
            return ApplyScanIdentity(
                transform,
                scan,
                scanIdentity,
                identity,
                nativeResult);
        }

        if (_singleWarp)
        {
            var singleWarpResult = transform.CreateWarpScan(
                location,
                data,
                op,
                flags,
                warpScanKind,
                identity).AsNotNull();
            if (_singleWarpCollectiveBarriers)
                CreateSingleWarpBarrier(transform, location);
            return ApplyScanIdentity(
                transform,
                scan,
                scanIdentity,
                identity,
                singleWarpResult);
        }

        // Obtain thread indices
        var laneIdx = transform.CreateSubGroupLaneIndexValue(location);
        var warpIdx = transform.CreateSubGroupIndexValue(location);

        // --- Shared memory allocation ---
        var view = CreateScratchView(transform, location, data.Type, true);

        // --- Step 0: Initialize all slots to identity, or mask them ---
        var numWarps = PrepareWarpSlots(
            ref transform,
            location,
            view,
            laneIdx,
            identity,
            scan);

        // --- Step 1: Per-warp scan ---
        // Use the requested scan kind directly. LowerWarpCollectives
        // handles the Inclusive→Exclusive conversion internally.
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
        // Slots beyond numWarps hold identity from Step 0, or are masked.
        // --- Step 4: The first warp publishes the prefix of every warp ---
        // Lane W of the first warp holds the prefix of warp W. A last warp
        // with fewer lanes than the group has warps has no lane W of its own.
        BasicBlockValue myWarpPrefix;
        if (_loopsOverRounds)
        {
            ScanWarpSlotsInRounds(
                ref transform,
                location,
                view,
                warpIdx,
                identity,
                numWarps,
                op,
                flags);
            myWarpPrefix = LoadPublishedSlot(
                transform,
                location,
                view,
                warpIdx,
                transform.CreatePrimitiveValue(location, _scratchSlots));
        }
        else
        {
            var warpTotals = LoadWarpSlots(
                transform,
                location,
                view,
                laneIdx,
                identity,
                numWarps);
            var (exclusivePrefixes, _) = CreateCrossWarpScan(
                transform,
                location,
                warpTotals,
                op,
                flags,
                identity,
                computesTotal: false);
            myWarpPrefix = PublishFromFirstWarp(
                transform,
                location,
                view,
                laneIdx,
                warpIdx,
                exclusivePrefixes);
        }

        // No barrier after the load of the published prefix, as for a group
        // all-reduce (see CreateGroupReduce)

        // --- Step 5: Combine prefix with per-warp result ---
        var result = transform.CreateArithmetic(
            location,
            myWarpPrefix,
            perWarpResult,
            op,
            flags).AsNotNull();
        return ApplyScanIdentity(
            transform,
            scan,
            scanIdentity,
            identity,
            result);
    }

    /// <summary>
    /// Lowers a <see cref="GroupRadixSort"/> into a shared-memory-based
    /// least significant digit radix sort with digits of
    /// <see cref="RadixDigitBits"/> bits, using warp scans and reductions of
    /// packed digit counts to compute target positions, with shared memory
    /// scatter for the data exchange.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Algorithm (1 barrier, then 3 barriers per digit, fully unrolled over
    /// NumBits, whose last digit has 1 bit if NumBits is odd):
    /// <list type="number">
    /// <item>Init the per-warp slots of the scratch to 0 via benign race,
    /// barrier (once for all digits), unless every thread of a group reaches
    /// the sort and the loads mask the slots instead (see
    /// <see cref="PrepareWarpSlots"/>)</item>
    /// <item>Extract the current digit from the element of each thread</item>
    /// <item>Per-warp exclusive scan and total of a flag with one byte per
    /// digit value (16 bits of a long if a warp can have more than
    /// <see cref="MaxByteCountLanes"/> lanes): the rank of an element among
    /// the elements of its digit value in its warp, and the counts of the digit
    /// values of the warp; all lanes store the counts to scratch[warpIdx],
    /// barrier</item>
    /// <item>Only the first warp, in a branch that the other warps skip,
    /// splits the counts of every warp into two ints of two 16-bit fields (the
    /// counts of a group need more than a byte), scans both across the warps,
    /// adds the totals of the smaller digit values, and publishes the offsets of
    /// the digit values in every warp; barrier</item>
    /// <item>Compute target: the published offset of the digit value in the
    /// warp of the element plus the rank in the warp</item>
    /// <item>Scatter through shared memory, barrier, read back</item>
    /// </list>
    /// A rank in the warp and the warps in order keep every pass stable.
    /// </para>
    /// <para>
    /// The scans and reductions are inlined as WarpScan + WarpReduce + shared
    /// memory + barrier sequences (same pattern as <see cref="LowerScan"/> and
    /// <see cref="LowerReduce"/>), so <see cref="LowerWarpCollectives"/> can
    /// further lower them to shuffle sequences. If the warp size is unknown at
    /// compile time, the init and the cross-warp scans of every digit are loops
    /// over the rounds, the totals are complete only after the last round, and
    /// so the first warp publishes the prefixes of every warp and the totals,
    /// whose sums every thread computes.
    /// </para>
    /// <para>
    /// The branch of the first warp splits the block of the sort, so the sort
    /// is lowered as a site (see <see cref="LowerSite"/>) also if the warp size
    /// is known. The condition is uniform in every warp, and the barriers are
    /// outside of the branch, so all threads of the group reach every barrier.
    /// The per-warp counts take a byte per digit value, which holds the counts
    /// of warps of up to 255 lanes: every known warp size of a target with more
    /// than one warp per group, and every sub-group size of an OpenCL GPU.
    /// </para>
    /// <para>
    /// The targets of a digit are a permutation of the threads, so the scatter
    /// stores to the slot of every thread, and each thread reads back only its
    /// own slot. The element of the next digit is therefore the value read
    /// back, and the threads never store their elements to the shared data
    /// array before a scatter. Every store to the shared memory of the sort has
    /// a barrier between it and every access of another thread to the same
    /// slot:
    /// <list type="bullet">
    /// <item>The scatter of a digit and its read-back are separated by the
    /// scatter barrier, the read-back and the scatter of the next digit by the
    /// two barriers of the next digit.</item>
    /// <item>The per-warp slots are stored after the init barrier and after
    /// the barrier of the published values of the previous digit, which
    /// follows every load of them. Slots beyond the number of warps keep the 0
    /// of the init, as no warp stores to them, or are masked at the
    /// loads.</item>
    /// <item>The published slots and totals are stored after the per-warp
    /// barrier of the digit, which follows the scatter barrier of the previous
    /// digit and so every load of them.</item>
    /// <item>The next call from the same call site, such as in the next
    /// iteration of a loop, stores the init or its first per-warp slots after
    /// the scatter barrier of the last digit, which follows every load of the
    /// scratch, and scatters after its own barriers of the first digit.</item>
    /// </list>
    /// </para>
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private Value? LowerRadixSort(
        ref BasicBlockTransform transform,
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
        var readBackAddr = transform.CreateLoadElementAddress(
            location, sharedData, threadIdx).AsNotNull();

        if (_singleWarp)
        {
            return LowerRankedRadixSort(
                transform,
                location,
                data,
                extractTarget,
                numBits,
                sharedData,
                readBackAddr,
                native: false,
                wideCounts: _lanes > MaxByteCountLanes,
                orderScatters: !specification.LockstepWarps);
        }
        if (UsesNativeGroupCollectives(
            GroupCollectiveFeatures.WorkGroupReduce |
            GroupCollectiveFeatures.WorkGroupScan))
        {
            return LowerRankedRadixSort(
                transform,
                location,
                data,
                extractTarget,
                numBits,
                sharedData,
                readBackAddr,
                native: true,
                wideCounts: true,
                orderScatters: true);
        }

        // --- Allocate shared scratch for scan/reduce ---
        // The per-warp counts of the digit values, packed into the four bytes of
        // an int, the published offsets (or prefixes) of the digit values 0 and
        // 1 of every warp, the slot that nobody reads, the totals of the digit
        // values 0 and 1 and of 2 and 3 (if the warp size is unknown), and the
        // published offsets (or prefixes) of the digit values 2 and 3 of every
        // warp, in 16-bit fields. If a warp can have more lanes than a byte
        // counts, such as a sub-group of a size unknown at compile time, the
        // counts of a warp are four 16-bit fields of a long, and the scratch
        // holds longs. The slot that nobody reads stays in the layout
        // of the radix sort although it never reads it: the layout is that of the
        // scratch view of the reductions and scans that publish (the warps that
        // have nothing to publish store to the slot that nobody reads), so dropping
        // it would move the slots after it and change the slot counts that the
        // slot count tests pin.
        bool wideCounts = _loopsOverRounds || _lanes > MaxByteCountLanes;
        var scratchType = transform.ModuleBuilder.GetPrimitiveType(
            wideCounts ? BasicValueType.Int64 : BasicValueType.Int32);
        Value scratchZero = wideCounts
            ? transform.CreatePrimitiveValue(location, 0L)
            : zero;
        var sharedScratch = CreateScratchView(
            transform,
            location,
            scratchType,
            publishes: true,
            publishedTotals: 2,
            publishedSets: 2);
        int lowBase = _scratchSlots;
        int highBase = 2 * _scratchSlots + 3;
        var totalLowSlot = transform.CreatePrimitiveValue(
            location,
            2 * _scratchSlots + 1);
        var totalHighSlot = transform.CreatePrimitiveValue(
            location,
            2 * _scratchSlots + 2);
        var isFirstWarp = transform.CreateCompare(
            location,
            warpIdx,
            zero,
            CompareKind.Equal).AsNotNull();
        var totalLowAddr = transform.CreateLoadElementAddress(
            location, sharedScratch, totalLowSlot).AsNotNull();
        var totalHighAddr = transform.CreateLoadElementAddress(
            location, sharedScratch, totalHighSlot).AsNotNull();

        // --- Step 1: Init the per-warp slots to 0 (benign race), or mask them ---
        // Once for all passes: every pass stores only to the slots of the warps,
        // so the slots beyond the number of warps keep the 0
        var numWarps = numBits > 0
            ? PrepareWarpSlots(
                ref transform,
                location,
                sharedScratch,
                laneIdx,
                scratchZero,
                sort)
            : null;

        var element = data;

        // Outer loop: one digit at a time (fully unrolled)
        for (int shift = 0; shift < numBits; shift += RadixDigitBits)
        {
            // --- Step 2: Extract the digit ---
            // The element of a thread is the value that it read back from its
            // own slot after the previous scatter, so it needs no store
            var digit = ExtractRadixDigit(
                transform,
                location,
                extractTarget,
                element,
                shift,
                Math.Min(RadixDigitBits, numBits - shift));

            // --- Step 3: Rank in the warp and counts of the warp ---
            // One byte (or 16 bits) per digit value: the warp exclusive scan of
            // the flags ranks every element among the elements of its digit
            // value in its warp, and the warp all-reduce counts the elements of
            // every digit value. The stores to the per-warp slots follow the
            // publish barrier of the previous pass, after which no thread loads
            // them.
            Value fieldShift = transform.CreateArithmetic(
                location,
                digit,
                transform.CreatePrimitiveValue(location, wideCounts ? 4 : 3),
                BinaryArithmeticKind.Shl).AsNotNull();
            Value scratchOne = one;
            if (wideCounts)
            {
                fieldShift = transform.CreateConvertToInt64(location, fieldShift)
                    .AsNotNull();
                scratchOne = transform.CreatePrimitiveValue(location, 1L);
            }
            var flag = transform.CreateArithmetic(
                location,
                scratchOne,
                fieldShift,
                BinaryArithmeticKind.Shl).AsNotNull();
            var warpRanks = transform.CreateWarpScan(
                location, flag, BinaryArithmeticKind.Add,
                ArithmeticFlags.None, WarpScanKind.Exclusive, scratchZero)
                .AsNotNull();
            var warpCounts = transform.CreateWarpReduce(
                location, flag, BinaryArithmeticKind.Add,
                ArithmeticFlags.None, WarpReduceKind.AllReduce).AsNotNull();
            var rank = ExtractField(
                transform,
                location,
                warpRanks,
                fieldShift,
                wideCounts ? 0xFFFF : 0xFF);
            rank = ConvertToInt32(transform, location, rank);
            var storeScratchAddr = transform.CreateLoadElementAddress(
                location, sharedScratch, warpIdx).AsNotNull();
            transform.CreateStore(location, storeScratchAddr, warpCounts);
            transform.CreateBarrier(location, BarrierKind.GroupLevel);

            // Slots beyond the number of warps still hold 0 from the init, or
            // are masked. The first warp has a lane for every slot, so only its
            // prefixes and its totals are complete, and the other warps skip
            // their scans: they wait at the publish barrier.
            // --- Step 4: The first warp publishes the offsets ---
            // The counts of a group need 16 bits, so the first warp splits the
            // counts of a warp into the counts of the digit values 0 and 1 and of
            // 2 and 3 and scans both. If the warp size is unknown, its lanes
            // store the prefixes and the totals instead of the offsets. The
            // barrier of the publish orders these stores before the loads of the
            // other threads. These stores follow the per-warp barrier of this
            // pass, and so the scatter barrier of the previous pass, which
            // follows its loads of the published slots.
            var firstWarp = CreateFirstWarpBranch(ref transform, location, isFirstWarp);
            if (_loopsOverRounds)
            {
                var totals = ScanSplitWarpSlotsInRounds(
                    ref firstWarp,
                    location,
                    sharedScratch,
                    warpIdx,
                    scratchZero,
                    numWarps,
                    BinaryArithmeticKind.Add,
                    ArithmeticFlags.None,
                    (loop, counts) => SplitDigitCounts(loop, location, counts),
                    [lowBase, highBase],
                    inFirstWarp: true);
                firstWarp.CreateStore(location, totalLowAddr, totals[0]);
                firstWarp.CreateStore(location, totalHighAddr, totals[1]);
            }
            else
            {
                // The warp size is known: the counts of a warp are the bytes of an
                // int, or the 16-bit fields of a long if the warp has more than
                // MaxByteCountLanes lanes, and are split into two ints below, so
                // the prefixes and offsets are ints here
                var counts = LoadWarpSlots(
                    firstWarp, location, sharedScratch, laneIdx, scratchZero, numWarps);
                var lowCounts = new Value[counts.Length];
                var highCounts = new Value[counts.Length];
                for (int round = 0; round < counts.Length; ++round)
                {
                    var parts = SplitDigitCounts(firstWarp, location, counts[round]);
                    lowCounts[round] = parts[0];
                    highCounts[round] = parts[1];
                }
                var (lowPrefixes, lowTotal) = CreateCrossWarpScan(
                    firstWarp, location, lowCounts, BinaryArithmeticKind.Add,
                    ArithmeticFlags.None, scratchZero, computesTotal: true);
                var (highPrefixes, highTotal) = CreateCrossWarpScan(
                    firstWarp, location, highCounts, BinaryArithmeticKind.Add,
                    ArithmeticFlags.None, scratchZero, computesTotal: true);

                // The first warp knows the totals, so it publishes the offsets
                for (int round = 0; round < counts.Length; ++round)
                {
                    var roundOffsets = AddTotalsBelow(
                        firstWarp,
                        location,
                        lowPrefixes[round],
                        highPrefixes[round],
                        lowTotal.AsNotNull(),
                        highTotal.AsNotNull());
                    lowPrefixes[round] = roundOffsets[0];
                    highPrefixes[round] = roundOffsets[1];
                }
                StoreFromFirstWarp(
                    firstWarp,
                    location,
                    sharedScratch,
                    laneIdx,
                    warpIdx,
                    lowPrefixes,
                    lowBase,
                    inFirstWarp: true);
                StoreFromFirstWarp(
                    firstWarp,
                    location,
                    sharedScratch,
                    laneIdx,
                    warpIdx,
                    highPrefixes,
                    highBase,
                    inFirstWarp: true);
            }
            firstWarp.CreateUnconditionalTermination(transform.BasicBlock);

            // --- Step 5: Compute target position ---
            // The offset of the digit value of the element in its warp: the
            // number of elements with smaller digit values in the group plus the
            // number of elements with its digit value in the warps before
            var isHigh = transform.CreateCompare(
                location,
                digit,
                transform.CreatePrimitiveValue(location, 2),
                CompareKind.GreaterEqual).AsNotNull();
            Value offsets;
            if (_loopsOverRounds)
            {
                // The totals are complete after the last round only, so every
                // thread adds the totals of the smaller digit values. The
                // published prefixes and totals have two 16-bit fields, so they
                // fit into an int also if the scratch holds longs
                var lowPrefix = ConvertToInt32(transform, location, LoadPublishedSlot(
                    transform,
                    location,
                    sharedScratch,
                    warpIdx,
                    transform.CreatePrimitiveValue(location, lowBase)));
                var highPrefix = ConvertToInt32(transform, location, LoadPublishedSlot(
                    transform,
                    location,
                    sharedScratch,
                    warpIdx,
                    transform.CreatePrimitiveValue(location, highBase),
                    barrier: false));
                var allOffsets = AddTotalsBelow(
                    transform,
                    location,
                    lowPrefix,
                    highPrefix,
                    ConvertToInt32(
                        transform,
                        location,
                        transform.CreateLoad(location, totalLowAddr).AsNotNull()),
                    ConvertToInt32(
                        transform,
                        location,
                        transform.CreateLoad(location, totalHighAddr).AsNotNull()));
                offsets = transform.CreatePredicate(
                    location,
                    isHigh,
                    allOffsets[1],
                    allOffsets[0]).AsNotNull();
            }
            else
            {
                // The published offsets of the two digit values of the element
                offsets = ConvertToInt32(transform, location, LoadPublishedSlot(
                    transform,
                    location,
                    sharedScratch,
                    warpIdx,
                    transform.CreatePredicate(
                        location,
                        isHigh,
                        transform.CreatePrimitiveValue(location, highBase),
                        transform.CreatePrimitiveValue(location, lowBase))
                        .AsNotNull()));
            }
            var offsetShift = transform.CreateArithmetic(
                location,
                transform.CreateArithmetic(
                    location,
                    digit,
                    one,
                    BinaryArithmeticKind.And).AsNotNull(),
                transform.CreatePrimitiveValue(location, 4),
                BinaryArithmeticKind.Shl).AsNotNull();
            var target = transform.CreateArithmetic(
                location,
                ExtractField(transform, location, offsets, offsetShift, 0xFFFF),
                rank,
                BinaryArithmeticKind.Add).AsNotNull();

            // --- Step 6: Scatter through shared memory ---
            // The targets are a permutation of the threads, so every slot that
            // a thread reads back is stored here. The scatter follows the two
            // barriers of this pass, and so the read-backs of the previous pass.
            var targetAddr = transform.CreateLoadElementAddress(
                location, sharedData, target).AsNotNull();
            transform.CreateStore(location, targetAddr, element);
            transform.CreateBarrier(location, BarrierKind.GroupLevel);

            // --- Step 7: Read back sorted element ---
            // No barrier before the next pass: it stores to the scratch only
            // after the publish barrier of this pass, and to the shared data
            // array only after its own two barriers
            element = transform.CreateLoad(location, readBackAddr).AsNotNull();
        }

        return element;
    }

    /// <summary>
    /// Converts a long to an int, and keeps an int.
    /// </summary>
    private static Value ConvertToInt32(
        BasicBlockTransform transform,
        Location location,
        Value value) =>
        value.BasicValueType == BasicValueType.Int64
            ? transform.CreateConvertToInt32(location, value).AsNotNull()
            : value;

    /// <summary>
    /// Extracts the digit of the given number of bits from the given bit on of
    /// the key of an element, and masks it to those bits.
    /// </summary>
    private static Value ExtractRadixDigit(
        BasicBlockTransform transform,
        Location location,
        Method extractTarget,
        Value element,
        int shift,
        int bits)
    {
        var mask = transform.CreatePrimitiveValue(location, (1 << bits) - 1);
        var callBuilder = transform.CreateCall(location, extractTarget);
        callBuilder.Add(element);
        callBuilder.Add(transform.CreatePrimitiveValue(location, shift));
        callBuilder.Add(mask);

        // The operation of the user is only told the mask: a digit with bits
        // beyond it would corrupt the counts and the ranks, so the digit is masked
        return transform.CreateArithmetic(
            location,
            callBuilder.Seal(),
            mask,
            BinaryArithmeticKind.And).AsNotNull();
    }

    /// <summary>
    /// Returns the field of the given width (a mask of ones) from the given bit
    /// on.
    /// </summary>
    private static Value ExtractField(
        BasicBlockTransform transform,
        Location location,
        Value value,
        Value shift,
        long mask) =>
        transform.CreateArithmetic(
            location,
            transform.CreateArithmetic(
                location,
                value,
                shift,
                BinaryArithmeticKind.Shr).AsNotNull(),
            value.BasicValueType == BasicValueType.Int64
                ? transform.CreatePrimitiveValue(location, mask)
                : transform.CreatePrimitiveValue(location, (int)mask),
            BinaryArithmeticKind.And).AsNotNull();

    /// <summary>
    /// Splits the counts of the four digit values of a warp, one per byte of an
    /// int, into the counts of the digit values 0 and 1 and of 2 and 3, in the
    /// two 16-bit fields of two ints, so that the sums of the counts of all
    /// warps fit. Counts in the four 16-bit fields of a long are split into the
    /// two halves of the long, which stay longs.
    /// </summary>
    private static Value[] SplitDigitCounts(
        BasicBlockTransform transform,
        Location location,
        Value counts)
    {
        if (counts.BasicValueType == BasicValueType.Int64)
        {
            var halfMask = transform.CreatePrimitiveValue(location, 0xFFFF_FFFFL);
            var lowHalf = transform.CreateArithmetic(
                location,
                counts,
                halfMask,
                BinaryArithmeticKind.And).AsNotNull();
            var highHalf = transform.CreateArithmetic(
                location,
                transform.CreateArithmetic(
                    location,
                    counts,
                    transform.CreatePrimitiveValue(location, 32L),
                    BinaryArithmeticKind.Shr).AsNotNull(),
                halfMask,
                BinaryArithmeticKind.And).AsNotNull();
            return [lowHalf, highHalf];
        }

        Value And(Value value, int mask) =>
            transform.CreateArithmetic(
                location,
                value,
                transform.CreatePrimitiveValue(location, mask),
                BinaryArithmeticKind.And).AsNotNull();
        Value Shift(Value value, int bits, BinaryArithmeticKind kind) =>
            transform.CreateArithmetic(
                location,
                value,
                transform.CreatePrimitiveValue(location, bits),
                kind).AsNotNull();
        Value Or(Value left, Value right) =>
            transform.CreateArithmetic(
                location,
                left,
                right,
                BinaryArithmeticKind.Or).AsNotNull();

        // low = c0 | c1 << 16, high = c2 | c3 << 16; the counts are at most the
        // number of lanes, so no sign bit is set
        var low = Or(
            And(counts, 0xFF),
            Shift(And(counts, 0xFF00), 8, BinaryArithmeticKind.Shl));
        var high = Or(
            And(Shift(counts, 16, BinaryArithmeticKind.Shr), 0xFF),
            And(Shift(counts, 8, BinaryArithmeticKind.Shr), 0xFF0000));
        return [low, high];
    }

    /// <summary>
    /// Returns the offsets of the four digit values in a warp, in the 16-bit
    /// fields of two ints for the digit values 0 and 1 and 2 and 3: the sums of
    /// the totals of the smaller digit values plus the prefixes of the digit
    /// values in the warps before, from the 16-bit fields of these prefixes and
    /// of the totals.
    /// </summary>
    private static Value[] AddTotalsBelow(
        BasicBlockTransform transform,
        Location location,
        Value lowPrefix,
        Value highPrefix,
        Value lowTotals,
        Value highTotals)
    {
        Value Add(Value left, Value right) =>
            transform.CreateArithmetic(
                location,
                left,
                right,
                BinaryArithmeticKind.Add).AsNotNull();
        Value Field(Value value, int shift) =>
            ExtractField(
                transform,
                location,
                value,
                transform.CreatePrimitiveValue(location, shift),
                0xFFFF);
        Value Shl16(Value value) =>
            transform.CreateArithmetic(
                location,
                value,
                transform.CreatePrimitiveValue(location, 16),
                BinaryArithmeticKind.Shl).AsNotNull();

        // The totals of the digit values below 1, below 2 and below 3
        var below1 = Field(lowTotals, 0);
        var below2 = Add(below1, Field(lowTotals, 16));
        var below3 = Add(below2, Field(highTotals, 0));

        // At most 1024 + 1024 per field, which keeps the fields apart
        return
        [
            Add(lowPrefix, Shl16(below1)),
            Add(highPrefix, Add(below2, Shl16(below3))),
        ];
    }

    /// <summary>
    /// Lowers a <see cref="GroupRadixSort"/> whose ranks need no per-warp slots:
    /// per digit, an exclusive scan of a flag of the digit value of every
    /// element, which has one field per digit value, ranks the element among
    /// the elements of its digit value, and an all-reduce of the flags counts
    /// the elements of every digit value.
    /// </summary>
    /// <remarks>
    /// <para>
    /// If every group of the target is one warp, these are warp collectives over
    /// the bytes of an int, or over the 16-bit fields of a long in warps of more
    /// than <see cref="MaxByteCountLanes"/> lanes (<paramref name="wideCounts"/>),
    /// and the elements move through shared memory with a group barrier after
    /// the scatter of every digit, which orders it before the read-backs.
    /// </para>
    /// <para>
    /// If the kernel uses the native group reductions and scans of the target
    /// (<paramref name="native"/>, see <see cref="UsesNativeGroupCollectives"/>),
    /// these are group collectives over the 16-bit fields of a long, which the
    /// backend emits natively.
    /// </para>
    /// <para>
    /// The collectives that rank the elements order no shared memory, unless
    /// the lanes of a warp of a single-warp group run in lockstep
    /// (<see cref="ArchitectureSpecification.LockstepWarps"/>), in which case
    /// every lane has read back its element before any lane scatters the next
    /// one. Otherwise (<paramref name="orderScatters"/>), a barrier before the
    /// scatter of every digit keeps it from overwriting an element that another
    /// thread has not read back, in the previous digit or, before the first
    /// digit, in the previous call from the same call site, such as in the
    /// previous iteration of a loop.
    /// </para>
    /// </remarks>
    private static Value LowerRankedRadixSort(
        BasicBlockTransform transform,
        Location location,
        Value data,
        Method extractTarget,
        int numBits,
        Value sharedData,
        Value readBackAddr,
        bool native,
        bool wideCounts,
        bool orderScatters)
    {
        // A field per digit value: bytes of an int in a warp of at most
        // MaxByteCountLanes lanes, 16 bits of a long in larger warps and in a
        // group
        int fieldBits = wideCounts ? 16 : 8;
        long fieldMask = (1L << fieldBits) - 1;
        Value zero = wideCounts
            ? transform.CreatePrimitiveValue(location, 0L)
            : transform.CreatePrimitiveValue(location, 0);
        Value one = wideCounts
            ? transform.CreatePrimitiveValue(location, 1L)
            : transform.CreatePrimitiveValue(location, 1);

        // A multiplication by ones in every field but the first sums the fields
        // below every field (the counts of the smaller digit values)
        Value belowFactor = wideCounts
            ? transform.CreatePrimitiveValue(location, 0x0001_0001_0001_0000L)
            : transform.CreatePrimitiveValue(location, 0x0101_0100);

        var element = data;
        for (int shift = 0; shift < numBits; shift += RadixDigitBits)
        {
            var digit = ExtractRadixDigit(
                transform,
                location,
                extractTarget,
                element,
                shift,
                Math.Min(RadixDigitBits, numBits - shift));
            Value fieldShift = transform.CreateArithmetic(
                location,
                digit,
                transform.CreatePrimitiveValue(location, wideCounts ? 4 : 3),
                BinaryArithmeticKind.Shl).AsNotNull();
            if (wideCounts)
            {
                fieldShift = transform.CreateConvertToInt64(location, fieldShift)
                    .AsNotNull();
            }
            var flag = transform.CreateArithmetic(
                location,
                one,
                fieldShift,
                BinaryArithmeticKind.Shl).AsNotNull();

            var ranks = native
                ? transform.CreateGroupScan(
                    location, flag, BinaryArithmeticKind.Add,
                    ArithmeticFlags.None, GroupScanKind.Exclusive, zero).AsNotNull()
                : transform.CreateWarpScan(
                    location, flag, BinaryArithmeticKind.Add,
                    ArithmeticFlags.None, WarpScanKind.Exclusive, zero).AsNotNull();
            var counts = native
                ? transform.CreateGroupReduce(
                    location, flag, BinaryArithmeticKind.Add,
                    ArithmeticFlags.None, GroupReduceKind.AllReduce, zero).AsNotNull()
                : transform.CreateWarpReduce(
                    location, flag, BinaryArithmeticKind.Add,
                    ArithmeticFlags.None, WarpReduceKind.AllReduce).AsNotNull();
            var below = transform.CreateArithmetic(
                location,
                counts,
                belowFactor,
                BinaryArithmeticKind.Mul).AsNotNull();
            Value target = transform.CreateArithmetic(
                location,
                ExtractField(transform, location, below, fieldShift, fieldMask),
                ExtractField(transform, location, ranks, fieldShift, fieldMask),
                BinaryArithmeticKind.Add).AsNotNull();
            if (wideCounts)
                target = transform.CreateConvertToInt32(location, target).AsNotNull();

            // The ranking collectives order no shared memory unless the lanes of
            // a warp run in lockstep: the barrier keeps the scatter from
            // overwriting an element that another thread has not read back, in
            // the previous digit or, before the first digit, in the previous call
            // from the same call site
            if (orderScatters)
                transform.CreateBarrier(location, BarrierKind.GroupLevel);
            var targetAddr = transform.CreateLoadElementAddress(
                location, sharedData, target).AsNotNull();
            transform.CreateStore(location, targetAddr, element);
            transform.CreateBarrier(location, BarrierKind.GroupLevel);
            element = transform.CreateLoad(location, readBackAddr).AsNotNull();
        }
        return element;
    }
}

/// <summary>
/// Lowers the first group collective of every block if the warp size is unknown
/// at compile time (see <see cref="LowerGroupCollectives"/>).
/// </summary>
/// <param name="args">The transformation args.</param>
/// <param name="lowering">The lowering of the collectives.</param>
sealed class LowerGroupCollectiveSites(
    TransformationArgs args,
    LowerGroupCollectives lowering) : Transformation(args)
{
    /// <inheritdoc/>
    protected override void OnTransform(MethodTransform transform)
    {
        base.OnTransform(transform);

        var sites = new List<BasicBlockValue>();
        foreach (var block in transform.OldMethod.Blocks)
        {
            foreach (var value in block.Values)
            {
                if (value is BasicBlockValue site && lowering.IsSite(site))
                {
                    sites.Add(site);
                    break;
                }
            }
        }

        foreach (var site in sites)
            lowering.LowerSite(transform, site);
    }
}
