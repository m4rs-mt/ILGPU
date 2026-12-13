// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: PredicateBarrierSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Backends.Cuda;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System;
using System.Text.RegularExpressions;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks the code that <c>Group</c> and <c>Warp</c> <c>BarrierPopCount</c>,
/// <c>BarrierAnd</c> and <c>BarrierOr</c> generate on every backend: each form
/// synchronizes and orders memory in the scope of its group or warp before it
/// combines the predicate, also when its result is unused.
/// </summary>
public sealed class PredicateBarrierSourceTests
{
    private const string GroupPopCount =
        nameof(PredicateBarrierKernels.GroupBarrierPopCountKernel);
    private const string GroupAnd = nameof(PredicateBarrierKernels.GroupBarrierAndKernel);
    private const string GroupOr = nameof(PredicateBarrierKernels.GroupBarrierOrKernel);
    private const string WarpPopCount =
        nameof(PredicateBarrierKernels.WarpBarrierPopCountKernel);
    private const string WarpAnd = nameof(PredicateBarrierKernels.WarpBarrierAndKernel);
    private const string WarpOr = nameof(PredicateBarrierKernels.WarpBarrierOrKernel);
    private const string GroupOrUnused =
        nameof(PredicateBarrierKernels.GroupBarrierOrUnusedKernel);
    private const string WarpPopCountUnused =
        nameof(PredicateBarrierKernels.WarpBarrierPopCountUnusedKernel);

    private const string CudaWarpMask = "ilgpu_warp_mask(), ";
    private const string ROCmWarpBarrier =
        "__builtin_amdgcn_fence(__ATOMIC_RELEASE, \"wavefront\"), " +
        "__builtin_amdgcn_wave_barrier(), " +
        "__builtin_amdgcn_fence(__ATOMIC_ACQUIRE, \"wavefront\"), ";
    private const string CLGroupBarrier =
        "barrier(CLK_LOCAL_MEM_FENCE | CLK_GLOBAL_MEM_FENCE), ";
    private const string CLWarpBarrier =
        "sub_group_barrier(CLK_LOCAL_MEM_FENCE | CLK_GLOBAL_MEM_FENCE), ";
    private const string MetalWarpBarrier =
        "simdgroup_barrier(mem_flags::mem_device | mem_flags::mem_threadgroup), ";
    private const string MetalGroupBarrier =
        "threadgroup_barrier(mem_flags::mem_threadgroup);";

