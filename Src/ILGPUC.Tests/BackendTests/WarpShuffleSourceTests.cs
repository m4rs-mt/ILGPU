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
using ILGPUC.Backends.CPU;
using ILGPUC.Backends.OpenCL;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that warp shuffles return the own value of a lane whose source lane
/// lies outside the warp. The down and up shuffles of CUDA, ROCm and Metal do so
/// natively, while OpenCL and the CPU select the own value after their shuffles.
/// Xor and generic shuffles select a mask or source lane that reads the own lane
/// on every backend, unless it is a constant.
/// </summary>
public sealed class WarpShuffleSourceTests(ITestOutputHelper output)
{
    /// <summary>
    /// The warp size of the generic OpenCL target, which is the maximum sub-group
    /// size that the driver picks at run time.
    /// </summary>
    private const string MaxSubGroupSize = "(int)get_max_sub_group_size()";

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
    /// The CPU shuffle helpers return a default value for a source lane outside
    /// the warp, so the result of each down and up shuffle is selected against the
    /// own value by the lane plus the delta (down) or the lane and the delta (up).
    /// </summary>
    [Fact]
    public void CpuShuffle_SelectsOwnValueOutsideWarp()
    {
        var source = GenerateSource(
            BackendType.CPU,
            nameof(WarpKernels.WarpShuffleDownUpKernel));
        const string Shuffled =
            @"(?<r>\S+) = CPUVectorIntrinsics\.{0}<int>\((?<v>\S+), " +
            @"(?<d>param_\d+_delta)\);\s*" +
            @"CPUVectorIntrinsics\.Broadcast<int>\((?<b>\S+), \k<d>\);\s*";
        const string Selected =
            @"\s*CPUVectorIntrinsics\.Select<int>\(\S+, \k<c>, \k<r>, \k<v>\);";
        Assert.Matches(
            string.Format(Shuffled, "ShuffleDown") +
            @"CPUMathIntrinsics\.Add<int>\((?<s>\S+), warpLanes, \k<b>\);\s*" +
            @"CPUVectorIntrinsics\.Broadcast<int>\((?<w>\S+), 8\);\s*" +
            @"CPUMathIntrinsics\.LessThan<int>\((?<c>\S+), \k<s>, \k<w>\);" +
            Selected,
            source);
        Assert.Matches(
            string.Format(Shuffled, "ShuffleUp") +
            @"CPUMathIntrinsics\.GreaterEqual<int>\((?<c>\S+), warpLanes, \k<b>\);" +
            Selected,
            source);
    }

    /// <summary>
    /// The xor and generic shuffles of each backend, the unsigned type of its
    /// comparison, its warp size and its lane index.
    /// </summary>
    public static TheoryData<BackendType, string, string, string, string, string>
        XorLaneShuffles => new()
    {
        {
            BackendType.Cuda,
            "__shfl_xor_sync(ilgpu_warp_mask(), ",
            "__shfl_sync(ilgpu_warp_mask(), ",
            "unsigned int",
            "32",
            "(int)(threadIdx.x & (warpSize - 1))"
        },
        {
            BackendType.ROCm,
            "__shfl_xor(",
            "__shfl(",
            "unsigned int",
            "32",
            "(int)(__lane_id() % warpSize)"
        },
        {
            BackendType.Metal,
            "simd_shuffle_xor(",
            "simd_shuffle(",
            "uint",
            "32",
            "(int)thread_index_in_simdgroup"
        },
    };

    /// <summary>
    /// A mask outside the warp becomes 0 and a source lane outside the warp
    /// becomes the own lane before the shuffle; the shuffle result is stored
    /// unchanged. CUDA and ROCm wrap a source lane around, CUDA uses the low five
    /// bits of a mask, ROCm wraps a negative mask around, and Metal requires a
    /// valid lane.
    /// </summary>
    [Theory]
    [MemberData(nameof(XorLaneShuffles))]
    public void XorLaneShuffle_SelectsOwnLaneOutsideWarp(
        BackendType backend,
        string xor,
        string lane,
        string unsigned,
        string warpSize,
        string laneIndex)
    {
        var source = GenerateSource(
            backend,
            nameof(WarpKernels.WarpShuffleXorLaneKernel));
        AssertSelectedOrigins(source, xor, lane, unsigned, warpSize, laneIndex, 1);
    }

