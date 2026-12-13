// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OpenCLWorkGroupCollectiveSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Backends.OpenCL;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using System;
using System.Reflection;
using Regex = System.Text.RegularExpressions.Regex;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that the OpenCL backends emit the native work-group reductions and
/// scans for additions, minimums and maximums of 32- and 64-bit integers and of
/// floats, except for exclusive minimum and maximum scans of floats, keep the
/// generic lowering for other operations, types and identities, and require
/// the work-group collective functions, which OpenCL C 3.0 makes optional, of
/// every kernel that uses one.
/// </summary>
public sealed class OpenCLWorkGroupCollectiveSourceTests
{
    /// <summary>
    /// Kernels compiled directly via <see cref="CompilationHelper"/>. This class
    /// is intentionally outside the <c>ILGPUC.Tests.Kernels</c> namespace so
    /// <see cref="KernelRegistry"/> does not enroll it in the backend test
    /// matrix.
    /// </summary>
    private static class WorkGroupKernels
    {
        private static int Add(int a, int b) => a + b;

        private static int Mul(int a, int b) => a * b;

        public static void AllReduceAddInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(data[index], 0, Add);

        public static void ReduceMinUInt(
            Index1D index, ArrayView1D<uint, Stride1D.Dense> data) =>
            data[index] = Group.Reduce(data[index], uint.MaxValue, XMath.Min);

        public static void InclusiveScanMaxLong(
            Index1D index, ArrayView1D<long, Stride1D.Dense> data) =>
            data[index] = Group.InclusiveScan(data[index], long.MinValue, XMath.Max);

