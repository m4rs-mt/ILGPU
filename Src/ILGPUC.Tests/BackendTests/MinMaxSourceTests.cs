// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MinMaxSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System;
using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Half kernel for <see cref="MinMaxSourceTests"/>. Declared outside the
/// <c>ILGPUC.Tests.Kernels</c> namespace so that <see cref="KernelRegistry"/> does
/// not add it to the shared backend corpus.
/// </summary>
static class HalfMinMaxKernels
{
    public static void HalfMinMaxKernel(
        Index1D index,
        ArrayView1D<Half, Stride1D.Dense> a,
        ArrayView1D<Half, Stride1D.Dense> b,
        ArrayView1D<Half, Stride1D.Dense> result)
    {
        result[index] = XMath.Max(a[index], b[index]) - XMath.Min(a[index], b[index]);
    }
}

/// <summary>
/// Checks that float min and max order -0 below +0 on the backends whose native
/// min and max functions do not.
/// </summary>
public sealed class MinMaxSourceTests
{
    /// <summary>
    /// Metal's min and max and OpenCL's fmin and fmax may return either zero
    /// if the operands compare equal, so the signed zeros are ordered around
    /// them. PTX min and max and LLVM's minnum and maxnum, to which CUDA and
    /// ROCm compile, order -0 below +0 themselves.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Metal, "FloatMinMaxKernel", true)]
    [InlineData(BackendType.OpenCL, "FloatMinMaxKernel", true)]
    [InlineData(BackendType.OpenCL, "DoubleMinMaxKernel", true)]
    [InlineData(BackendType.Cuda, "FloatMinMaxKernel", false)]
    [InlineData(BackendType.Cuda, "DoubleMinMaxKernel", false)]
    [InlineData(BackendType.ROCm, "FloatMinMaxKernel", false)]
    [InlineData(BackendType.ROCm, "DoubleMinMaxKernel", false)]
    // XMath.Max and XMath.Min of Half values compile to the float minimum and
    // maximum of the widened operands, which get the tie case where float does
    [InlineData(BackendType.Metal, "HalfMinMaxKernel", true)]
    [InlineData(BackendType.OpenCL, "HalfMinMaxKernel", true)]
    [InlineData(BackendType.Cuda, "HalfMinMaxKernel", false)]
    [InlineData(BackendType.ROCm, "HalfMinMaxKernel", false)]
    public void SignedZeros_AreOrderedWhereNeeded(
        BackendType backend,
        string kernelName,
        bool ordered)
    {
        var kernel = (typeof(FloatArithmeticKernels).GetMethod(kernelName) ??
            typeof(HalfMinMaxKernels).GetMethod(kernelName))!;
        using var helper = new CompilationHelper(backend);
        var source = helper.GenerateBackendCode(kernel, backend).SourceCode;

        if (backend == BackendType.Metal)
        {
            // Metal calls the helper functions of its prelude, which hold the
            // tie case: one call for max and one for min
            Assert.Equal(
                2,
                source.Split(" ? (metal::signbit(x) ? ", StringSplitOptions.None)
                    .Length - 1);
            Assert.Equal(
                ordered ? 2 : 0,
                Regex.Count(source, @"\bilgpu_m(?:in|ax)_nan\((?!T x)"));
            return;
        }

        // One tie case for max and one for min: equal operands, of which the
        // sign of the first selects an operand (all widened to float for Half)
        const string Operand = @"(\(float\))?tmp_\d+";
        var tie = new Regex(
            $@"(?<a>{Operand}) == (?<b>{Operand}) \? " +
            @"\(signbit\(\k<a>\) \? (\k<a>|\k<b>) : (\k<a>|\k<b>)\)");
        Assert.Equal(ordered ? 2 : 0, tie.Matches(source).Count);
    }