    /// <summary>
    /// The shuffles of the Intel and Khronos OpenCL targets select their masks
    /// and source lanes, as the results of out-of-range indices are undefined.
    /// </summary>
    [Theory]
    [InlineData(
        OpenCLTargets.Intel,
        "intel_sub_group_shuffle_xor(",
        "intel_sub_group_shuffle(",
        "16")]
    [InlineData(
        OpenCLTargets.Amd,
        "sub_group_shuffle_xor(",
        "sub_group_shuffle(",
        "64")]
    public void OpenCLXorLaneShuffle_SelectsOwnLaneOutsideWarp(
        string target,
        string xor,
        string lane,
        string warpSize)
    {
        var source = GenerateOpenCLSource(
            target,
            nameof(WarpKernels.WarpShuffleXorLaneKernel));
        AssertSelectedOrigins(
            source,
            xor,
            lane,
            "uint",
            warpSize,
            "(int)get_sub_group_local_id()",
            1);
    }

    /// <summary>
    /// The generic OpenCL target selects the source lane of its generic shuffles
    /// by the maximum sub-group size, and the result of its xor shuffles by the
    /// source lane (the lane xor the mask) against the own value, as the results
    /// of out-of-range lanes of the Khronos shuffles are undefined.
    /// </summary>
    [Fact]
    public void OpenCLGenericXorLaneShuffle_SelectsOwnValueOutsideWarp()
    {
        var source = GenerateOpenCLSource(
            OpenCLTargets.Source,
            nameof(WarpKernels.WarpShuffleXorLaneKernel));
        var max = Regex.Escape(MaxSubGroupSize);
        Assert.Single(Regex.Matches(
            source,
            @"\bsub_group_shuffle\(\w+, " +
            @"\(uint\)(?<p>param_\d+_sourceLane) < \(uint\)" + max +
            @" \? \k<p> : \(int\)get_sub_group_local_id\(\)\)"));
        var shuffle = Regex.Match(
            source,
            @"(?<r>\w+) = sub_group_shuffle_xor\((?<v>\w+), param_\d+_mask\);");
        Assert.True(shuffle.Success);
        Assert.Single(Regex.Matches(source, @"\bsub_group_shuffle_xor\("));
        Assert.Matches(
            @"\(uint\)\(\(int\)get_sub_group_local_id\(\) \^ param_\d+_mask\) < " +
            @"\(uint\)" + max + @" \? " + shuffle.Groups["r"].Value + " : " +
            shuffle.Groups["v"].Value + ";",
            source);
    }

    /// <summary>
    /// The fields of a structure are shuffled with one selected mask and one
    /// selected source lane.
    /// </summary>
    [Theory]
    [MemberData(nameof(XorLaneShuffles))]
    public void XorLaneShuffle_SelectsOneOriginForAllFields(
        BackendType backend,
        string xor,
        string lane,
        string unsigned,
        string warpSize,
        string laneIndex)
    {
        var source = GenerateSource(
            backend,
            nameof(WarpKernels.WarpShuffleXorLanePairKernel));
        AssertSelectedOrigins(source, xor, lane, unsigned, warpSize, laneIndex, 2);
    }

    /// <summary>
    /// Constant masks and source lanes are resolved at compile time: one inside
    /// the warp is shuffled without a selection, and one outside the warp stores
    /// the own value without a shuffle.
    /// </summary>
    [Theory]
    [InlineData(
        BackendType.Cuda,
        "__shfl_xor_sync(ilgpu_warp_mask(), ",
        "__shfl_sync(ilgpu_warp_mask(), ")]
    [InlineData(BackendType.ROCm, "__shfl_xor(", "__shfl(")]
    [InlineData(BackendType.Metal, "simd_shuffle_xor(", "simd_shuffle(")]
    public void XorLaneShuffle_ResolvesConstantOrigins(
        BackendType backend,
        string xor,
        string lane)
    {
        var source = GenerateSource(
            backend,
            nameof(WarpKernels.WarpShuffleXorLaneConstantKernel));
        Assert.Single(
            Regex.Matches(source, @"\b" + Regex.Escape(xor) + @"\w+, 1\);"));
        Assert.Single(
            Regex.Matches(source, @"\b" + Regex.Escape(lane) + @"\w+, 2\);"));
        Assert.Equal(2, Regex.Matches(source, @"\b" + Regex.Escape(xor)).Count +
            Regex.Matches(source, @"\b" + Regex.Escape(lane)).Count);
        Assert.DoesNotContain("?", ShuffleLines(source));
    }

