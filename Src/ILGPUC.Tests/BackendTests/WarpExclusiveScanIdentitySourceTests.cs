// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpExclusiveScanIdentitySourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that Metal and OpenCL scan warps exclusively with their native functions
/// only if the identity of the scan is the value that the native function gives the
/// first lane, and with shuffles otherwise, so that the first lane receives the
/// identity.
/// </summary>
public sealed class WarpExclusiveScanIdentitySourceTests
{
    /// <summary>
    /// Exclusive warp scans with the identities that select a form.
    /// </summary>
    private static class IdentityKernels
    {
        public static void AddZeroInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(data[index], 0, (a, b) => a + b);

        public static void AddFiveInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(data[index], 5, (a, b) => a + b);

        public static void AddNegativeZeroHalf(
            Index1D index, ArrayView1D<Half, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(
                data[index],
                (Half)(-0.0f),
                (a, b) => a + b);

        public static void AddPositiveZeroFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(data[index], 0.0f, (a, b) => a + b);

        public static void AddNegativeZeroFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(data[index], -0.0f, (a, b) => a + b);

        public static void MulOneInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(data[index], 1, (a, b) => a * b);

        public static void MulFiveInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(data[index], 5, (a, b) => a * b);

        public static void MulOneFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(data[index], 1.0f, (a, b) => a * b);

        public static void MinMaxValueInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(
                data[index],
                int.MaxValue,
                (a, b) => Math.Min(a, b));

        public static void MinFiveInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(data[index], 5, (a, b) => Math.Min(a, b));

        public static void MaxZeroUInt(
            Index1D index, ArrayView1D<uint, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(data[index], 0u, (a, b) => Math.Max(a, b));

        public static void MaxMinValueInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(
                data[index],
                int.MinValue,
                (a, b) => Math.Max(a, b));

        public static void MaxZeroInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(data[index], 0, (a, b) => Math.Max(a, b));

        public static void MaxMinValueLong(
            Index1D index, ArrayView1D<long, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(
                data[index],
                long.MinValue,
                (a, b) => Math.Max(a, b));

        public static void MaxMinValueShort(
            Index1D index, ArrayView1D<short, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(data[index], short.MinValue, XMath.Max);

        public static void MaxNegativeInfinityFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(
                data[index],
                float.NegativeInfinity,
                (a, b) => Math.Max(a, b));

        public static void AddRuntimeIdentityInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(data[index], data[0], (a, b) => a + b);
    }

    private const string MetalExclusive = "simd_prefix_exclusive_";
    private const string MetalShuffleUp = "simd_shuffle_up(";
    private const string OpenCLExclusive = "sub_group_scan_exclusive_";
    private const string OpenCLShuffleUp = "shuffle_up(";

    /// <summary>
    /// Metal keeps the native exclusive scan for 0 in an integer addition, -0.0 in
    /// a float addition and 1 in a multiplication.
    /// </summary>
    [Theory]
    [InlineData(nameof(IdentityKernels.AddZeroInt), "simd_prefix_exclusive_sum(")]
    [InlineData(
        nameof(IdentityKernels.AddNegativeZeroHalf),
        "simd_prefix_exclusive_sum(")]
    [InlineData(
        nameof(IdentityKernels.AddNegativeZeroFloat),
        "simd_prefix_exclusive_sum(")]
    [InlineData(nameof(IdentityKernels.MulOneInt), "simd_prefix_exclusive_product(")]
    [InlineData(
        nameof(IdentityKernels.MulOneFloat),
        "simd_prefix_exclusive_product(")]
    public void Metal_NativeIdentity_KeepsNativeScan(string kernel, string call)
    {
        var source = GenerateSource(BackendType.Metal, kernel);
        Assert.Contains(call, source);
        Assert.DoesNotContain(MetalShuffleUp, source);
    }

    /// <summary>
    /// Metal scans with shuffles for any other identity, including +0.0 in a float
    /// addition (the native scan gives the first lane -0.0) and an identity that is
    /// not a constant.
    /// </summary>
    [Theory]
    [InlineData(nameof(IdentityKernels.AddFiveInt))]
    [InlineData(nameof(IdentityKernels.AddPositiveZeroFloat))]
    [InlineData(nameof(IdentityKernels.MulFiveInt))]
    [InlineData(nameof(IdentityKernels.AddRuntimeIdentityInt))]
    public void Metal_OtherIdentity_ScansWithShuffles(string kernel)
    {
        var source = GenerateSource(BackendType.Metal, kernel);
        Assert.DoesNotContain(MetalExclusive, source);
        Assert.Contains(MetalShuffleUp, source);
    }

    /// <summary>
    /// OpenCL keeps the native exclusive scan for 0 in an addition (+0.0 for
    /// floats), the largest value in an integer minimum and the smallest value in
    /// an integer maximum.
    /// </summary>
    [Theory]
    [InlineData(nameof(IdentityKernels.AddZeroInt), "sub_group_scan_exclusive_add(")]
    [InlineData(
        nameof(IdentityKernels.AddPositiveZeroFloat),
        "sub_group_scan_exclusive_add(")]
    [InlineData(
        nameof(IdentityKernels.MinMaxValueInt),
        "sub_group_scan_exclusive_min(")]
    [InlineData(
        nameof(IdentityKernels.MaxZeroUInt),
        "sub_group_scan_exclusive_max((uint)(")]
    [InlineData(
        nameof(IdentityKernels.MaxMinValueInt),
        "sub_group_scan_exclusive_max(")]
    [InlineData(
        nameof(IdentityKernels.MaxMinValueLong),
        "sub_group_scan_exclusive_max(")]
    public void OpenCL_NativeIdentity_KeepsNativeScan(string kernel, string call)
    {
        var source = GenerateSource(BackendType.OpenCL, kernel);
        Assert.Contains(call, source);
        Assert.DoesNotContain(OpenCLShuffleUp, source);
    }

    /// <summary>
    /// OpenCL scans with shuffles for any other identity, including -0.0 in a
    /// float addition, 0 in a signed maximum, the identities of 16-bit minimums
    /// and maximums (the native functions take 32-bit operands) and every float
    /// minimum or maximum, whose native first-lane value is unverified.
    /// </summary>
    [Theory]
    [InlineData(nameof(IdentityKernels.AddFiveInt))]
    [InlineData(nameof(IdentityKernels.AddNegativeZeroFloat))]
    [InlineData(nameof(IdentityKernels.MinFiveInt))]
    [InlineData(nameof(IdentityKernels.MaxZeroInt))]
    [InlineData(nameof(IdentityKernels.MaxMinValueShort))]
    [InlineData(nameof(IdentityKernels.MaxNegativeInfinityFloat))]
    [InlineData(nameof(IdentityKernels.AddRuntimeIdentityInt))]
    public void OpenCL_OtherIdentity_ScansWithShuffles(string kernel)
    {
        var source = GenerateSource(BackendType.OpenCL, kernel);
        Assert.DoesNotContain(OpenCLExclusive, source);
        Assert.Contains(OpenCLShuffleUp, source);
    }

    /// <summary>
    /// The CPU passes every identity to its exclusive scan helper.
    /// </summary>
    [Theory]
    [InlineData(nameof(IdentityKernels.AddFiveInt), "WarpScanExclusiveAdd<int>(")]
    [InlineData(nameof(IdentityKernels.MulFiveInt), "WarpScanExclusiveMul<int>(")]
    [InlineData(nameof(IdentityKernels.MinFiveInt), "WarpScanExclusiveMin<int>(")]
    public void Cpu_AnyIdentity_KeepsNativeScan(string kernel, string call)
    {
        var source = GenerateSource(BackendType.CPU, kernel);
        Assert.Contains(call, source);
        Assert.Contains(", unchecked((int)(", source);
    }

    /// <summary>
    /// Every form compiles with the native compiler of its backend.
    /// </summary>
    [SkippableTheory]
    [InlineData(BackendType.Metal, nameof(IdentityKernels.AddFiveInt))]
    [InlineData(BackendType.Metal, nameof(IdentityKernels.AddPositiveZeroFloat))]
    [InlineData(BackendType.Metal, nameof(IdentityKernels.MulFiveInt))]
    [InlineData(BackendType.OpenCL, nameof(IdentityKernels.AddFiveInt))]
    [InlineData(BackendType.OpenCL, nameof(IdentityKernels.AddNegativeZeroFloat))]
    [InlineData(BackendType.OpenCL, nameof(IdentityKernels.MinFiveInt))]
    [InlineData(BackendType.OpenCL, nameof(IdentityKernels.MaxMinValueShort))]
    [InlineData(BackendType.OpenCL, nameof(IdentityKernels.MaxNegativeInfinityFloat))]
    public async System.Threading.Tasks.Task Forms_CompileNatively(
        BackendType backend,
        string kernel)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(backend),
            $"Native compiler for {backend} is not available");

        using var helper = new CompilationHelper(backend);
        var result = await helper.CompileToNativeAsync(GetKernel(kernel), backend);

        Assert.NotNull(result);
        Assert.True(result!.Success, $"Native compilation failed: {result.StdErr}");
    }

    /// <summary>
    /// Returns a kernel of <see cref="IdentityKernels"/>.
    /// </summary>
    private static MethodInfo GetKernel(string name) =>
        typeof(IdentityKernels).GetMethod(name)!;

    /// <summary>
    /// Generates the source of a kernel of <see cref="IdentityKernels"/>.
    /// </summary>
    private static string GenerateSource(BackendType backend, string kernel)
    {
        using var helper = new CompilationHelper(backend);
        return helper.GenerateBackendCode(GetKernel(kernel), backend).SourceCode;
    }
}
