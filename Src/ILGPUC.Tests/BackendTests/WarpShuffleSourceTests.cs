// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpShuffleSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Backends.OpenCL;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that <c>Warp.ShuffleDown</c> and <c>Warp.ShuffleUp</c> return the own
/// value of a lane whose source lane lies outside the warp: CUDA, ROCm and Metal
/// shuffles do so natively, while OpenCL selects the own value after its shuffle.
/// </summary>
public sealed class WarpShuffleSourceTests(ITestOutputHelper output)
{
    /// <summary>
    /// The down and up shuffles of the backends that keep the own value natively.
    /// </summary>
    public static TheoryData<BackendType, string, string> NativeShuffles => new()
    {
        {
            BackendType.Cuda,
            "__shfl_down_sync(ilgpu_warp_mask(), ",
            "__shfl_up_sync(ilgpu_warp_mask(), "
        },
        { BackendType.ROCm, "__shfl_down(", "__shfl_up(" },
        { BackendType.Metal, "simd_shuffle_down(", "simd_shuffle_up(" },
    };

    /// <summary>
    /// CUDA, ROCm and Metal store the result of their shuffles unchanged.
    /// </summary>
    [Theory]
    [MemberData(nameof(NativeShuffles))]
    public void NativeShuffle_StoresShuffleResult(
        BackendType backend,
        string down,
        string up)
    {
        var source = GenerateSource(backend, nameof(WarpKernels.WarpShuffleDownUpKernel));
        foreach (var shuffle in new[] { down, up })
        {
            var stored = new Regex(
                @"(\w+) = " + Regex.Escape(shuffle) + @"\w+, \w+\);\s*" +
                @"\*\([^;]*\) = \1;");
            Assert.Matches(stored, source);
        }
    }

    /// <summary>
    /// The CPU backend calls its shuffle helpers, which keep the own value of a
    /// lane whose source lane lies outside the warp.
    /// </summary>
    [Fact]
    public void CpuShuffle_CallsShuffleHelpers()
    {
        var source = GenerateSource(
            BackendType.CPU,
            nameof(WarpKernels.WarpShuffleDownUpKernel));
        Assert.Contains("CPUVectorIntrinsics.ShuffleDown<int>(", source);
        Assert.Contains("CPUVectorIntrinsics.ShuffleUp<int>(", source);
    }

    /// <summary>
    /// The shuffles and warp sizes of the Intel and Khronos OpenCL targets.
    /// </summary>
    public static TheoryData<bool, string, string, int> OpenCLShuffles => new()
    {
        {
            true,
            "intel_sub_group_shuffle_down(",
            "intel_sub_group_shuffle_up(",
            16
        },
        { false, "sub_group_shuffle_down(", "sub_group_shuffle_up(", 64 },
    };

    /// <summary>
    /// OpenCL leaves the result of a lane whose source lane lies outside the
    /// sub-group undefined (Khronos) or wraps around (Intel), so the result of
    /// each shuffle, which every lane executes, is selected against the own value
    /// by the lane plus or minus the delta.
    /// </summary>
    [Theory]
    [MemberData(nameof(OpenCLShuffles))]
    public void OpenCLShuffle_SelectsOwnValueOutsideWarp(
        bool intel,
        string down,
        string up,
        int warpSize)
    {
        var source = GenerateOpenCLSource(
            intel,
            nameof(WarpKernels.WarpShuffleDownUpKernel));
        AssertSelectedShuffles(source, down, @"\+ {0} < " + warpSize, 1);
        AssertSelectedShuffles(source, up, ">= {0}", 1);
    }

    /// <summary>
    /// Structures are shuffled field by field, and the result of each field
    /// shuffle is selected against the own value of the field; the short field is
    /// shuffled as an int.
    /// </summary>
    [Theory]
    [MemberData(nameof(OpenCLShuffles))]
    public void OpenCLShuffle_SelectsOwnValueOfEachField(
        bool intel,
        string down,
        string up,
        int warpSize)
    {
        var source = GenerateOpenCLSource(
            intel,
            nameof(WarpKernels.WarpShuffleDownUpPairKernel));
        AssertSelectedShuffles(source, down, @"\+ {0} < " + warpSize, 2);
        AssertSelectedShuffles(source, up, ">= {0}", 2);
    }

    /// <summary>
    /// Asserts that the source contains the given number of shuffles of a value v
    /// by a delta d into a variable r, and that each r is selected against v by
    /// the condition on the lane index and d.
    /// </summary>
    /// <param name="source">The generated source.</param>
    /// <param name="shuffle">The shuffle function and its opening parenthesis.</param>
    /// <param name="condition">
    /// The pattern of the condition following the lane index, with d as {0}.
    /// </param>
    /// <param name="count">The expected number of shuffles.</param>
    private static void AssertSelectedShuffles(
        string source,
        string shuffle,
        string condition,
        int count)
    {
        var shuffles = Regex.Matches(
            source,
            @"(\w+) = " + Regex.Escape(shuffle) + @"(\w+)(?:, \2)?, (\w+)\);");
        Assert.Equal(count, shuffles.Count);
        foreach (Match match in shuffles)
        {
            var delta = Regex.Escape(match.Groups[3].Value);
            var select =
                @"\(int\)get_sub_group_local_id\(\) " +
                string.Format(condition, delta) +
                $@" \? {match.Groups[1].Value} : {match.Groups[2].Value}\b";
            Assert.Matches(select, source);
        }
    }

    /// <summary>
    /// Generates the source of a kernel of <see cref="WarpKernels"/>.
    /// </summary>
    private string GenerateSource(BackendType backend, string kernelName)
    {
        var kernel = typeof(WarpKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(backend);
        var source = helper.GenerateBackendCode(kernel, backend).SourceCode;
        output.WriteLine(source);
        return source;
    }

    /// <summary>
    /// Generates the OpenCL source of a kernel of <see cref="WarpKernels"/> for
    /// the Intel target or the Khronos target, which uses the shuffles of
    /// cl_khr_subgroup_shuffle_relative.
    /// </summary>
    private string GenerateOpenCLSource(bool intel, string kernelName)
    {
        var kernel = typeof(WarpKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var properties = new CompilationProperties();
        var module = helper.CompileToModule(kernel, properties, BackendType.OpenCL);
        var optimized = properties.OptimizationLevel.CreateTransformer().Apply(
            properties,
            helper.TypeManager,
            module);
        OpenCLBackend backend = intel
            ? new OpenCLIntelBackend(2, 0)
            : new OpenCLAmdBackend(2, 0);
        var source = backend.GenerateCode(
            properties,
            helper.TypeManager,
            optimized).SourceCode;
        output.WriteLine(source);
        return source;
    }
}