    /// <summary>
    /// Every native form synchronizes its group or warp before it combines the
    /// predicate. The CUDA and ROCm warp votes and the ROCm group votes order no
    /// memory themselves, so the warp or group barrier comes first. The OpenCL
    /// group votes are native work-group functions in explicitly grouped kernels
    /// only (see <see cref="OpenCLWorkGroupCollectiveSourceTests"/>).
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda, GroupPopCount, "= __syncthreads_count(")]
    [InlineData(BackendType.Cuda, GroupAnd, "= (__syncthreads_and(")]
    [InlineData(BackendType.Cuda, GroupOr, "= (__syncthreads_or(")]
    [InlineData(
        BackendType.Cuda,
        WarpPopCount,
        "= (__syncwarp(), __popc(__ballot_sync(" + CudaWarpMask)]
    [InlineData(
        BackendType.Cuda,
        WarpAnd,
        "= (__syncwarp(), (__all_sync(" + CudaWarpMask)]
    [InlineData(
        BackendType.Cuda,
        WarpOr,
        "= (__syncwarp(), (__any_sync(" + CudaWarpMask)]
    [InlineData(
        BackendType.ROCm,
        GroupPopCount,
        "= (__syncthreads(), __syncthreads_count(")]
    [InlineData(BackendType.ROCm, GroupAnd, "= (__syncthreads(), (__syncthreads_and(")]
    [InlineData(BackendType.ROCm, GroupOr, "= (__syncthreads(), (__syncthreads_or(")]
    [InlineData(
        BackendType.ROCm,
        WarpPopCount,
        "= (" + ROCmWarpBarrier + "(int)__popcll(__ballot(")]
    [InlineData(BackendType.ROCm, WarpAnd, "= (" + ROCmWarpBarrier + "(__all(")]
    [InlineData(BackendType.ROCm, WarpOr, "= (" + ROCmWarpBarrier + "(__any(")]
    [InlineData(
        BackendType.OpenCL,
        WarpPopCount,
        "= (" + CLWarpBarrier + "ILGPU_SUB_GROUP_POPCOUNT(")]
    [InlineData(BackendType.OpenCL, WarpAnd, "= (" + CLWarpBarrier + "(sub_group_all(")]
    [InlineData(BackendType.OpenCL, WarpOr, "= (" + CLWarpBarrier + "(sub_group_any(")]
    [InlineData(
        BackendType.Metal,
        WarpPopCount,
        "= (" + MetalWarpBarrier + "(int)simd_sum((")]
    [InlineData(BackendType.Metal, WarpAnd, "= (" + MetalWarpBarrier + "simd_min((")]
    [InlineData(BackendType.Metal, WarpOr, "= (" + MetalWarpBarrier + "simd_max((")]
    public void PredicateBarrier_EmitsNativeForm(
        BackendType backend,
        string kernelName,
        string expected)
    {
        var source = GenerateSource(backend, kernelName);
        Assert.Contains(expected, source, StringComparison.Ordinal);
        AssertNoSelfAssignment(source);
    }

    /// <summary>
    /// After <c>__syncwarp()</c> every lane of the warp that has not exited executes
    /// the CUDA warp vote, so the vote names the lanes of the warp that exist in the
    /// block (<c>ilgpu_warp_mask()</c>), not only the lanes that
    /// <c>__activemask()</c> reports as converged.
    /// </summary>
    [Theory]
    [InlineData(WarpPopCount)]
    [InlineData(WarpAnd)]
    [InlineData(WarpOr)]
    [InlineData(WarpPopCountUnused)]
    public void WarpPredicateBarrier_Cuda_VotesOverTheFullWarp(string kernelName)
    {
        var source = GenerateSource(BackendType.Cuda, kernelName);
        Assert.Matches(@"_sync\(ilgpu_warp_mask\(\), ", source);
        Assert.DoesNotContain("__activemask()", source, StringComparison.Ordinal);
    }

    /// <summary>
    /// The warp votes that the compiler creates while lowering other operations
    /// also run in partial warps and over the lanes that execute the lowered
    /// operation, so CUDA names the lanes of <c>__activemask()</c> and puts no warp
    /// barrier in front of them, unlike the <c>Warp</c> predicate barriers.
    /// </summary>
    [Theory]
    [InlineData(nameof(PredicateBarrierPredicateKind.PopCount), "__popc(__ballot_sync(")]
    [InlineData(nameof(PredicateBarrierPredicateKind.And), "(__all_sync(")]
    [InlineData(nameof(PredicateBarrierPredicateKind.Or), "(__any_sync(")]
    public void CompilerWarpVote_Cuda_VotesOverTheActiveLanes(
        string predicateKind,
        string vote)
    {
        var kind = Enum.Parse<PredicateBarrierPredicateKind>(predicateKind);
        var emitter = new CudaIntrinsicEmitter();

        var compilerVote = emitter.EmitWarpVote("p", kind);
        Assert.StartsWith(
            vote + "__activemask(), p)",
            compilerVote,
            StringComparison.Ordinal);
        Assert.DoesNotContain("__syncwarp()", compilerVote, StringComparison.Ordinal);

        var userBarrier = emitter.EmitPredicateBarrier(
            "p",
            PredicateBarrierKind.WarpLevel,
            kind);
        Assert.StartsWith(
            "(__syncwarp(), " + vote + CudaWarpMask + "p)",
            userBarrier,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Metal has no threadgroup vote, so group predicate barriers are lowered to
    /// SIMD-group reductions, and group barriers separate the per-warp reduction
    /// and the per-group reduction and follow the publishing of its result. Metal
    /// launches have exact group sizes, so no barrier follows an init of the
    /// per-warp slots, and the next execution of the same call site stores to the
    /// slots only after barriers that follow every load of them.
    /// </summary>
    [Theory]
    [InlineData(GroupPopCount, "simd_sum(")]
    [InlineData(GroupAnd, "simd_min(")]
    [InlineData(GroupOr, "simd_max(")]
    public void GroupPredicateBarrier_Metal_IsLoweredToSimdReductions(
        string kernelName,
        string reduction)
    {
        var source = GenerateSource(BackendType.Metal, kernelName);
        Assert.Equal(2, Count(source, MetalGroupBarrier));
        Assert.Equal(2, Count(source, reduction));
        AssertNoSelfAssignment(source);
    }

    /// <summary>
    /// The CPU combines the predicate over the active lanes of its vectorized warp.
    /// </summary>
    [Theory]
    [InlineData(GroupPopCount, "CPUVectorIntrinsics.BarrierPopCount(")]
    [InlineData(GroupAnd, "CPUVectorIntrinsics.BarrierAnd(")]
    [InlineData(GroupOr, "CPUVectorIntrinsics.BarrierOr(")]
    [InlineData(WarpPopCount, "CPUVectorIntrinsics.BarrierPopCount(")]
    [InlineData(WarpAnd, "CPUVectorIntrinsics.BarrierAnd(")]
    [InlineData(WarpOr, "CPUVectorIntrinsics.BarrierOr(")]
    public void PredicateBarrier_CPU_UsesVectorIntrinsics(
        string kernelName,
        string combine)
    {
        // Release mode: the Debug-mode bounds checks of the CPU backend assign
        // their message variable to itself.
        var source = GenerateSource(
            BackendType.CPU,
            kernelName,
            CompilationMode.Release);
        Assert.Contains(combine, source, StringComparison.Ordinal);
        AssertNoSelfAssignment(source);
    }

    /// <summary>
    /// A predicate barrier whose result is unused still synchronizes.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda, GroupOrUnused, "(__syncthreads_or(")]
    [InlineData(
        BackendType.Cuda,
        WarpPopCountUnused,
        "(__syncwarp(), __popc(__ballot_sync(" + CudaWarpMask)]
    [InlineData(BackendType.ROCm, GroupOrUnused, "(__syncthreads(), (__syncthreads_or(")]
    [InlineData(BackendType.ROCm, WarpPopCountUnused, "(" + ROCmWarpBarrier)]
    [InlineData(BackendType.OpenCL, WarpPopCountUnused, "(" + CLWarpBarrier)]
    [InlineData(BackendType.Metal, GroupOrUnused, MetalGroupBarrier)]
    [InlineData(BackendType.Metal, WarpPopCountUnused, "(" + MetalWarpBarrier)]
    public void UnusedPredicateBarrier_StillSynchronizes(
        BackendType backend,
        string kernelName,
        string expected)
    {
        var source = GenerateSource(backend, kernelName);
        Assert.Contains(expected, source, StringComparison.Ordinal);
    }

    /// <summary>
    /// The kernels of this class are implicitly grouped, whose work-items beyond
    /// the extent return before the body, so the OpenCL group votes, which every
    /// work-item of the work-group must reach, are lowered to sub-group
    /// reductions and group barriers instead of the work-group functions.
    /// </summary>
    [Theory]
    [InlineData(GroupPopCount)]
    [InlineData(GroupAnd)]
    [InlineData(GroupOr)]
    [InlineData(GroupOrUnused)]
    public void GroupPredicateBarrier_OpenCL_IsLoweredInImplicitlyGroupedKernels(
        string kernelName)
    {
        var source = GenerateSource(BackendType.OpenCL, kernelName);
        Assert.DoesNotContain("work_group_", source, StringComparison.Ordinal);
        Assert.Contains(CLGroupBarrier[..^2], source, StringComparison.Ordinal);
        AssertNoSelfAssignment(source);
    }

    /// <summary>
    /// A Metal group predicate barrier whose result is unused needs only the
    /// barrier, not the reduction.
    /// </summary>
    [Fact]
    public void UnusedGroupPredicateBarrier_Metal_EmitsOnlyTheBarrier()
    {
        var source = GenerateSource(BackendType.Metal, GroupOrUnused);
        Assert.Contains(MetalGroupBarrier, source, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"simd_(sum|min|max)\(", source);
    }

    /// <summary>
    /// Generates the backend source code of the given predicate barrier kernel.
    /// </summary>
    private static string GenerateSource(
        BackendType backend,
        string kernelName,
        CompilationMode mode = CompilationMode.Debug)
    {
        var kernel = typeof(PredicateBarrierKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(backend);
        var source = AssertionRecorder.Run(() => helper.GenerateBackendCode(
            kernel,
            backend,
            new CompilationProperties().WithMode(mode))).SourceCode;
        Assert.False(string.IsNullOrWhiteSpace(source));
        return source;
    }

    /// <summary>
    /// Asserts that no statement assigns a variable to itself.
    /// </summary>
    private static void AssertNoSelfAssignment(string source) =>
        Assert.DoesNotMatch(@"(?m)^\s*([A-Za-z_][\w.]*) = \1;\s*$", source);

    /// <summary>
    /// Returns the number of occurrences of <paramref name="value"/>.
    /// </summary>
    private static int Count(string source, string value) =>
        Regex.Matches(source, Regex.Escape(value)).Count;
}
