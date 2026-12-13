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
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that OpenCL counts and ranks the lanes of a sub-group whose value is 0 or
/// 1, in sums and prefix sums of such values and in the warp radix sorts. The
/// source of the generic target uses a ballot of <c>cl_khr_subgroup_ballot</c> if
/// the device compiler, which builds it, defines the extension, and the sub-group
/// sums of <c>cl_khr_subgroups</c> otherwise. The Intel and AMD targets compile
/// to SPIR-V offline, where the macro of the extension does not say what the
/// device has, so they use the sub-group sums, which the SPIR-V must not replace
/// by the capability of the ballot. Both forms compile.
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
    /// The definitions of the counts as the sub-group sum and exclusive prefix sum
    /// of the predicate as 1 or 0.
    /// </summary>
    private static readonly string[] SumMacros =
    [
        "#define ILGPU_SUB_GROUP_POPCOUNT(p) sub_group_reduce_add((p) ? 1 : 0)",
        "#define ILGPU_SUB_GROUP_EXCLUSIVE_POPCOUNT(p) " +
            "sub_group_scan_exclusive_add((p) ? 1 : 0)",
    ];

    /// <summary>
    /// The definitions of the counts of the generic target: ballots with the
    /// extension, the sums without it.
    /// </summary>
    private static readonly string[] GenericMacros =
    [
        Guard,
        "#define ILGPU_SUB_GROUP_POPCOUNT(p) " +
            "((int)sub_group_ballot_bit_count(sub_group_ballot(p)))",
        "#define ILGPU_SUB_GROUP_EXCLUSIVE_POPCOUNT(p) " +
            "((int)sub_group_ballot_exclusive_scan(sub_group_ballot(p)))",
        "#else",
        .. SumMacros,
        "#endif",
    ];

    /// <summary>
    /// The SPIR-V capability of <c>sub_group_ballot</c>, <c>SubgroupBallotKHR</c>.
    /// </summary>
    private const uint SubgroupBallotKhrCapability = 4423;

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
    /// barrier count the lanes with the macros, which the source defines once: with
    /// a guard on the ballot extension in the source of the generic target, and as
    /// the sub-group sums, without any ballot, for the Intel and AMD targets.
    /// </summary>
    [Theory]
    [InlineData(Target.Intel, nameof(BallotKernels.BitCounts), 1, 2)]
    [InlineData(Target.Amd, nameof(BallotKernels.BitCounts), 1, 2)]
    [InlineData(Target.Default, nameof(BallotKernels.BitCounts), 1, 2)]
    [InlineData(Target.Intel, nameof(BallotKernels.BarrierPopCount), 1, 0)]
    [InlineData(Target.Amd, nameof(BallotKernels.BarrierPopCount), 1, 0)]
    [InlineData(Target.Default, nameof(BallotKernels.BarrierPopCount), 1, 0)]
    public void BitCounts_CountWithTheMacros(
        Target target,
        string kernel,
        int counts,
        int ranks)
    {
        var source = GenerateSource(GetKernel(kernel), target);
        AssertCounts(source, target, counts, ranks);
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
    /// The warp radix sort ranks the lanes of every 2-bit digit of its keys with
    /// the counts instead of scans of shuffles, for keys of every width: per
    /// digit, it counts three of its four values in the warp and below every
    /// lane, and the lanes of the fourth value follow from them.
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
    public void WarpRadixSort_RanksBitsWithTheMacros(
        Target target,
        int bits)
    {
        var source = GenerateSource(GetWarpRadixSortKernel(bits), target);
        AssertCounts(source, target, counts: 3 * bits / 2, ranks: 3 * bits / 2);
        Assert.DoesNotContain("shuffle_up(", source);
        // Every digit pass has two sub-group barriers of its own, between the
        // stores and the loads of the slots and after the loads, so that the next
        // pass or sort cannot overwrite a slot that a lane has not loaded yet.
        // The barriers of the counts are part of expressions.
        Assert.Equal(
            bits / 2 * 2,
            Regex.Matches(
                source,
                @"^\s*(sub_group_barrier\(CLK_LOCAL_MEM_FENCE \| " +
                @"CLK_GLOBAL_MEM_FENCE\)|__spirv_ControlBarrier\(3, 3, 0x308\));" +
                @"\s*$",
                RegexOptions.Multiline).Count);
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
    /// The source of the generic target compiles with the ballots if the device
    /// compiler defines <c>cl_khr_subgroup_ballot</c> and with the sub-group sums
    /// if it does not, modeled by requiring the macro (the build fails unless the
    /// compiler defines it) and by undefining it in a build with ocloc. (The
    /// generic target has no warp radix sorts: they need a known sub-group size.)
    /// </summary>
    [SkippableTheory]
    [InlineData(nameof(BallotKernels.BitCounts), true)]
    [InlineData(nameof(BallotKernels.BitCounts), false)]
    [InlineData(nameof(BallotKernels.BarrierPopCount), true)]
    [InlineData(nameof(BallotKernels.BarrierPopCount), false)]
    [Trait("Backend", "OpenCL")]
    public async Task GenericSource_CompilesWithAndWithoutTheExtension(
        string kernel,
        bool extension)
    {
        await SkipIfNoCompilerAsync(CompilationTarget.OpenCLIntel);

        var properties = new CompilationProperties();
        var backend = CreateBackend(Target.Default);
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

        // The generic backend compiles no SPIR-V: build the source with the
        // compiler of the Intel target
        var manager = await CompilerManagerFactory.ResolveAsync(
            CompilationTarget.OpenCLIntel);
        var result = await manager.CompileAsync(new CompileRequest
        {
            SourceCode = prefix + source.SourceCode,
            Target = CompilationTarget.OpenCLIntel,
            OutputType = OutputType.SpirV,
        }, default);

        Assert.NotNull(result);
        Assert.True(result!.Success, $"Native compilation failed: {result.StdErr}");
    }

    /// <summary>
    /// The SPIR-V of the Intel and AMD targets compiles and needs no ballot
    /// capability, whichever extension macros the offline compiler defines.
    /// </summary>
    [SkippableTheory]
    [InlineData(Target.Intel, nameof(BallotKernels.BitCounts))]
    [InlineData(Target.Intel, nameof(BallotKernels.BarrierPopCount))]
    [InlineData(Target.Intel, nameof(BallotKernels.WarpRadixSortInt16))]
    [InlineData(
        Target.Intel,
        nameof(RadixSortKernels.WarpRadixSortAscendingInt32Kernel))]
    [InlineData(Target.Intel, nameof(BallotKernels.WarpRadixSortInt64))]
    [InlineData(Target.Amd, nameof(BallotKernels.BitCounts))]
    [InlineData(Target.Amd, nameof(BallotKernels.BarrierPopCount))]
    [InlineData(Target.Amd, nameof(BallotKernels.WarpRadixSortInt16))]
    [InlineData(
        Target.Amd,
        nameof(RadixSortKernels.WarpRadixSortAscendingInt32Kernel))]
    [InlineData(Target.Amd, nameof(BallotKernels.WarpRadixSortInt64))]
    [Trait("Backend", "OpenCL")]
    public async Task SpirV_NeedsNoBallotCapability(Target target, string kernel)
    {
        await SkipIfNoCompilerAsync(
            target == Target.Intel
                ? CompilationTarget.OpenCLIntel
                : CompilationTarget.OpenCLAmd);

        var properties = new CompilationProperties();
        var backend = CreateBackend(target);
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var source = AssertionRecorder.Run(() => helper.GenerateBackendCode(
            GetKernel(kernel),
            backend,
            properties));
        var manager = await CompilerManagerFactory.ResolveAsync(
            target == Target.Intel
                ? CompilationTarget.OpenCLIntel
                : CompilationTarget.OpenCLAmd);
        var result = await backend.CompileSourceAsync(source, manager, properties);

        Assert.NotNull(result);
        Assert.True(result!.Success, $"Native compilation failed: {result.StdErr}");
        Assert.DoesNotContain(
            SubgroupBallotKhrCapability,
            GetCapabilities(Convert.FromBase64String(result.Output!)));
    }

    /// <summary>
    /// Skips the test if the compiler of the given target is not available.
    /// </summary>
    private static async Task SkipIfNoCompilerAsync(CompilationTarget target)
    {
        var manager = await CompilerManagerFactory.ResolveAsync(target);
        var capabilities = await manager.GetCapabilitiesAsync(default);
        Skip.IfNot(
            capabilities.Compilers.Any(c => c.Target == target && c.Available),
            $"Native compiler for {target} is not available");
    }

    /// <summary>
    /// Returns the capabilities that a SPIR-V module declares.
    /// </summary>
    private static List<uint> GetCapabilities(byte[] spirv)
    {
        const int HeaderWords = 5;
        const uint OpCapability = 17;
        var words = new uint[spirv.Length / 4];
        Buffer.BlockCopy(spirv, 0, words, 0, words.Length * 4);
        Assert.Equal(0x07230203u, words[0]);

        var capabilities = new List<uint>();
        for (int i = HeaderWords; i < words.Length;)
        {
            uint opCode = words[i] & 0xFFFF;
            int count = (int)(words[i] >> 16);
            Assert.True(count > 0, "invalid SPIR-V instruction");
            if (opCode == OpCapability)
                capabilities.Add(words[i + 1]);
            i += count;
        }
        return capabilities;
    }

    /// <summary>
    /// Asserts the macro definitions of the given target and the number of counts
    /// and ranks.
    /// </summary>
    private static void AssertCounts(
        string source,
        Target target,
        int counts,
        int ranks)
    {
        var macros = target == Target.Default ? GenericMacros : SumMacros;
        var lines = source.Split('\n');
        int start = Array.FindIndex(lines, line => line.TrimEnd() == macros[0]);
        Assert.True(start >= 0, $"no {macros[0]} in:\n{source}");
        for (int i = 0; i < macros.Length; ++i)
            Assert.Equal(macros[i], lines[start + i].TrimEnd());

        // The sums of the macro definitions are the only ones, and only the generic
        // source has the guard and the ballots
        Assert.Single(Regex.Matches(source, @"sub_group_reduce_add\("));
        Assert.Single(Regex.Matches(source, @"sub_group_scan_exclusive_add\("));
        Assert.Equal(
            target == Target.Default ? 1 : 0,
            Regex.Matches(source, Regex.Escape(Guard)).Count);
        Assert.Equal(
            target == Target.Default ? 2 : 0,
            Regex.Matches(source, @"sub_group_ballot\(").Count);
        if (target != Target.Default)
            Assert.DoesNotContain("cl_khr_subgroup_ballot", source);

        // The definitions name each macro twice (once in the sums only)
        int definitions = target == Target.Default ? 2 : 1;
        Assert.Equal(
            counts + definitions,
            Regex.Matches(source, Regex.Escape(Count)).Count);
        Assert.Equal(
            ranks + definitions,
            Regex.Matches(source, Regex.Escape(Rank)).Count);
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