    /// <summary>
    /// The native warp reductions and scans of Metal and OpenCL may return
    /// either zero for the minimum or maximum of zeros of opposite signs, so
    /// the sign of a zero result is ordered by a second warp maximum of the sign
    /// masks of the lanes that hold a -0 (minimum) or +0 (maximum), and the
    /// result is not lowered to shuffles, which read undefined values from
    /// inactive lanes. CUDA and ROCm lower the collective to shuffles of the
    /// binary minimum or maximum instead.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Metal, "WarpAllReduceMaxFloatKernel", "simd_max", 2)]
    [InlineData(BackendType.Metal, "WarpAllReduceMinFloatKernel", "simd_min", 1)]
    [InlineData(
        BackendType.OpenCL, "WarpAllReduceMaxFloatKernel",
        "sub_group_reduce_max", 2)]
    [InlineData(
        BackendType.OpenCL, "WarpAllReduceMinFloatKernel",
        "sub_group_reduce_min", 1)]
    [InlineData(
        BackendType.OpenCL, "WarpAllReduceMaxDoubleKernel",
        "sub_group_reduce_max", 2)]
    [InlineData(
        BackendType.OpenCL, "WarpInclusiveScanMaxFloatKernel",
        "sub_group_scan_inclusive_max", 2)]
    public void WarpCollectives_OrderSignedZeros(
        BackendType backend,
        string kernelName,
        string intrinsic,
        int expectedCalls)
    {
        var kernel = typeof(WarpReduceKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(backend);
        var source = helper.GenerateBackendCode(kernel, backend).SourceCode;

        // The native collective of the value, and the maximum collective of
        // the sign masks, which is the one of the value for a maximum
        Assert.Equal(expectedCalls, Count(source, intrinsic + "("));
        Assert.Equal(1, Count(source, "0x80000000u : 0u"));
        Assert.Contains("signbit(", source);
        Assert.Contains(expectedCalls == 2 ? " & ~(" : " | (", source);
    }

    /// <summary>
    /// Exclusive scans of float minimums are not native on OpenCL: they are
    /// lowered to shuffles, whose minimum orders the signed zeros itself.
    /// </summary>
    [Fact]
    public void WarpExclusiveScan_LoweredMinimumOrdersSignedZeros()
    {
        var kernel = typeof(WarpReduceKernels).GetMethod(
            "WarpExclusiveScanMinFloatKernel")!;
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var source = helper.GenerateBackendCode(
            kernel,
            BackendType.OpenCL).SourceCode;
        Assert.Equal(0, Count(source, "sub_group_scan_exclusive_min("));
        Assert.Contains("signbit(", source);
    }

    /// <summary>
    /// The exclusive scan of Half minimums is not native on OpenCL either: it is
    /// lowered to shuffles of the lanes below, whose minimum picks the operand
    /// with the sign bit when both are equal, so that -0 is below +0, and the
    /// identity of the scan is applied to the first lane.
    /// </summary>
    [Fact]
    public void WarpExclusiveScanOfHalf_LoweredMinimumOrdersSignedZeros()
    {
        var kernel = typeof(WarpReduceKernels).GetMethod(
            "WarpExclusiveScanMinHalfKernel")!;
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var source = helper.GenerateBackendCode(
            kernel,
            BackendType.OpenCL).SourceCode;

        Assert.Equal(0, Count(source, "sub_group_scan_exclusive_min("));
        Assert.Equal(0, Count(source, "sub_group_scan_inclusive_min("));
        Assert.Contains("shuffle_up(", source);

        // Every step combines the lane with the one below by a minimum that
        // returns the first operand if it has the sign bit: x == y ? (signbit(x) ?
        // x : y) : fmin(x, y), on the values widened to float
        var minimum = new Regex(
            @"\(float\)(\w+) == \(float\)(\w+) \? " +
            @"\(signbit\(\(float\)\1\) \? \(float\)\1 : \(float\)\2\) : " +
            @"fmin\(\(float\)\1, \(float\)\2\)");
        Assert.True(
            minimum.Matches(source).Count >= 3,
            "The lowered scan does not order the signed zeros: " + source);

        // The identity +infinity of the scan is the value of the first lane
        Assert.Contains("(ushort)0x7C00", source);
    }

    /// <summary>
    /// Half collectives are ordered like float ones, with 16-bit sign masks: the
    /// masks of the lanes are reduced or scanned as 32-bit unsigned values, and
    /// the sign of the zero is read from the value widened to float.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Metal, "WarpAllReduceMaxHalfKernel", "simd_max", 2)]
    [InlineData(BackendType.Metal, "WarpAllReduceMinHalfKernel", "simd_min", 1)]
    [InlineData(
        BackendType.OpenCL, "WarpAllReduceMaxHalfKernel",
        "sub_group_reduce_max", 2)]
    [InlineData(
        BackendType.OpenCL, "WarpInclusiveScanMaxHalfKernel",
        "sub_group_scan_inclusive_max", 2)]
    public void WarpCollectivesOfHalf_OrderSignedZeros(
        BackendType backend,
        string kernelName,
        string intrinsic,
        int expectedCalls)
    {
        var kernel = typeof(WarpReduceKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(backend);
        var source = helper.GenerateBackendCode(kernel, backend).SourceCode;

        Assert.Equal(expectedCalls, Count(source, intrinsic + "("));
        Assert.Equal(1, Count(source, "0x8000u : 0u"));
        Assert.Contains("signbit((float)", source);
        Assert.Contains(expectedCalls == 2 ? " & ~(" : " | (", source);
    }

    /// <summary>
    /// Integer collectives are not affected, and the backends that order signed
    /// zeros themselves use no masks.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Metal, "WarpAllReduceMaxMethodGroupKernel")]
    [InlineData(BackendType.OpenCL, "WarpAllReduceMaxMethodGroupKernel")]
    [InlineData(BackendType.Cuda, "WarpAllReduceMaxFloatKernel")]
    [InlineData(BackendType.ROCm, "WarpAllReduceMaxFloatKernel")]
    [InlineData(BackendType.CPU, "WarpAllReduceMaxFloatKernel")]
    public void WarpCollectives_LeaveOthersAlone(
        BackendType backend,
        string kernelName)
    {
        var kernel = typeof(WarpReduceKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(backend);
        var source = helper.GenerateBackendCode(kernel, backend).SourceCode;

        Assert.DoesNotContain("0x80000000u : 0u", source);
    }

    private static int Count(string source, string text) =>
        source.Split(text, StringSplitOptions.None).Length - 1;
}
