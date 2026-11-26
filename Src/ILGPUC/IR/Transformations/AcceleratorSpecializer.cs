// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2019-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AcceleratorSpecializer.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Resources;
using ILGPU.Runtime;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.Roslyn.Analysis;
using System;
using System.Diagnostics;
using System.Globalization;

namespace ILGPUC.IR.Transformations;

/// <summary>
/// The native collective operations of a target, which the collective lowerings
/// use instead of their generic forms.
/// </summary>
[Flags]
enum GroupCollectiveFeatures
{
    /// <summary>
    /// No native collective operations.
    /// </summary>
    None = 0,

    /// <summary>
    /// Work-group reductions: OpenCL <c>work_group_reduce_{add,min,max}</c>.
    /// </summary>
    WorkGroupReduce = 1 << 0,

    /// <summary>
    /// Work-group scans: OpenCL
    /// <c>work_group_scan_{inclusive,exclusive}_{add,min,max}</c>.
    /// </summary>
    WorkGroupScan = 1 << 1,

    /// <summary>
    /// CUDA <c>__reduce_{add,min,max,and,or,xor}_sync</c> (sm_80 and newer) for
    /// warp reductions of 32-bit integers.
    /// </summary>
    WarpReduceSync = 1 << 2,

    /// <summary>
    /// ROCm <c>__ockl_wfred_*</c> and <c>__ockl_wfscan_*</c> (DPP) for warp
    /// reductions and scans of 32-bit and 64-bit integers.
    /// </summary>
    WaveReduceDpp = 1 << 3,

    /// <summary>
    /// Counts and ranks the lanes of a warp whose value is 0 or 1, with a warp
    /// ballot and a population count, or on targets without ballots with warp sums
    /// and prefix sums.
    /// </summary>
    BallotRank = 1 << 4,
}

/// <summary>
/// Specifies an architecture.
/// </summary>
/// <param name="Capabilities">The accelerator capabilities.</param>
/// <param name="WarpSize">The warp size (if known).</param>
/// <param name="Architecture">The accelerator architecture (or (0, 0)).</param>
/// <param name="SupportsViews">True if this accelerator supports views.</param>
/// <param name="MaxNumThreadsPerGroup">
/// The maximum number of threads in a group, which sizes the shared memory that
/// holds elements for every thread or every warp of a group.
/// </param>
/// <param name="MaxStaticSharedMemoryBytes">
/// The maximum number of bytes of a static shared memory allocation (if the limit
/// is fixed for the target). Larger allocations of shared memory per thread or per
/// warp are rejected with a diagnostic.
/// </param>
/// <param name="MaxConstantMemoryBytes">
/// The number of bytes of constant memory that the read-only tables of static arrays
/// share (if the limit is fixed for the target). Tables that do not fit are placed in
/// global memory (see <paramref name="SupportsProgramScopeGlobals"/>). Targets without
/// a limit place all tables in constant memory.
/// </param>
/// <param name="SupportsProgramScopeGlobals">
/// True if the target declares writable-address-space arrays (global memory) at
/// program scope, which the tables over the constant memory limit use. Targets that
/// do not (OpenCL C before 2.0, for which they are an optional feature of 3.0) give
/// these tables an initialized copy per thread.
/// </param>
/// <param name="FastMathFlushesToZero">
/// True if the fast math modes of this accelerator flush denormals to zero, so
/// that <see cref="XMath.FlushToZero"/> is true in these modes.
/// </param>
/// <param name="AlwaysFlushesToZero">
/// True if this accelerator flushes denormals to zero in every math mode, so
/// that <see cref="XMath.FlushToZero"/> is always true.
/// </param>
/// <param name="GroupFeatures">The native collective operations of the target.</param>
sealed record class ArchitectureSpecification(
    AcceleratorCapabilities Capabilities,
    int? WarpSize,
    AcceleratorArchitecture Architecture,
    bool SupportsViews,
    int MaxNumThreadsPerGroup,
    long? MaxStaticSharedMemoryBytes = null,
    long? MaxConstantMemoryBytes = null,
    bool SupportsProgramScopeGlobals = true,
    bool FastMathFlushesToZero = false,
    bool AlwaysFlushesToZero = false,
    GroupCollectiveFeatures GroupFeatures = GroupCollectiveFeatures.None)
{
    public AcceleratorType AcceleratorType => Capabilities.AcceleratorType;

    /// <summary>
    /// Returns true if every group of the target is one warp, such as the SIMD
    /// lanes of one call of a kernel on the CPU, so that a group collective is a
    /// warp collective.
    /// </summary>
    public bool SingleWarpGroups =>
        WarpSize is int warpSize && MaxNumThreadsPerGroup <= warpSize;

    /// <summary>
    /// Returns true if the lanes of a warp run in lockstep, as the SIMD lanes of
    /// one call of a kernel on the CPU do, so that every lane has run an
    /// operation before any lane runs the next one. The lanes of a GPU warp do
    /// not: they can be scheduled independently, and a warp collective orders no
    /// memory accesses of the lanes around it, so that shared memory that one
    /// lane writes and another one reads needs a group barrier in between.
    /// </summary>
    public bool LockstepWarps => AcceleratorType == AcceleratorType.CPU;

    /// <summary>
    /// True if the kernel is launched with an explicit group configuration, in
    /// which every thread of a group starts the kernel.
    /// </summary>
    public bool GroupedLaunch { get; init; }

    /// <summary>
    /// True if the target reads the number of threads of the current group
    /// (<see cref="GroupThreadCountValue"/>) from the device, and implicitly
    /// grouped launches run only the threads of their extent, as on Metal, which
    /// dispatches the extent with a smaller last threadgroup. Every thread that
    /// this number counts then starts the kernel body, in implicitly grouped
    /// launches too.
    /// </summary>
    public bool ExactGroupThreadCount { get; init; }

    /// <summary>
    /// Returns true if every thread of a group starts the kernel body and
    /// reaches the group collectives that no divergent branch of the kernel,
    /// such as an early return, skips, as in explicitly grouped launches and on
    /// targets with an <see cref="ExactGroupThreadCount"/>. In implicitly
    /// grouped launches, the threads beyond the extent return before the kernel
    /// body on CUDA, ROCm and OpenCL, so their warps may reach no collective.
    /// </summary>
    public bool AllThreadsReachGroupCollectives =>
        GroupedLaunch || ExactGroupThreadCount;

    /// <summary>
    /// Returns true if the target has all of the given native collective
    /// operations.
    /// </summary>
    public bool HasGroupFeatures(GroupCollectiveFeatures features) =>
        (GroupFeatures & features) == features;
}

