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
using ILGPUC.Backends.OpenCL;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using System;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that Metal and OpenCL scan warps exclusively with their native functions
/// only if the identity of the scan is the value that the native function gives the
/// first lane, or if the identity is not the neutral element of the operation and
/// the native scan of the neutral element can be combined with it, and with
/// shuffles otherwise, so that the first lane receives the identity. A scan applies
/// an identity that is not the neutral element exactly once, to the result of every
/// lane.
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

        public static void AddHalfFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(data[index], 0.5f, (a, b) => a + b);

        public static void XorNinetyInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(data[index], 90, (a, b) => a ^ b);

        public static void MaxThreeHalfFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(data[index], 3.5f, XMath.Max);

        public static void MinFiveShort(
            Index1D index, ArrayView1D<short, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(data[index], (short)5, XMath.Min);
    }

    private const string MetalExclusive = "simd_prefix_exclusive_";
    private const string MetalShuffleUp = "simd_shuffle_up(";
    private const string OpenCLExclusive = "sub_group_scan_exclusive_";
    private const string OpenCLShuffleUp = "shuffle_up(";

    // The first lane of a shuffle scan, and the combination with the identity
    private const string AddFive = @"\? 0 : \w+\) \+ 5;";
    private const string XorNinety = @"\? 0 : \w+\) \^ 90;";
    private const string NeutralZero = @"== 0 \? 0 : \w+;";
    private const string RocmMax =
        @"(\w+) = \(int\)\(__lane_id\(\) % warpSize\) == 0 \? -INFINITY : \w+;" +
        @"[^;]*fmaxf\(\1, 3\.5f\)";
    private const string CudaMax =
        @"(\w+) = \(int\)\(threadIdx\.x & \(warpSize - 1\)\) == 0 \? " +
        @"-INFINITY : \w+;[^;]*fmaxf\(\1, 3\.5f\)";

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
    /// Metal scans with shuffles for +0.0 in a float addition, which is neutral,
    /// but the native scan gives the first lane -0.0.
    /// </summary>
    [Theory]
    [InlineData(nameof(IdentityKernels.AddPositiveZeroFloat))]
    public void Metal_OtherIdentity_ScansWithShuffles(string kernel)
    {
        var source = GenerateSource(BackendType.Metal, kernel);
        Assert.DoesNotContain(MetalExclusive, source);
        Assert.Contains(MetalShuffleUp, source);
    }

    /// <summary>
    /// Metal combines an identity that is not the neutral element, also one that
    /// is not a constant, with the result of the native scan of the neutral
    /// element, which gives the first lane the identity.
    /// </summary>
    [Theory]
    [InlineData(
        nameof(IdentityKernels.AddFiveInt),
        "simd_prefix_exclusive_sum(",
        @"= \w+ \+ 5;")]
    [InlineData(
        nameof(IdentityKernels.MulFiveInt),
        "simd_prefix_exclusive_product(",
        @"= \w+ \* 5;")]
    [InlineData(
        nameof(IdentityKernels.AddHalfFloat),
        "simd_prefix_exclusive_sum(",
        @"= \w+ \+ 0\.5f;")]
    [InlineData(
        nameof(IdentityKernels.AddRuntimeIdentityInt),
        "simd_prefix_exclusive_sum(",
        @"= \w+ \+ \w+;")]
    public void Metal_NonNeutralIdentity_AppliesIdentityToNativeScan(
        string kernel,
        string call,
        string apply)
    {
        var source = GenerateSource(BackendType.Metal, kernel);
        Assert.Contains(call, source);
        Assert.Matches(apply, source);
        Assert.DoesNotContain(MetalShuffleUp, source);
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
    /// OpenCL scans with shuffles for -0.0 in a float addition, which is neutral,
    /// but the native scan gives the first lane +0.0, and for every float minimum
    /// or maximum, whose native first-lane value is unverified.
    /// </summary>
    [Theory]
    [InlineData(nameof(IdentityKernels.AddNegativeZeroFloat))]
    [InlineData(nameof(IdentityKernels.MaxNegativeInfinityFloat))]
    [InlineData(nameof(IdentityKernels.MaxThreeHalfFloat))]
    public void OpenCL_OtherIdentity_ScansWithShuffles(string kernel)
    {
        var source = GenerateSource(BackendType.OpenCL, kernel);
        Assert.DoesNotContain(OpenCLExclusive, source);
        Assert.Contains(OpenCLShuffleUp, source);
    }

    /// <summary>
    /// OpenCL combines an identity that is not the neutral element, also one that
    /// is not a constant, with the result of the native scan of the neutral
    /// element, which gives the first lane the identity. Small integers are
    /// scanned as 32-bit integers.
    /// </summary>
    [Theory]
    [InlineData(
        nameof(IdentityKernels.AddFiveInt),
        "sub_group_scan_exclusive_add(",
        @"= \w+ \+ 5;")]
    [InlineData(
        nameof(IdentityKernels.AddHalfFloat),
        "sub_group_scan_exclusive_add(",
        @"= \w+ \+ 0\.5f;")]
    [InlineData(
        nameof(IdentityKernels.MinFiveInt),
        "sub_group_scan_exclusive_min(",
        @"min\(\w+, 5\)")]
    [InlineData(
        nameof(IdentityKernels.MinFiveShort),
        "sub_group_scan_exclusive_min(",
        @"min\(\w+, 5\)")]
    [InlineData(
        nameof(IdentityKernels.MaxZeroInt),
        "sub_group_scan_exclusive_max(",
        @"max\(\w+, 0\)")]
    [InlineData(
        nameof(IdentityKernels.MaxMinValueShort),
        "sub_group_scan_exclusive_max(",
        @"max\(\w+, -32768\)")]
    [InlineData(
        nameof(IdentityKernels.AddRuntimeIdentityInt),
        "sub_group_scan_exclusive_add(",
        @"= \w+ \+ \w+;")]
    public void OpenCL_NonNeutralIdentity_AppliesIdentityToNativeScan(
        string kernel,
        string call,
        string apply)
    {
        var source = GenerateSource(BackendType.OpenCL, kernel);
        Assert.Contains(call, source);
        Assert.Matches(apply, source);
        Assert.DoesNotContain(OpenCLShuffleUp, source);
    }

    /// <summary>
    /// The generic OpenCL target, whose sub-group size is unknown, so that it
    /// cannot scan with shuffles, combines an identity that is not the neutral
    /// element with the native scan, too, instead of dropping it.
    /// </summary>
    [Fact]
    public void OpenCLGenericTarget_NonNeutralIdentity_AppliesIdentityToNativeScan()
    {
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var properties = new CompilationProperties();
        var module = helper.CompileToModule(
            GetKernel(nameof(IdentityKernels.AddFiveInt)),
            properties,
            BackendType.OpenCL);
        module = properties.OptimizationLevel.CreateTransformer().Apply(
            properties,
            helper.TypeManager,
            module);
        var source = new OpenCLBackend(2, 0).GenerateCode(
            properties,
            helper.TypeManager,
            module).SourceCode;

        Assert.Contains("sub_group_scan_exclusive_add(", source);
        Assert.Matches(@"= \w+ \+ 5;", source);
    }

    /// <summary>
    /// The shuffle scans of every backend give the first lane the neutral element
    /// instead of an identity that is not the neutral element, and combine the
    /// identity with the result of every lane. A neutral identity is selected for
    /// the first lane, without another operation.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda, nameof(IdentityKernels.AddFiveInt), AddFive)]
    [InlineData(BackendType.Cuda, nameof(IdentityKernels.XorNinetyInt), XorNinety)]
    [InlineData(BackendType.Cuda, nameof(IdentityKernels.MaxThreeHalfFloat), CudaMax)]
    [InlineData(BackendType.Cuda, nameof(IdentityKernels.AddZeroInt), NeutralZero)]
    [InlineData(BackendType.ROCm, nameof(IdentityKernels.MaxThreeHalfFloat), RocmMax)]
    [InlineData(BackendType.Metal, nameof(IdentityKernels.XorNinetyInt), XorNinety)]
    [InlineData(BackendType.OpenCL, nameof(IdentityKernels.XorNinetyInt), XorNinety)]
    public void Shuffles_NonNeutralIdentity_AppliesIdentityOnce(
        BackendType backend,
        string kernel,
        string apply)
    {
        var source = GenerateSource(backend, kernel);
        Assert.Matches(apply, source);
    }

    /// <summary>
    /// ROCm combines an identity that is not the neutral element with the result
    /// of the wavefront scan of the neutral element.
    /// </summary>
    [Theory]
    [InlineData(
        nameof(IdentityKernels.AddFiveInt),
        "__ockl_wfscan_add_i32(",
        @"= \w+ \+ 5;")]
    [InlineData(
        nameof(IdentityKernels.XorNinetyInt),
        "__ockl_wfscan_xor_i32(",
        @"= \w+ \^ 90;")]
    [InlineData(
        nameof(IdentityKernels.MaxZeroInt),
        "__ockl_wfscan_max_i32(",
        @"max\(\w+, 0\)")]
    public void Rocm_NonNeutralIdentity_AppliesIdentityToNativeScan(
        string kernel,
        string call,
        string apply)
    {
        var source = GenerateSource(BackendType.ROCm, kernel);
        Assert.Contains(call, source);
        Assert.Matches(apply, source);
        Assert.DoesNotContain("__shfl_up", source);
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
    private async System.Threading.Tasks.Task Forms_CompileNatively(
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

    [SkippableTheory]
    [InlineData(BackendType.Cuda, nameof(IdentityKernels.AddFiveInt))]
    [InlineData(BackendType.Cuda, nameof(IdentityKernels.XorNinetyInt))]
    [Trait("Backend", "Cuda")]
    public System.Threading.Tasks.Task Cuda_Forms_CompileNatively(
        BackendType backend,
        string kernel) =>
        Forms_CompileNatively(backend, kernel);

    [SkippableTheory]
    [InlineData(BackendType.ROCm, nameof(IdentityKernels.AddFiveInt))]
    [InlineData(BackendType.ROCm, nameof(IdentityKernels.XorNinetyInt))]
    [Trait("Backend", "ROCm")]
    public System.Threading.Tasks.Task ROCm_Forms_CompileNatively(
        BackendType backend,
        string kernel) =>
        Forms_CompileNatively(backend, kernel);

    [SkippableTheory]
    [InlineData(BackendType.OpenCL, nameof(IdentityKernels.AddFiveInt))]
    [InlineData(BackendType.OpenCL, nameof(IdentityKernels.AddNegativeZeroFloat))]
    [InlineData(BackendType.OpenCL, nameof(IdentityKernels.MinFiveInt))]
    [InlineData(BackendType.OpenCL, nameof(IdentityKernels.MaxMinValueShort))]
    [InlineData(BackendType.OpenCL, nameof(IdentityKernels.MaxNegativeInfinityFloat))]
    [InlineData(BackendType.OpenCL, nameof(IdentityKernels.MaxZeroInt))]
    [InlineData(BackendType.OpenCL, nameof(IdentityKernels.AddRuntimeIdentityInt))]
    [InlineData(BackendType.OpenCL, nameof(IdentityKernels.MaxThreeHalfFloat))]
    [Trait("Backend", "OpenCL")]
    public System.Threading.Tasks.Task OpenCL_Forms_CompileNatively(
        BackendType backend,
        string kernel) =>
        Forms_CompileNatively(backend, kernel);

    [SkippableTheory]
    [InlineData(BackendType.Metal, nameof(IdentityKernels.AddFiveInt))]
    [InlineData(BackendType.Metal, nameof(IdentityKernels.AddPositiveZeroFloat))]
    [InlineData(BackendType.Metal, nameof(IdentityKernels.MulFiveInt))]
    [InlineData(BackendType.Metal, nameof(IdentityKernels.AddHalfFloat))]
    [InlineData(BackendType.Metal, nameof(IdentityKernels.AddRuntimeIdentityInt))]
    [InlineData(BackendType.Metal, nameof(IdentityKernels.MaxThreeHalfFloat))]
    [Trait("Backend", "Metal")]
    public System.Threading.Tasks.Task Metal_Forms_CompileNatively(
        BackendType backend,
        string kernel) =>
        Forms_CompileNatively(backend, kernel);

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
