// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OpenCLGenericWarpCollectiveSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Backends.OpenCL;
using ILGPUC.Compilers;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using System;
using System.Reflection;
using System.Threading.Tasks;
using Regex = System.Text.RegularExpressions.Regex;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that the generic OpenCL target, whose sub-group size the driver picks,
/// generates warp and group reductions and scans with operations that have no
/// native sub-group function (products and bitwise operations) as loops over the
/// lanes of the sub-group, and that the targets with a known sub-group size keep
/// their unrolled shuffles.
/// </summary>
public sealed class OpenCLGenericWarpCollectiveSourceTests
{
    /// <summary>
    /// Kernels compiled directly via <see cref="CompilationHelper"/>. This class
    /// is intentionally outside the <c>ILGPUC.Tests.Kernels</c> namespace so
    /// <see cref="KernelRegistry"/> does not enroll it in the backend test
    /// matrix.
    /// </summary>
    private static class NonNativeKernels
    {
        public static void WarpReduceMulInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.Reduce(data[index], (a, b) => a * b);

        public static void WarpAllReduceAndUInt(
            Index1D index, ArrayView1D<uint, Stride1D.Dense> data) =>
            data[index] = Warp.AllReduce(data[index], (a, b) => a & b);

        public static void WarpAllReduceOrBool(
            Index1D index, ArrayView1D<bool, Stride1D.Dense> data) =>
            data[index] = Warp.AllReduce(data[index], (a, b) => a | b);

        public static void WarpReduceXorLong(
            Index1D index, ArrayView1D<long, Stride1D.Dense> data) =>
            data[index] = Warp.Reduce(data[index], (a, b) => a ^ b);

        public static void WarpAllReduceMulDouble(
            Index1D index, ArrayView1D<double, Stride1D.Dense> data) =>
            data[index] = Warp.AllReduce(data[index], (a, b) => a * b);

        public static void WarpInclusiveScanMulFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Warp.InclusiveScan(data[index], (a, b) => a * b);

        public static void WarpInclusiveScanXorInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.InclusiveScan(data[index], (a, b) => a ^ b);

        public static void WarpExclusiveScanMulHalf(
            Index1D index, ArrayView1D<Half, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(data[index], Half.One, (a, b) => a * b);

        public static void WarpExclusiveScanAndULong(
            Index1D index, ArrayView1D<ulong, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(
                data[index],
                ulong.MaxValue,
                (a, b) => a & b);

        public static void GroupReduceMulInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.Reduce(data[index], 1, (a, b) => a * b);

        public static void GroupAllReduceXorLong(
            Index1D index, ArrayView1D<long, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(data[index], 0L, (a, b) => a ^ b);

        public static void GroupInclusiveScanOrUInt(
            Index1D index, ArrayView1D<uint, Stride1D.Dense> data) =>
            data[index] = Group.InclusiveScan(data[index], 0u, (a, b) => a | b);

        public static void GroupExclusiveScanMulDouble(
            Index1D index, ArrayView1D<double, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(data[index], 1.0, (a, b) => a * b);

        public static void GroupExclusiveScanAndInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(data[index], -1, (a, b) => a & b);

        public static void WarpReducesInSequence(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int value = data[index];
            int product = Warp.AllReduce(value, (a, b) => a * b);
            int bits = Warp.AllReduce(value, (a, b) => a | b);
            int prefix = Warp.InclusiveScan(value, (a, b) => a ^ b);
            data[index] = product + bits + prefix;
        }
    }

    public static TheoryData<string> Kernels()
    {
        var data = new TheoryData<string>();
        foreach (var method in typeof(NonNativeKernels)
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
        var kernel = typeof(NonNativeKernels).GetMethod(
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
    /// The generic target lowers every reduction and scan without a native
    /// function to a loop, whose steps shuffle by a variable offset: a reduction
    /// shuffles down over the running lanes, which a native reduction counts, a
    /// scan shuffles up. No sub-group function is called with an operation that
    /// it does not have.
    /// </summary>
    [Theory]
    [MemberData(nameof(Kernels))]
    public void GenericTarget_LowersNonNativeOperationsToLoops(string kernelName)
    {
        var source = Generate(kernelName, "source").SourceCode;
        Assert.DoesNotMatch(@"sub_group_(reduce|scan_\w+)_(mul|and|or|xor)\(", source);

        // One loop with one shuffle by a variable offset per lowered warp
        // collective, and a lane count per lowered reduction (the kernels of groups
        // also lower the collectives that combine the warps of a group, so they
        // have at least one)
        bool reduces = kernelName.Contains("Reduce", StringComparison.Ordinal);
        bool group = kernelName.StartsWith("Group", StringComparison.Ordinal);
        bool sequence = kernelName == nameof(NonNativeKernels.WarpReducesInSequence);
        int collectives = sequence ? 3 : 1;
        int shuffles = Count(
            source,
            @"sub_group_shuffle_(down|up)\([^;]*, [a-z_]+\w*\)");
        int loops = Count(source, @"\} while \(");
        int laneCounts = Count(source, @"sub_group_reduce_add\(1\)");
        Assert.DoesNotMatch(@"sub_group_shuffle_xor\(", source);
        if (group)
        {
            Assert.True(shuffles >= 1, $"no shuffle by a variable offset in\n{source}");
            Assert.True(loops >= 1, $"no loop in\n{source}");
            Assert.True(!reduces || laneCounts >= 1, $"no lane count in\n{source}");
            return;
        }

        Assert.True(
            shuffles == collectives,
            $"{shuffles} shuffles by a variable offset, not {collectives}, in\n{source}");
        Assert.True(
            loops == collectives,
            $"{loops} loops, not {collectives}, in\n{source}");
        int reductions = sequence ? 2 : reduces ? 1 : 0;
        Assert.True(
            laneCounts == reductions,
            $"{laneCounts} lane counts, not {reductions}, in\n{source}");
    }

    /// <summary>
    /// The targets with a known sub-group size keep the unrolled shuffles.
    /// </summary>
    [Theory]
    [InlineData(nameof(NonNativeKernels.WarpReduceMulInt), "intel", 4)]
    [InlineData(nameof(NonNativeKernels.WarpReduceMulInt), "amd", 6)]
    [InlineData(nameof(NonNativeKernels.WarpInclusiveScanXorInt), "intel", 4)]
    [InlineData(nameof(NonNativeKernels.WarpInclusiveScanXorInt), "amd", 6)]
    public void KnownSubGroupSize_KeepsUnrolledShuffles(
        string kernelName,
        string target,
        int steps)
    {
        var source = Generate(kernelName, target).SourceCode;
        // A reduction has the shuffles of a full warp and of a partial warp
        int shuffles = kernelName.Contains("Reduce", StringComparison.Ordinal)
            ? 2 * steps
            : steps;
        Assert.Equal(shuffles, Count(source, @"sub_group_shuffle_(down|up)\("));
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