/// <summary>
/// Represents a device specializer that instantiates device-specific constants
/// and updates device-specific functionality.
/// </summary>
/// <remarks>
/// Note that this class does not perform recursive specialization operations.
/// Debug assertion and IO stripping is handled earlier by <see cref="DebugSetter"/>.
/// </remarks>
/// <param name="args">The transformation args.</param>
/// <param name="specification">The architecture specification.</param>
sealed class AcceleratorSpecializer(
    TransformationArgs args,
    ArchitectureSpecification specification) :
    Transformation(args)
{
    private readonly bool _fastMath = args.Properties.MathMode != MathMode.Default;
    private readonly bool _flushToZero = specification.AlwaysFlushesToZero ||
        args.Properties.EnableMathFlushToZero ||
        (specification.FastMathFlushesToZero &&
            args.Properties.MathMode != MathMode.Default);
    private readonly TypeValue _intPointerType = args.Module.IntPointerType;

    /// <summary>
    /// The bytes of static shared memory of the globals mapped so far.
    /// </summary>
    private long _sharedBytes;

    /// <summary>
    /// Maps accelerator-specific values.
    /// </summary>
    protected override void OnMap(ModuleTransform transform)
    {
        base.OnMap(transform);

        MapPureValue<AcceleratorTypeValue>(
            (rewriter, value) => rewriter.Builder.CreatePrimitiveValue(
                value.Location,
                (int)specification.AcceleratorType));
        MapPureValue<FastMathValue>(
            (rewriter, value) => rewriter.Builder.CreatePrimitiveValue(
                value.Location,
                _fastMath));
        MapPureValue<FlushToZeroValue>(
            (rewriter, value) => rewriter.Builder.CreatePrimitiveValue(
                value.Location,
                _flushToZero));
        MapPureValue<AcceleratorArchitectureValue>(
            (rewriter, value) => rewriter.Builder.CreatePrimitiveValue(
                value.Location,
                (specification.Architecture.Major, specification.Architecture.Minor)));

        if (specification.WarpSize.HasValue)
        {
            MapPureValue<SubGroupDimensionValue>(
                (rewriter, value) => rewriter.Builder.CreatePrimitiveValue(
                    value.Location,
                    specification.WarpSize.Value));
        }

        MapPureValue<IntAsPointerCast>(Map);
        MapPureValue<PointerAsIntCast>(Map);

        MapModuleValue<Global>(Map);
    }

    /// <summary>
    /// Sizes a global holding elements for every thread or every warp of a group
    /// for the largest group of this accelerator, as globals are allocated
    /// statically.
    /// </summary>
    private Value? Map(ModuleTransform transform, Global global)
    {
        if (global.ArrayScale == GlobalArrayScale.None)
        {
            // A fixed allocation counts for the total of the kernel as well
            if (global.ArrayLengthMethod is null)
            {
                AddSharedBytes(
                    global,
                    (global.ArrayLength?.Int64Value ?? 1) * global.AllocType.Size);
            }
            return global;
        }

        int maxThreads = specification.MaxNumThreadsPerGroup;
        long scale = global.ArrayScale switch
        {
            GlobalArrayScale.GroupThreads => maxThreads,
            // Without a known warp size, warps of a single thread give the
            // largest number of warps in a group
            GlobalArrayScale.GroupWarps when specification.WarpSize is int warpSize =>
                (maxThreads + warpSize - 1) / warpSize,
            GlobalArrayScale.GroupWarps => maxThreads,
            _ => throw new UnreachableException(),
        };

        // Both factors are limited to int values: the product cannot overflow a long
        long elementsPerScale = global.ArrayLength.GetValueOrDefault().Int64Value;
        long numElements = elementsPerScale * scale;
        if (numElements > int.MaxValue)
        {
            throw new KernelCompilationException(
                KernelDiagnostic.SharedMemoryLimitId,
                string.Format(
                    CultureInfo.InvariantCulture,
                    ErrorMessages.KernelDiagnosticSharedMemoryOverflow,
                    elementsPerScale,
                    scale,
                    int.MaxValue),
                global.Location);
        }

        long elementSize = global.AllocType.Size;
        long numBytes = numElements * elementSize;
        if (specification.MaxStaticSharedMemoryBytes is long maxBytes &&
            numBytes > maxBytes)
        {
            throw new KernelCompilationException(
                KernelDiagnostic.SharedMemoryLimitId,
                string.Format(
                    CultureInfo.InvariantCulture,
                    ErrorMessages.KernelDiagnosticSharedMemoryLimit,
                    elementsPerScale,
                    elementSize,
                    numBytes,
                    maxThreads,
                    specification.AcceleratorType,
                    maxBytes),
                global.Location);
        }

        AddSharedBytes(global, numBytes);
        return global.Rewrite(
            transform,
            new PrimitiveValueBox(BasicValueType.Int32, numElements));
    }

    /// <summary>
    /// Adds the bytes of a shared memory allocation to the total of the kernel and
    /// reports the total if it exceeds the static shared memory of the accelerator,
    /// whichever allocations it is made of: user allocations of a fixed size or per
    /// thread or warp, and the buffers that the lowering of collectives creates.
    /// </summary>
    /// <param name="global">The allocation.</param>
    /// <param name="numBytes">Its size in bytes.</param>
    private void AddSharedBytes(Global global, long numBytes)
    {
        if (global.AddressSpace != MemoryAddressSpace.Shared ||
            specification.MaxStaticSharedMemoryBytes is not long maxBytes)
        {
            return;
        }

        _sharedBytes += numBytes;
        if (_sharedBytes > maxBytes)
        {
            throw new KernelCompilationException(
                KernelDiagnostic.SharedMemoryLimitId,
                string.Format(
                    CultureInfo.InvariantCulture,
                    ErrorMessages.KernelDiagnosticSharedMemoryTotal,
                    _sharedBytes,
                    specification.MaxNumThreadsPerGroup,
                    specification.AcceleratorType,
                    maxBytes),
                global.Location);
        }
    }

    /// <summary>
    /// Specializes int to native pointer casts.
    /// </summary>
    private Value? Map(PureValueTransform transform, IntAsPointerCast value)
    {
        if (value.TargetType.Equals(_intPointerType))
            return value;

        // Convert from int -> native int type -> pointer
        var builder = transform.Builder;

        // int -> native int type
        var convertToNativeInt = builder.CreateConvert(
            value.Location,
            transform.Rewrite(value.Source),
            transform.Rewrite(_intPointerType));

        // native int type -> pointer
        var convert = builder.CreateIntAsPointerCast(
            value.Location,
            convertToNativeInt);

        return convert;
    }

    /// <summary>
    /// Specializes native pointer to int casts.
    /// </summary>
    private Value? Map(PureValueTransform transform, PointerAsIntCast value)
    {
        if (value.TargetType.Equals(_intPointerType))
            return value;

        // Convert from ptr -> native int type -> desired int type
        var builder = transform.Builder;

        // ptr -> native int type
        var convertToNativeType = builder.CreatePointerAsIntCast(
            value.Location,
            transform.Rewrite(value.Source),
            _intPointerType.BasicValueType);

        // native int type -> desired int type
        var convert = builder.CreateConvert(
            value.Location,
            convertToNativeType,
            transform.Rewrite(value.TargetType));

        return convert;
    }
}
