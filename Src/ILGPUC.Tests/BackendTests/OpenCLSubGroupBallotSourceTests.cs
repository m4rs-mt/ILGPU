// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OpenCLSubGroupBallotSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Backends.OpenCL;
using ILGPUC.Compilers;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that OpenCL counts and ranks the lanes of a sub-group whose value is 0 or
/// 1, in sums and prefix sums of such values and in the warp radix sorts, with a
/// ballot of <c>cl_khr_subgroup_ballot</c> if the device compiler defines the
/// extension, and with the sub-group sums of <c>cl_khr_subgroups</c> otherwise, and
/// that both forms compile.
/// </summary>
public sealed class OpenCLSubGroupBallotSourceTests
{
    /// <summary>
    /// Kernels with sub-group counts and a kernel without.
    /// </summary>
    private static class BallotKernels
    {
        public static void BitCounts(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int bit = data[index] > 0 ? 1 : 0;
            data[index] =
                Warp.AllReduce(bit, (a, b) => a + b) +
                Warp.ExclusiveScan(bit, 0, (a, b) => a + b) * 64 +
                Warp.InclusiveScan(bit, (a, b) => a + b) * 4096;
        }

        public static void BarrierPopCount(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.BarrierPopCount(data[index] > 0);

        public static void AllReduceMaxInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.AllReduce(data[index], (a, b) => Math.Max(a, b));

        public static void WarpRadixSortDescendingUInt8(
            Index1D index, ArrayView1D<byte, Stride1D.Dense> data) =>
            data[index] = Warp.RadixSort<byte, DescendingUInt8>(data[index]);

        public static void WarpRadixSortInt16(
            Index1D index, ArrayView1D<short, Stride1D.Dense> data) =>
            data[index] = Warp.RadixSort<short, AscendingInt16>(data[index]);

        public static void WarpRadixSortInt64(
            Index1D index, ArrayView1D<long, Stride1D.Dense> data) =>
            data[index] = Warp.RadixSort<long, AscendingInt64>(data[index]);
    }

    private const string Guard = "#if defined(cl_khr_subgroup_ballot)";
    private const string Count = "ILGPU_SUB_GROUP_POPCOUNT(";
    private const string Rank = "ILGPU_SUB_GROUP_EXCLUSIVE_POPCOUNT(";

    /// <summary>
    /// The definitions of the counts: ballots with the extension, the sub-group
    /// sum and exclusive prefix sum of the predicate as 1 or 0 without it.
    /// </summary>
    private static readonly string[] Macros =
    [
        Guard,
        "#define ILGPU_SUB_GROUP_POPCOUNT(p) " +
            "((int)sub_group_ballot_bit_count(sub_group_ballot(p)))",
        "#define ILGPU_SUB_GROUP_EXCLUSIVE_POPCOUNT(p) " +
            "((int)sub_group_ballot_exclusive_scan(sub_group_ballot(p)))",
        "#else",
        "#define ILGPU_SUB_GROUP_POPCOUNT(p) sub_group_reduce_add((p) ? 1 : 0)",
        "#define ILGPU_SUB_GROUP_EXCLUSIVE_POPCOUNT(p) " +
            "sub_group_scan_exclusive_add((p) ? 1 : 0)",
        "#endif",
    ];

    /// <summary>
    /// The OpenCL targets: Intel (sub-groups of 16), AMD (64) and the default
    /// target, whose sub-group size is unknown at compile time.
    /// </summary>
    public enum Target
    {
        Intel,
        Amd,
        Default,
    }

    /// <summary>
    /// Sums and prefix sums of values that are 0 or 1 and the pop count of a warp
    /// barrier count the lanes with the macros, which the source defines once.
    /// </summary>
    [Theory]
    [InlineData(Target.Intel, nameof(BallotKernels.BitCounts), 1, 2)]
    [InlineData(Target.Amd, nameof(BallotKernels.BitCounts), 1, 2)]
    [InlineData(Target.Default, nameof(BallotKernels.BitCounts), 1, 2)]
    [InlineData(Target.Intel, nameof(BallotKernels.BarrierPopCount), 1, 0)]
    [InlineData(Target.Amd, nameof(BallotKernels.BarrierPopCount), 1, 0)]
    [InlineData(Target.Default, nameof(BallotKernels.BarrierPopCount), 1, 0)]
    public void BitCounts_CountWithBallotsIfTheDeviceHasThem(
        Target target,
        string kernel,
        int counts,
        int ranks)
    {
        var source = GenerateSource(GetKernel(kernel), target);
        AssertCounts(source, counts, ranks);
        AssertNoOtherSums(source);
        Assert.DoesNotContain("sub_group_scan_inclusive_add(", source);
    }