        public static void ExclusiveScanMinULong(
            Index1D index, ArrayView1D<ulong, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(data[index], ulong.MaxValue, XMath.Min);

        public static void ExclusiveScanAddFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(data[index], 0.0f, (a, b) => a + b);

        public static void ExclusiveScanMaxInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(data[index], int.MinValue, XMath.Max);

        public static void InclusiveScanMinFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Group.InclusiveScan(
                data[index],
                float.PositiveInfinity,
                XMath.Min);

        public static void AllReduceMaxDouble(
            Index1D index, ArrayView1D<double, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(
                data[index],
                double.NegativeInfinity,
                XMath.Max);

        public static void AllReduceAddHalf(
            Index1D index, ArrayView1D<Half, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(data[index], Half.Zero, (a, b) => a + b);

        public static void AllReduceMaxShort(
            Index1D index, ArrayView1D<short, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(data[index], short.MinValue, XMath.Max);

        // Generic lowering: no native operation
        public static void AllReduceMulInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(data[index], 1, Mul);

        // Native scans of the neutral element, which the identity is applied to
        public static void ExclusiveScanMaxIntZeroIdentity(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(data[index], 0, XMath.Max);

        public static void InclusiveScanAddIntFiveIdentity(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.InclusiveScan(data[index], 5, Add);

        public static void ExclusiveScanAddIntFiveIdentity(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(data[index], 5, Add);

        public static void InclusiveScanMinFloatOneIdentity(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Group.InclusiveScan(data[index], 1.0f, XMath.Min);

        public static void ExclusiveScanAddFloatHalfIdentity(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(data[index], 0.5f, (a, b) => a + b);

        public static void AllReduceAddIntFiveIdentity(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(data[index], 5, Add);

        public static void ReduceMinUIntFiveIdentity(
            Index1D index, ArrayView1D<uint, Stride1D.Dense> data) =>
            data[index] = Group.Reduce(data[index], 5u, XMath.Min);

        public static void AllReduceMaxFloatOneIdentity(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(data[index], 1.0f, XMath.Max);

        public static void AllReduceAddLongRuntimeIdentity(
            Index1D index, ArrayView1D<long, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(data[index], data[0], (a, b) => a + b);

        public static void InclusiveScanAddLongRuntimeIdentity(
            Index1D index, ArrayView1D<long, Stride1D.Dense> data) =>
            data[index] = Group.InclusiveScan(data[index], data[0], (a, b) => a + b);

        // Generic lowering: exclusive minimums and maximums of floats, as the
        // value that the native scan gives the first work-item is unverified
        public static void ExclusiveScanMaxFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(
                data[index],
                float.NegativeInfinity,
                XMath.Max);

        public static void ExclusiveScanMinFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(
                data[index],
                float.PositiveInfinity,
                XMath.Min);

        public static void ExclusiveScanMinDouble(
            Index1D index, ArrayView1D<double, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(
                data[index],
                double.PositiveInfinity,
                XMath.Min);

        public static void ExclusiveScanMaxHalf(
            Index1D index, ArrayView1D<Half, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(
                data[index],
                Half.NegativeInfinity,
                XMath.Max);

        public static void RadixSortInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.RadixSort<int, AscendingInt32>(data[index]);

        // Existing work-group functions: broadcast and votes
        public static void BroadcastInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.Broadcast(data[index], 3);

        public static void BarrierPopCount(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.BarrierPopCount(data[index] != 0);

        public static void BarrierOnly(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int value = data[index];
            Group.Barrier();
            data[index] = value + 1;
        }
    }

    /// <summary>
    /// The three OpenCL targets: the generic one, whose sub-group size the
    /// driver picks, and the Intel and AMD ones.
    /// </summary>
    public static TheoryData<string> Targets => new() { "source", "intel", "amd" };

    private static OpenCLBackend CreateBackend(string target) =>
        target switch
        {
            "intel" => new OpenCLIntelBackend(2, 0),
            "amd" => new OpenCLAmdBackend(2, 0, OpenCLTargets.AmdWavefrontSize),
            _ => new OpenCLBackend(2, 0),
        };

    private static MethodInfo GetKernel(string kernelName) =>
        typeof(WorkGroupKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;

    /// <summary>
    /// Generates the OpenCL C source of the given kernel for the given target.
    /// </summary>
    private static string GenerateSource(string kernelName, string target)
    {
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var properties = new CompilationProperties();
        var module = helper.CompileToModule(GetKernel(kernelName), properties);
        module = properties.OptimizationLevel.CreateTransformer().Apply(
            properties,
            helper.TypeManager,
            module);
        return CreateBackend(target)
            .GenerateCode(properties, helper.TypeManager, module)
            .SourceCode;
    }

    private static int CountGroupBarriers(string source) =>
        Regex.Matches(source, @"(?<![\w_])barrier\(CLK_LOCAL_MEM_FENCE").Count;

    [Theory]
    [MemberData(nameof(Targets))]
    public void NativeOperationsAndTypes_EmitWorkGroupFunctions(string target)
    {
        (string Kernel, string Call)[] cases =
        [
            (nameof(WorkGroupKernels.AllReduceAddInt), "work_group_reduce_add("),
            (nameof(WorkGroupKernels.ReduceMinUInt), "work_group_reduce_min((uint)("),
            (
                nameof(WorkGroupKernels.InclusiveScanMaxLong),
                "work_group_scan_inclusive_max("
            ),
            (
                nameof(WorkGroupKernels.ExclusiveScanMinULong),
                "work_group_scan_exclusive_min((ulong)("
            ),
            (
                nameof(WorkGroupKernels.ExclusiveScanAddFloat),
                "work_group_scan_exclusive_add("
            ),
            (
                nameof(WorkGroupKernels.ExclusiveScanMaxInt),
                "work_group_scan_exclusive_max("
            ),
            (
                nameof(WorkGroupKernels.InclusiveScanMinFloat),
                "work_group_scan_inclusive_min("
            ),
            (nameof(WorkGroupKernels.AllReduceMaxDouble), "work_group_reduce_max("),
            (nameof(WorkGroupKernels.AllReduceAddHalf), "work_group_reduce_add("),
            // Small integers are widened to int in the IR
            (nameof(WorkGroupKernels.AllReduceMaxShort), "work_group_reduce_max((int)"),
        ];
        foreach (var (kernel, call) in cases)
        {
            var source = GenerateSource(kernel, target);
            Assert.True(
                source.Contains(call, StringComparison.Ordinal),
                $"{kernel}: expected {call}");
            Assert.True(
                CountGroupBarriers(source) == 0,
                $"{kernel}: unexpected group barrier in\n{source}");
        }
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void OtherOperationsTypesAndIdentities_KeepTheGenericLowering(string target)
    {
        // The generic target has no warp reduction of a product (it needs the
        // warp size), so only the targets with a known sub-group size lower one
        string[] kernels =
        [
            nameof(WorkGroupKernels.ExclusiveScanMaxFloat),
            nameof(WorkGroupKernels.ExclusiveScanMinFloat),
            nameof(WorkGroupKernels.ExclusiveScanMinDouble),
            nameof(WorkGroupKernels.ExclusiveScanMaxHalf),
        ];
        if (target != "source")
            kernels = [nameof(WorkGroupKernels.AllReduceMulInt), .. kernels];
        foreach (var kernel in kernels)
        {
            var source = GenerateSource(kernel, target);
            Assert.False(
                source.Contains("work_group_reduce", StringComparison.Ordinal) ||
                source.Contains("work_group_scan", StringComparison.Ordinal),
                $"{kernel}: unexpected work-group function in\n{source}");
            Assert.True(CountGroupBarriers(source) >= 3, $"{kernel}: expected barriers");
        }
    }

    /// <summary>
    /// A native scan or reduction applies an identity that is not the neutral
    /// element of the operation once, to the result of the work-group function of
    /// the neutral element, which does not use an identity: no generic lowering,
    /// no barrier.
    /// </summary>
    [Theory]
    [MemberData(nameof(Targets))]
    public void NonNeutralScanIdentities_ApplyTheIdentityToTheNativeScan(
        string target)
    {
        // The result of the native scan, which the identity is applied to
        (string Kernel, string Call, string Applied)[] cases =
        [
            (
                nameof(WorkGroupKernels.ExclusiveScanMaxIntZeroIdentity),
                "work_group_scan_exclusive_max(",
                @"max\(\1, 0\)"
            ),
            (
                nameof(WorkGroupKernels.InclusiveScanAddIntFiveIdentity),
                "work_group_scan_inclusive_add(",
                @"\1 \+ 5"
            ),
            (
                nameof(WorkGroupKernels.ExclusiveScanAddIntFiveIdentity),
                "work_group_scan_exclusive_add(",
                @"\1 \+ 5"
            ),
            (
                nameof(WorkGroupKernels.InclusiveScanMinFloatOneIdentity),
                "work_group_scan_inclusive_min(",
                @"fmin\(\1, 1\.0f\)"
            ),
            (
                nameof(WorkGroupKernels.ExclusiveScanAddFloatHalfIdentity),
                "work_group_scan_exclusive_add(",
                @"\1 \+ 0\.5f"
            ),
            (
                nameof(WorkGroupKernels.InclusiveScanAddLongRuntimeIdentity),
                "work_group_scan_inclusive_add(",
                @"\w+ \+ \1"
            ),
            (
                nameof(WorkGroupKernels.AllReduceAddIntFiveIdentity),
                "work_group_reduce_add(",
                @"\1 \+ 5"
            ),
            (
                nameof(WorkGroupKernels.ReduceMinUIntFiveIdentity),
                "work_group_reduce_min(",
                @"min\(\(uint\)\(\1\), \(uint\)\(5\)\)"
            ),
            (
                nameof(WorkGroupKernels.AllReduceMaxFloatOneIdentity),
                "work_group_reduce_max(",
                @"fmax\(\1, 1\.0f\)"
            ),
            (
                nameof(WorkGroupKernels.AllReduceAddLongRuntimeIdentity),
                "work_group_reduce_add(",
                @"\w+ \+ \1"
            ),
        ];
        foreach (var (kernel, call, applied) in cases)
        {
            var source = GenerateSource(kernel, target);
            Assert.True(
                Regex.Matches(source, Regex.Escape(call)).Count == 1 &&
                    Regex.IsMatch(
                        source,
                        $@"(\w+) = {Regex.Escape(call)}[^;]*;\s*[^;]*{applied}"),
                $"{kernel}: expected {call} and {applied} in\n{source}");
            Assert.True(
                CountGroupBarriers(source) == 0,
                $"{kernel}: unexpected group barrier in\n{source}");
        }
    }

    /// <summary>
    /// A group radix sort ranks the elements of every 2-bit digit with a
    /// work-group exclusive scan and counts the digit values with a work-group
    /// reduction, both of a long with one 16-bit field per digit value; a
    /// barrier before the scatter of every digit but the first and one after it.
    /// </summary>
    [Theory]
    [MemberData(nameof(Targets))]
    public void GroupRadixSort_RanksWithWorkGroupScans(string target)
    {
        var source = GenerateSource(nameof(WorkGroupKernels.RadixSortInt), target);
        Assert.Equal(
            16,
            Regex.Matches(source, @"work_group_scan_exclusive_add\(").Count);
        Assert.Equal(16, Regex.Matches(source, @"work_group_reduce_add\(").Count);
        Assert.Equal(2 * 16 - 1, CountGroupBarriers(source));
        Assert.DoesNotContain("sub_group", source);
    }

    /// <summary>
    /// Every kernel that calls a work-group function requires
    /// <c>WorkGroupCollectives</c>, including the work-group broadcast and the
    /// votes of the predicate barriers; a kernel with only a barrier does not.
    /// </summary>
    [Theory]
    [InlineData(nameof(WorkGroupKernels.AllReduceAddInt), true)]
    [InlineData(nameof(WorkGroupKernels.ExclusiveScanAddFloat), true)]
    [InlineData(nameof(WorkGroupKernels.RadixSortInt), true)]
    [InlineData(nameof(WorkGroupKernels.BroadcastInt), true)]
    [InlineData(nameof(WorkGroupKernels.BarrierPopCount), true)]
    [InlineData(nameof(WorkGroupKernels.AllReduceMulInt), false)]
    [InlineData(nameof(WorkGroupKernels.BarrierOnly), false)]
    public void WorkGroupFunctions_RequireWorkGroupCollectives(
        string kernelName,
        bool required)
    {
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var (_, wrapper) = helper.GenerateLauncher(
            GetKernel(kernelName),
            BackendType.OpenCL);
        Assert.Equal(required, wrapper.Contains("WorkGroupCollectives = true"));
    }
}