    /// <summary>
    /// The CPU selects the mask of a xor shuffle like the GPU backends, as its
    /// warp size of 8 is a power of two, and a generic source lane against the
    /// lane index; constant masks and source lanes are resolved at compile time.
    /// </summary>
    [Fact]
    public void CpuXorLaneShuffle_SelectsOwnLaneOutsideWarp()
    {
        var source = GenerateSource(
            BackendType.CPU,
            nameof(WarpKernels.WarpShuffleXorLaneKernel));
        Assert.Matches(
            @"(\w+) = (?:unchecked)?\(\(uint\)\((param_\d+_mask)\)\) < " +
            @"(?:unchecked)?\(\(uint\)\(8\)\);\s*" +
            @"\S+ = CPUVectorIntrinsics\.ShuffleXor<int>\(\S+, \1 \? \2 : 0\);",
            source);
        Assert.Matches(
            @"(\w+) = (?:unchecked)?\(\(uint\)\(param_\d+_sourceLane\)\) < " +
            @"(?:unchecked)?\(\(uint\)\(8\)\);" +
            @"[^;]*;\s*CPUVectorIntrinsics\.Broadcast<bool>\((\w+), \1\);" +
            @"[^;]*;\s*CPUVectorIntrinsics\.Broadcast<int>\((\w+), " +
            @"param_\d+_sourceLane\);" +
            @"\s*CPUVectorIntrinsics\.Select<int>\((\S+), \2, \3, warpLanes\);" +
            @"\s*\S+ = CPUVectorIntrinsics\.Shuffle<int>\(\S+, \4\);",
            source);

        var constants = GenerateSource(
            BackendType.CPU,
            nameof(WarpKernels.WarpShuffleXorLaneConstantKernel));
        Assert.Single(Regex.Matches(constants, @"CPUVectorIntrinsics\.ShuffleXor<"));
        Assert.Contains("CPUVectorIntrinsics.ShuffleXor<int>(", constants);
        Assert.Single(Regex.Matches(constants, @"CPUVectorIntrinsics\.Shuffle<"));
    }

    /// <summary>
    /// For a warp size that is not a power of two, the source lane of a xor
    /// shuffle depends on the lane even for a mask inside the warp, so the CPU
    /// selects the result by the lane xor the mask instead of the mask.
    /// </summary>
    [Fact]
    public void CpuXorShuffle_SelectsResultForOtherWarpSizes()
    {
        var kernel = typeof(WarpKernels).GetMethod(
            nameof(WarpKernels.WarpShuffleXorLaneKernel))!;
        using var helper = new CompilationHelper(BackendType.CPU);
        var properties = new CompilationProperties();
        var module = helper.CompileToModule(kernel, properties, BackendType.CPU);
        var optimized = properties.OptimizationLevel.CreateTransformer().Apply(
            properties,
            helper.TypeManager,
            module);
        var source = new CPUBackend(vectorWidth: 6).GenerateCode(
            properties,
            helper.TypeManager,
            optimized).SourceCode;
        output.WriteLine(source);
        Assert.Matches(
            @"(\S+) = CPUVectorIntrinsics\.ShuffleXor<int>\((\S+), param_\d+_mask\);" +
            @"\s*CPUVectorIntrinsics\.Broadcast<int>\((\S+), param_\d+_mask\);" +
            @"\s*CPUMathIntrinsics\.Xor<int>\((\S+), warpLanes, \3\);" +
            @"\s*CPUVectorIntrinsics\.Broadcast<int>\((\S+), 6\);" +
            @"\s*CPUMathIntrinsics\.LessThan<uint>\((\S+), [^;]*\);" +
            @"\s*CPUVectorIntrinsics\.Select<int>\(\S+, \6, \1, \2\);",
            source);
    }