    /// <summary>
    /// The group radix sort ranks the keys of every 2-bit digit with one warp scan
    /// of a flag with a byte per digit value, which is no sum of values that are 0
    /// or 1, so it uses and defines none of the macros.
    /// </summary>
    [Theory]
    [InlineData(Target.Intel)]
    [InlineData(Target.Amd)]
    public void GroupRadixSort_RanksDigitsWithoutBallots(Target target)
    {
        var source = GenerateSource(
            GetKernel(nameof(RadixSortKernels.GroupRadixSortAscendingInt32Kernel)),
            target);
        Assert.DoesNotContain(Guard, source);
        Assert.DoesNotContain("ILGPU_SUB_GROUP", source);
    }

    /// <summary>
    /// The warp radix sort ranks the lanes of every bit of its keys with the
    /// counts instead of scans of shuffles, for keys of every width.
    /// </summary>
    [Theory]
    [InlineData(Target.Intel, 8)]
    [InlineData(Target.Intel, 16)]
    [InlineData(Target.Intel, 32)]
    [InlineData(Target.Intel, 64)]
    [InlineData(Target.Amd, 8)]
    [InlineData(Target.Amd, 16)]
    [InlineData(Target.Amd, 32)]
    [InlineData(Target.Amd, 64)]
    public void WarpRadixSort_RanksBitsWithBallotsIfTheDeviceHasThem(
        Target target,
        int bits)
    {
        var source = GenerateSource(GetWarpRadixSortKernel(bits), target);
        AssertCounts(source, counts: bits, ranks: bits);
        AssertNoOtherSums(source);
        Assert.DoesNotContain("shuffle_up(", source);
    }

    /// <summary>
    /// Kernels without sub-group counts do not define the macros.
    /// </summary>
    [Theory]
    [InlineData(Target.Intel)]
    [InlineData(Target.Amd)]
    [InlineData(Target.Default)]
    public void KernelsWithoutCounts_DoNotDefineTheMacros(Target target)
    {
        var source = GenerateSource(
            GetKernel(nameof(BallotKernels.AllReduceMaxInt)),
            target);
        Assert.DoesNotContain(Guard, source);
        Assert.DoesNotContain("ILGPU_SUB_GROUP", source);
    }

    /// <summary>
    /// The Intel compiler defines <c>cl_khr_subgroup_ballot</c> and compiles the
    /// ballots; a device compiler without the extension, modeled by undefining
    /// its macro, compiles the sub-group sums.
    /// </summary>
    [SkippableTheory]
    [InlineData(nameof(BallotKernels.BitCounts), true)]
    [InlineData(nameof(BallotKernels.BitCounts), false)]
    [InlineData(nameof(BallotKernels.BarrierPopCount), true)]
    [InlineData(nameof(BallotKernels.BarrierPopCount), false)]
    [InlineData(nameof(BallotKernels.WarpRadixSortDescendingUInt8), true)]
    [InlineData(nameof(BallotKernels.WarpRadixSortDescendingUInt8), false)]
    [InlineData(nameof(BallotKernels.WarpRadixSortInt16), true)]
    [InlineData(nameof(BallotKernels.WarpRadixSortInt16), false)]
    [InlineData(nameof(RadixSortKernels.WarpRadixSortAscendingInt32Kernel), true)]
    [InlineData(nameof(RadixSortKernels.WarpRadixSortAscendingInt32Kernel), false)]
    [InlineData(nameof(BallotKernels.WarpRadixSortInt64), true)]
    [InlineData(nameof(BallotKernels.WarpRadixSortInt64), false)]
    [InlineData(nameof(RadixSortKernels.GroupRadixSortAscendingInt32Kernel), true)]
    [InlineData(nameof(RadixSortKernels.GroupRadixSortAscendingInt32Kernel), false)]
    public async Task Counts_CompileWithAndWithoutTheExtension(
        string kernel,
        bool extension)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(BackendType.OpenCL),
            "Native compiler for OpenCL is not available");

