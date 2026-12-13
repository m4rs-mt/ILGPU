// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OpenCLGenericWarpRadixSortSourceTests.cs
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
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using System.Reflection;
using System.Threading.Tasks;
using Regex = System.Text.RegularExpressions.Regex;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that the generic OpenCL target, whose sub-group size the driver picks,
/// generates warp radix sorts as loops over the bits of the keys and the lanes of
/// the sub-group, and that the targets with a known sub-group size keep their
/// unrolled shuffles.
/// </summary>
public sealed class OpenCLGenericWarpRadixSortSourceTests
{
    /// <summary>
    /// Kernels compiled directly via <see cref="CompilationHelper"/>. This class
    /// is intentionally outside the <c>ILGPUC.Tests.Kernels</c> namespace so
    /// <see cref="KernelRegistry"/> does not enroll it in the backend test
    /// matrix.
    /// </summary>
    private static class RadixSortKernels
    {
        public static void WarpRadixSortAscendingInt32(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.RadixSort<int, AscendingInt32>(data[index]);

        public static void WarpRadixSortDescendingUInt32(
            Index1D index, ArrayView1D<uint, Stride1D.Dense> data) =>
            data[index] = Warp.RadixSort<uint, DescendingUInt32>(data[index]);

        public static void WarpRadixSortAscendingInt64(
            Index1D index, ArrayView1D<long, Stride1D.Dense> data) =>
            data[index] = Warp.RadixSort<long, AscendingInt64>(data[index]);

        public static void WarpRadixSortAscendingFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Warp.RadixSort<float, AscendingFloat>(data[index]);

        public static void WarpRadixSortsInSequence(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int sorted = Warp.RadixSort<int, AscendingInt32>(data[index]);
            data[index] = Warp.RadixSort<int, DescendingInt32>(sorted + 1);
        }
    }

    public static TheoryData<string> Kernels()
    {
        var data = new TheoryData<string>();
        foreach (var method in typeof(RadixSortKernels)
            .GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            data.Add(method.Name);
        }
        return data;
    }

    private static OpenCLBackend CreateBackend(string target) =>
        target switch
        {
            "intel" => new OpenCLIntelBackend(2, 0),
            "amd" => new OpenCLAmdBackend(2, 0, OpenCLTargets.AmdWavefrontSize),
            _ => new OpenCLBackend(2, 0),
        };

    /// <summary>
    /// Generates the code of the given kernel for the given OpenCL target.
    /// </summary>
    private static CodeGenerationResult Generate(string kernelName, string target)
    {
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var properties = new CompilationProperties();
        var kernel = typeof(RadixSortKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        return AssertionRecorder.Run(() =>
        {
            var module = helper.CompileToModule(kernel, properties);
            module = properties.OptimizationLevel.CreateTransformer().Apply(
                properties,
                helper.TypeManager,
                module);
            return CreateBackend(target).GenerateCode(
                properties,
                helper.TypeManager,
                module);
        });
    }

    private static int Count(string source, string pattern) =>
        Regex.Matches(source, pattern).Count;

    /// <summary>
    /// The generic target sorts in loops: per sort, it counts the running lanes
    /// with a native reduction, per bit the keys with the bit 0 below every lane
    /// and in the warp with the sub-group counts of the ballot ranks, and moves
    /// every value with shuffles from a variable lane. The macro definitions of
    /// the counts name each count twice and hold one more native reduction.
    /// </summary>
    [Theory]
    [MemberData(nameof(Kernels))]
    public void GenericTarget_LowersWarpRadixSortToLoops(string kernelName)
    {
        var source = Generate(kernelName, "source").SourceCode;
        int sorts = kernelName.Contains("Sequence", System.StringComparison.Ordinal)
            ? 2
            : 1;
        Assert.Equal(0, Count(source, @"sub_group_scan_inclusive_add\("));
        Assert.Equal(sorts + 1, Count(source, @"sub_group_reduce_add\("));
        Assert.Equal(sorts + 2, Count(source, @"ILGPU_SUB_GROUP_POPCOUNT\("));
        Assert.Equal(
            sorts + 2,
            Count(source, @"ILGPU_SUB_GROUP_EXCLUSIVE_POPCOUNT\("));
        Assert.True(
            Count(source, @"sub_group_shuffle\([^;]*, [a-z_]+\w*\)") >= 2 * sorts,
            $"no shuffle from a variable lane in\n{source}");
        Assert.Matches(@"\b(for|while|do)\b|goto ", source);
    }

    /// <summary>
    /// The targets with a known sub-group size sort without loops by 2-bit
    /// digits: they rank three values of every digit with the sub-group counts of
    /// the ballot ranks and move the values through local memory instead of
    /// shuffles.
    /// </summary>
    [Theory]
    [InlineData("intel")]
    [InlineData("amd")]
    public void KnownSubGroupSize_RanksDigitsWithBallotsThroughLocalMemory(
        string target)
    {
        var source = Generate(
            nameof(RadixSortKernels.WarpRadixSortAscendingInt32),
            target).SourceCode;
        Assert.DoesNotContain("sub_group_scan_inclusive_add(", source);
        Assert.Equal(0, Count(source, @"sub_group_shuffle\("));
        Assert.Equal(3 * 32 / 2 + 1, Count(source, @"ILGPU_SUB_GROUP_POPCOUNT\("));
        Assert.Equal(
            3 * 32 / 2 + 1,
            Count(source, @"ILGPU_SUB_GROUP_EXCLUSIVE_POPCOUNT\("));
        Assert.Matches(@"\blocal int global_\w+\[", source);
        Assert.DoesNotMatch(@"\b(for|while|do)\b|goto ", source);
    }

    /// <summary>
    /// The source of the generic target compiles with ocloc. Skipped where the
    /// OpenCL compiler is not available.
    /// </summary>
    [SkippableTheory]
    [MemberData(nameof(Kernels))]
    [Trait("Backend", "OpenCL")]
    public async Task GenericTarget_CompilesWithOcloc(string kernelName)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(BackendType.OpenCL),
            "The OpenCL compiler is not available yet");
        var source = Generate(kernelName, "source");
        var manager = await CompilerManagerFactory.ResolveAsync(
            CompilationTarget.OpenCLIntel);
        var result = await CompilationHelper.CreateBackend(BackendType.OpenCL)
            .CompileSourceAsync(source, manager, new CompilationProperties());
        Assert.NotNull(result);
        Assert.True(result.Success, result.StdErr);
    }
}
