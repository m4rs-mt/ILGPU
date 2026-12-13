// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpReduceFullWarpSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;
using Regex = System.Text.RegularExpressions.Regex;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that a warp reduction lowered to shuffles branches on the number of
/// running lanes: a full warp reduces with the shuffles of every lane (a butterfly
/// for an all-reduce), and only a warp with fewer running lanes guards its shuffles.
/// </summary>
public sealed class WarpReduceFullWarpSourceTests(ITestOutputHelper output)
{
    /// <summary>
    /// Reductions that no target here supports natively for every type.
    /// </summary>
    private static class FullWarpKernels
    {
        public static void WarpAllReduceAddLong(
            Index1D index, ArrayView1D<long, Stride1D.Dense> data) =>
            data[index] = Warp.AllReduce(data[index], (a, b) => a + b);

        public static void WarpReduceAddLong(
            Index1D index, ArrayView1D<long, Stride1D.Dense> data) =>
            data[index] = Warp.Reduce(data[index], (a, b) => a + b);

        public static void WarpAllReduceMulInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.AllReduce(data[index], (a, b) => a * b);

        public static void GroupAllReduceAddLong(
            Index1D index, ArrayView1D<long, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(data[index], 0L, (a, b) => a + b);

        public static void WarpReduceMulLong(
            Index1D index, ArrayView1D<long, Stride1D.Dense> data) =>
            data[index] = Warp.Reduce(data[index], (a, b) => a * b);

        public static void GroupAllReduceMulLong(
            Index1D index, ArrayView1D<long, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(data[index], 1L, (a, b) => a * b);

        public static void WarpBarrierPopCountShort(
            Index1D index, ArrayView1D<short, Stride1D.Dense> data) =>
            data[index] = (short)Warp.BarrierPopCount(data[index] < 100);
    }

    /// <summary>
    /// The shuffle functions of a target that read lane i ^ k and lane i + k.
    /// </summary>
    private static (string Xor, string Down) GetShuffles(BackendType backend) =>
        backend switch
        {
            BackendType.Cuda => ("__shfl_xor_sync(", "__shfl_down_sync("),
            BackendType.ROCm => ("__shfl_xor(", "__shfl_down("),
            BackendType.OpenCL => ("_shuffle_xor(", "_shuffle_down("),
            BackendType.Metal => ("simd_shuffle_xor(", "simd_shuffle_down("),
            _ => throw new ArgumentOutOfRangeException(nameof(backend)),
        };

    /// <summary>
    /// The kernels that each target lowers to shuffles (32-bit additions are
    /// native on Metal and OpenCL, products on Metal, 64-bit additions on OpenCL;
    /// ROCm and CUDA can reduce some integers natively, but neither multiplies
    /// natively, and CUDA does not add 64-bit integers natively).
    /// </summary>
    public static TheoryData<BackendType, string> Cases
    {
        get
        {
            var data = new TheoryData<BackendType, string>();
            data.Add(BackendType.Cuda, nameof(FullWarpKernels.WarpAllReduceAddLong));
            data.Add(BackendType.Cuda, nameof(FullWarpKernels.WarpReduceAddLong));
            data.Add(BackendType.Cuda, nameof(FullWarpKernels.WarpAllReduceMulInt));
            data.Add(BackendType.Cuda, nameof(FullWarpKernels.GroupAllReduceAddLong));
            data.Add(BackendType.ROCm, nameof(FullWarpKernels.WarpAllReduceMulInt));
            data.Add(BackendType.ROCm, nameof(FullWarpKernels.WarpReduceMulLong));
            data.Add(BackendType.ROCm, nameof(FullWarpKernels.GroupAllReduceMulLong));
            data.Add(BackendType.OpenCL, nameof(FullWarpKernels.WarpAllReduceMulInt));
            data.Add(BackendType.Metal, nameof(FullWarpKernels.WarpAllReduceAddLong));
            data.Add(BackendType.Metal, nameof(FullWarpKernels.WarpReduceAddLong));
            data.Add(BackendType.Metal, nameof(FullWarpKernels.GroupAllReduceAddLong));
            return data;
        }
    }

    private static MethodInfo GetKernel(string kernel) =>
        typeof(FullWarpKernels).GetMethod(
            kernel,
            BindingFlags.Public | BindingFlags.Static)!;

    private static int Count(string source, string marker) =>
        Regex.Matches(source, Regex.Escape(marker)).Count;

    /// <summary>
    /// The warp size of a target: the sub-groups of the Intel OpenCL target that
    /// the tests use have 16 lanes, the warps of the other targets 32.
    /// </summary>
    private static int GetWarpSize(BackendType backend) =>
        backend == BackendType.OpenCL ? 16 : 32;

    /// <summary>
    /// The source branches on a comparison of the number of running lanes with the
    /// warp size: the all-reduce of a full warp is a butterfly of log2(warp size)
    /// shuffles, the reduction of a full warp as many shuffles down, and the
    /// reduction of the running lanes as many shuffles down in either case.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void LoweredReduction_HasFullWarpPath(BackendType backend, string kernel)
    {
        using var helper = new CompilationHelper(backend);
        var source = AssertionRecorder.Run(
            () => helper.GenerateBackendCode(GetKernel(kernel), backend)).SourceCode;
        var (xor, down) = GetShuffles(backend);
        int warpSize = GetWarpSize(backend);
        string isFullWarp = $"== {warpSize})";
        foreach (var line in source.Split('\n').Where(line =>
            line.Contains(xor) || line.Contains(down) || line.Contains(isFullWarp)))
        {
            output.WriteLine(line.TrimEnd());
        }

        // A group all-reduce reduces twice: in every warp and over the warps
        int reductions = kernel.StartsWith("Group", StringComparison.Ordinal) ? 2 : 1;
        bool allReduce = kernel.Contains("AllReduce", StringComparison.Ordinal);
        int steps = int.Log2(warpSize);
        Assert.Contains(isFullWarp, source, StringComparison.Ordinal);
        Assert.Equal(allReduce ? steps * reductions : 0, Count(source, xor));
        Assert.Equal(
            (allReduce ? steps : 2 * steps) * reductions,
            Count(source, down));
    }

    /// <summary>
    /// Metal counts the running lanes of a lowered reduction with the population
    /// count of a ballot instead of a sum.
    /// </summary>
    [Theory]
    [InlineData(nameof(FullWarpKernels.WarpAllReduceAddLong))]
    [InlineData(nameof(FullWarpKernels.WarpReduceAddLong))]
    public void Metal_CountsRunningLanesWithBallot(string kernel)
    {
        using var helper = new CompilationHelper(BackendType.Metal);
        var source = AssertionRecorder.Run(
            () => helper.GenerateBackendCode(GetKernel(kernel), BackendType.Metal))
            .SourceCode;
        foreach (var line in source.Split('\n').Where(line =>
            line.Contains("simd_ballot(") || line.Contains("simd_sum(")))
        {
            output.WriteLine(line.TrimEnd());
        }

        Assert.Equal(1, Count(source, "simd_ballot("));
        Assert.Equal(0, Count(source, "simd_sum("));
    }

    /// <summary>
    /// Metal sums the lanes of a warp predicate barrier of another predicate than
    /// a constant true: the Metal compiler gets a ballot of a compare of a signed
    /// 16-bit value with a constant wrong.
    /// </summary>
    [Fact]
    public void Metal_SumsPopCountOfPredicate()
    {
        using var helper = new CompilationHelper(BackendType.Metal);
        var source = AssertionRecorder.Run(
            () => helper.GenerateBackendCode(
                GetKernel(nameof(FullWarpKernels.WarpBarrierPopCountShort)),
                BackendType.Metal))
            .SourceCode;

        Assert.Equal(1, Count(source, "(int)simd_sum(("));
        Assert.Equal(0, Count(source, "simd_ballot("));
    }

    /// <summary>
    /// The native compiler of the target accepts the source with both paths.
    /// </summary>
    private async Task LoweredReduction_CompilesNatively(
        BackendType backend,
        string kernel)
    {
        bool available = await Availability.IsCompilerAvailableAsync(backend);
        Skip.IfNot(available, $"Native compiler for {backend} is not available");

        using var helper = new CompilationHelper(backend);
        var result = await AssertionRecorder.RunAsync(
            () => helper.CompileToNativeAsync(GetKernel(kernel), backend));
        Assert.NotNull(result);
        Assert.True(result!.Success, $"Native compilation failed: {result.StdErr}");
    }

    [SkippableTheory]
    [MemberData(nameof(CasesOf), BackendType.Cuda)]
    [Trait("Backend", "Cuda")]
    public Task Cuda_LoweredReduction_CompilesNatively(
        BackendType backend,
        string kernel) =>
        LoweredReduction_CompilesNatively(backend, kernel);

    [SkippableTheory]
    [MemberData(nameof(CasesOf), BackendType.ROCm)]
    [Trait("Backend", "ROCm")]
    public Task ROCm_LoweredReduction_CompilesNatively(
        BackendType backend,
        string kernel) =>
        LoweredReduction_CompilesNatively(backend, kernel);

    [SkippableTheory]
    [MemberData(nameof(CasesOf), BackendType.OpenCL)]
    [Trait("Backend", "OpenCL")]
    public Task OpenCL_LoweredReduction_CompilesNatively(
        BackendType backend,
        string kernel) =>
        LoweredReduction_CompilesNatively(backend, kernel);

    [SkippableTheory]
    [MemberData(nameof(CasesOf), BackendType.Metal)]
    [Trait("Backend", "Metal")]
    public Task Metal_LoweredReduction_CompilesNatively(
        BackendType backend,
        string kernel) =>
        LoweredReduction_CompilesNatively(backend, kernel);

    public static IEnumerable<object?[]> CasesOf(BackendType backend) =>
        BackendRows.Select(Cases, backend);
}