        var properties = new CompilationProperties();
        var backend = CreateBackend(Target.Intel);
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var source = AssertionRecorder.Run(() => helper.GenerateBackendCode(
            GetKernel(kernel),
            backend,
            properties));
        var prefix = extension
            ? "#ifndef cl_khr_subgroup_ballot\n" +
                "#error \"cl_khr_subgroup_ballot is not defined\"\n" +
                "#endif\n"
            : "#undef cl_khr_subgroup_ballot\n";
        source = source with { SourceCode = prefix + source.SourceCode };

        var manager = await CompilerManagerFactory.ResolveAsync(
            CompilationTarget.OpenCLIntel);
        var result = await backend.CompileSourceAsync(source, manager, properties);

        Assert.NotNull(result);
        Assert.True(result!.Success, $"Native compilation failed: {result.StdErr}");
    }

    /// <summary>
    /// Asserts the macro definitions and the number of counts and ranks.
    /// </summary>
    private static void AssertCounts(string source, int counts, int ranks)
    {
        var lines = source.Split('\n');
        int start = Array.FindIndex(lines, line => line.TrimEnd() == Guard);
        Assert.True(start >= 0, $"no {Guard} in:\n{source}");
        for (int i = 0; i < Macros.Length; ++i)
            Assert.Equal(Macros[i], lines[start + i].TrimEnd());
        Assert.Single(Regex.Matches(source, Regex.Escape(Guard)));

        // The definitions name each macro twice
        Assert.Equal(counts + 2, Regex.Matches(source, Regex.Escape(Count)).Count);
        Assert.Equal(ranks + 2, Regex.Matches(source, Regex.Escape(Rank)).Count);
    }

    /// <summary>
    /// Asserts that the macro definitions hold the only sub-group sums.
    /// </summary>
    private static void AssertNoOtherSums(string source)
    {
        Assert.Single(Regex.Matches(source, @"sub_group_reduce_add\("));
        Assert.Single(Regex.Matches(source, @"sub_group_scan_exclusive_add\("));
    }

    /// <summary>
    /// Returns the warp radix sort of keys with the given number of bits.
    /// </summary>
    private static MethodInfo GetWarpRadixSortKernel(int bits) =>
        bits switch
        {
            8 => GetKernel(nameof(BallotKernels.WarpRadixSortDescendingUInt8)),
            16 => GetKernel(nameof(BallotKernels.WarpRadixSortInt16)),
            64 => GetKernel(nameof(BallotKernels.WarpRadixSortInt64)),
            _ => GetKernel(nameof(RadixSortKernels.WarpRadixSortAscendingInt32Kernel)),
        };

    /// <summary>
    /// Returns a kernel of <see cref="BallotKernels"/> or
    /// <see cref="RadixSortKernels"/>.
    /// </summary>
    private static MethodInfo GetKernel(string name) =>
        typeof(BallotKernels).GetMethod(name) ??
        typeof(RadixSortKernels).GetMethod(name)!;

    /// <summary>
    /// Creates the backend of the given target.
    /// </summary>
    private static OpenCLBackend CreateBackend(Target target) =>
        target switch
        {
            Target.Intel => new OpenCLIntelBackend(2, 0),
            Target.Amd => new OpenCLAmdBackend(2, 0, OpenCLTargets.AmdWavefrontSize),
            _ => new OpenCLBackend(2, 0),
        };

    /// <summary>
    /// Generates the source of the given kernel for the given target.
    /// </summary>
    private static string GenerateSource(MethodInfo kernel, Target target)
    {
        using var helper = new CompilationHelper(BackendType.OpenCL);
        return AssertionRecorder.Run(() => helper.GenerateBackendCode(
            kernel,
            CreateBackend(target))).SourceCode;
    }
}