    /// <summary>
    /// The shuffles and warp sizes of the Intel and Khronos OpenCL targets.
    /// </summary>
    public static TheoryData<string, string, string, string> OpenCLShuffles => new()
    {
        {
            OpenCLTargets.Intel,
            "intel_sub_group_shuffle_down(",
            "intel_sub_group_shuffle_up(",
            "16"
        },
        {
            OpenCLTargets.Amd,
            "sub_group_shuffle_down(",
            "sub_group_shuffle_up(",
            "64"
        },
        {
            OpenCLTargets.Source,
            "sub_group_shuffle_down(",
            "sub_group_shuffle_up(",
            MaxSubGroupSize
        },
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
        string target,
        string down,
        string up,
        string warpSize)
    {
        var source = GenerateOpenCLSource(
            target,
            nameof(WarpKernels.WarpShuffleDownUpKernel));
        AssertSelectedShuffles(source, down, @"\+ {0} < " + Regex.Escape(warpSize), 1);
        AssertSelectedShuffles(source, up, ">= {0}", 1);
    }

    /// <summary>
    /// Structures are shuffled field by field, and the result of each field
    /// shuffle is selected against the own value of the field by one condition;
    /// the short field is shuffled as an int.
    /// </summary>
    [Theory]
    [MemberData(nameof(OpenCLShuffles))]
    public void OpenCLShuffle_SelectsOwnValueOfEachField(
        string target,
        string down,
        string up,
        string warpSize)
    {
        var source = GenerateOpenCLSource(
            target,
            nameof(WarpKernels.WarpShuffleDownUpPairKernel));
        AssertSelectedShuffles(source, down, @"\+ {0} < " + Regex.Escape(warpSize), 2);
        AssertSelectedShuffles(source, up, ">= {0}", 2);
    }

    /// <summary>
    /// Asserts that the source selects the mask m of its xor shuffles by
    /// <c>(unsigned)m &lt; warpSize ? m : 0</c> and the source lane s of its
    /// generic shuffles by <c>(unsigned)s &lt; warpSize ? s : laneIndex</c>, once
    /// each, and that it has the given number of both shuffles.
    /// </summary>
    private static void AssertSelectedOrigins(
        string source,
        string xor,
        string lane,
        string unsigned,
        string warpSize,
        string laneIndex,
        int count)
    {
        var type = Regex.Escape($"({unsigned})");
        string Selected(string parameter, string own) =>
            type + @"(?<p>param_\d+_" + parameter + @") < " +
            type + Regex.Escape(warpSize) +
            @" \? \k<p> : " + Regex.Escape(own);
        foreach (var (shuffle, parameter, own) in new[]
        {
            (xor, "mask", "0"),
            (lane, "sourceLane", laneIndex),
        })
        {
            var selected = Selected(parameter, own);
            Assert.Single(Regex.Matches(source, selected));
            var inline = Regex.Matches(
                source,
                @"\b" + Regex.Escape(shuffle) + @"[^;]+, " + selected + @"\);");
            var hoisted = Regex.Match(source, @"(?<t>\w+) = " + selected + ";");
            var uses = hoisted.Success
                ? Regex.Matches(
                    source,
                    @"\b" + Regex.Escape(shuffle) + @"[^;]+, " +
                    hoisted.Groups["t"].Value + @"\);").Count
                : 0;
            Assert.Equal(count, inline.Count + uses);
            Assert.Equal(
                count,
                Regex.Matches(source, @"\b" + Regex.Escape(shuffle)).Count);
        }
    }

    /// <summary>
    /// Returns the lines of the source that call a shuffle.
    /// </summary>
    private static string ShuffleLines(string source) =>
        string.Join(
            "\n",
            source.Split('\n').Where(line =>
                line.Contains("shfl") || line.Contains("shuffle")));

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
            var inWarp =
                @"\(int\)get_sub_group_local_id\(\) " +
                string.Format(condition, delta);

            // The fields of a structure share one condition variable
            var shared = Regex.Match(source, @"(\w+) = " + inWarp + ";");
            if (shared.Success)
                inWarp = @"\b" + shared.Groups[1].Value;
            var select =
                inWarp +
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
    /// the given target of <see cref="OpenCLTargets"/>.
    /// </summary>
    private string GenerateOpenCLSource(string target, string kernelName)
    {
        var kernel = typeof(WarpKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var properties = new CompilationProperties();
        var module = helper.CompileToModule(kernel, properties, BackendType.OpenCL);
        var optimized = properties.OptimizationLevel.CreateTransformer().Apply(
            properties,
            helper.TypeManager,
            module);
        var backend = OpenCLTargets.CreateBackend(target, 2, 0);
        var source = backend.GenerateCode(
            properties,
            helper.TypeManager,
            optimized).SourceCode;
        output.WriteLine(source);
        return source;
    }
}
