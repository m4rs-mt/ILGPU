// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OpenCLRequiredFeaturesTests.cs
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
/// Checks that the optional device features of an OpenCL kernel (fp64, fp16, 64-bit
/// atomics and sub-groups) are recorded by the code generator while it emits the
/// types and intrinsics, instead of being searched in the generated source text, and
/// that the capabilities of the compiled kernel report them.
/// </summary>
public sealed class OpenCLRequiredFeaturesTests
{
    /// <summary>
    /// A kernel whose names contain the keywords of the optional features, but
    /// which uses none of them.
    /// </summary>
    internal static void KeywordNamesKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int half = data[index];
        int @double = half + 1;
        int sub_group_size = @double * 2;
        data[index] = half + @double + sub_group_size + atom_add(half, 1);
    }

    private static int atom_add(int x, int y) => x + y;

    /// <summary>
    /// A type and a field with names of optional features (a nested type that hides
    /// <see cref="System.Half"/>).
    /// </summary>
    internal struct Half
    {
        public int Value { get; set; }
        public int Sub_group_size { get; set; }
    }

    /// <summary>
    /// A kernel whose type and field names contain the keywords of the optional
    /// features, but which uses none of them.
    /// </summary>
    internal static void KeywordTypesKernel(
        Index1D index,
        ArrayView1D<Half, Stride1D.Dense> data)
    {
        Half value = data[index];
        value.Value += value.Sub_group_size;
        data[index] = value;
    }

    private static MethodInfo GetKernel(Type type, string name) =>
        type.GetMethod(
            name,
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!;

    private static (KernelFeatures Features, string Wrapper) Generate(
        Type type,
        string name)
    {
        var kernel = GetKernel(type, name);
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var (compiled, wrapper) = helper.GenerateLauncher(kernel, BackendType.OpenCL);
        return (compiled.RequiredFeatures, wrapper);
    }

    private const string NoCapabilities =
        @"new CLAcceleratorCapabilities \{ CVersion = new CLCVersion\(\d+, \d+\) \};";

    private static string Capabilities(string flags) =>
        @"new CLAcceleratorCapabilities \{ CVersion = new CLCVersion\(\d+, \d+\), " +
        Regex.Escape(flags) + @" \};";

    /// <summary>
    /// The features of kernels follow the emitted types and intrinsics.
    /// </summary>
    [Theory]
    [InlineData(
        typeof(FloatArithmeticKernels),
        nameof(FloatArithmeticKernels.DoubleRemKernel),
        (int)KernelFeatures.Float64,
        "Float64 = true")]
    [InlineData(
        typeof(HalfPrecisionKernels),
        nameof(HalfPrecisionKernels.HalfConvertKernel),
        (int)KernelFeatures.Float16,
        "Float16 = true")]
    [InlineData(
        typeof(AtomicKernels),
        nameof(AtomicKernels.AtomicInt64Kernel),
        (int)KernelFeatures.Int64Atomics,
        "Int64Atomics = true")]
    [InlineData(
        typeof(WarpReduceKernels),
        nameof(WarpReduceKernels.WarpAllReduceAddKernel),
        (int)KernelFeatures.SubGroups,
        "SubGroups = true")]
    [InlineData(
        typeof(WarpReduceKernels),
        nameof(WarpReduceKernels.WarpInclusiveScanAddKernel),
        (int)KernelFeatures.SubGroups,
        "SubGroups = true")]
    [InlineData(
        typeof(WarpKernels),
        nameof(WarpKernels.WarpBarrierKernel),
        (int)KernelFeatures.SubGroups,
        "SubGroups = true")]
    [InlineData(
        typeof(WarpKernels),
        nameof(WarpKernels.WarpLaneIdxKernel),
        (int)KernelFeatures.SubGroups,
        "SubGroups = true")]
    public void UsedFeatures_AreRequired(
        Type type,
        string kernel,
        int expected,
        string flags)
    {
        var (features, wrapper) = Generate(type, kernel);
        Assert.Equal((KernelFeatures)expected, features);
        Assert.Matches(Capabilities(flags), wrapper);
    }

    /// <summary>
    /// Kernels that only use work-group functions require no optional feature.
    /// </summary>
    [Theory]
    [InlineData(typeof(GroupKernels), nameof(GroupKernels.GroupBarrierKernel))]
    [InlineData(typeof(GroupKernels), nameof(GroupKernels.GroupDimensionKernel))]
    [InlineData(typeof(BasicIfKernels), nameof(BasicIfKernels.IfTrueKernel))]
    public void UnusedFeatures_AreNotRequired(Type type, string kernel)
    {
        var (features, wrapper) = Generate(type, kernel);
        Assert.Equal(KernelFeatures.None, features);
        Assert.Matches(NoCapabilities, wrapper);
    }

    /// <summary>
    /// Names that contain the keywords of optional features do not make the kernel
    /// require them. This is a guard only: the names the generator emits (variables,
    /// <c>struct_{id}</c> and <c>method_{name}_{id}</c>) never matched the former
    /// regular expressions over the source either, so the test also passes for them.
    /// </summary>
    [Theory]
    [InlineData(nameof(KeywordNamesKernel))]
    [InlineData(nameof(KeywordTypesKernel))]
    public void KeywordNames_DoNotRequireFeatures(string kernel)
    {
        var (features, wrapper) = Generate(typeof(OpenCLRequiredFeaturesTests), kernel);
        Assert.Equal(KernelFeatures.None, features);
        Assert.Matches(NoCapabilities, wrapper);
    }

    /// <summary>
    /// The pragmas that enable fp16 follow the same features as the capabilities.
    /// </summary>
    [Fact]
    public void Float16Pragma_FollowsTheRequiredFeature()
    {
        var kernel = GetKernel(
            typeof(HalfPrecisionKernels),
            nameof(HalfPrecisionKernels.HalfConvertKernel));
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var source = helper.GenerateBackendCode(kernel, BackendType.OpenCL).SourceCode;
        Assert.Contains("cl_khr_fp16", source);

        var plain = GetKernel(
            typeof(BasicIfKernels),
            nameof(BasicIfKernels.IfTrueKernel));
        source = helper.GenerateBackendCode(plain, BackendType.OpenCL).SourceCode;
        Assert.DoesNotContain("cl_khr_fp16", source);
    }
}
