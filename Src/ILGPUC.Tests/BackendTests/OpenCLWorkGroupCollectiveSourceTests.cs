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
using ILGPUC.Frontend;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using System;
using System.Reflection;
using Regex = System.Text.RegularExpressions.Regex;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that the OpenCL backends emit the native work-group reductions and
/// scans in explicitly grouped kernels for additions, minimums and maximums of
/// 32- and 64-bit integers and of floats, except for exclusive minimum and
/// maximum scans of floats, keep the generic lowering for other operations,
/// types and identities and in implicitly grouped kernels, whose work-items
/// beyond the extent return before the body, which lower group broadcasts and
/// votes as well, and require the work-group
/// collective functions, which OpenCL C 3.0 makes optional, of every kernel
/// whose generated code uses one.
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

        private static int GetIndex(KernelIndex index) =>
            (int)index.GridIndex * Group.Dimension + index.GroupIndex;

        // Explicitly grouped kernels: every work-item of a work-group reaches
        // the collectives, so the native work-group functions apply
        public static void AllReduceAddInt(
            KernelIndex index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.AllReduce(data[i], 0, Add);
        }

        public static void ReduceMinUInt(
            KernelIndex index, ArrayView1D<uint, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.Reduce(data[i], uint.MaxValue, XMath.Min);
        }

        public static void InclusiveScanMaxLong(
            KernelIndex index, ArrayView1D<long, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.InclusiveScan(data[i], long.MinValue, XMath.Max);
        }

        public static void ExclusiveScanMinULong(
            KernelIndex index, ArrayView1D<ulong, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.ExclusiveScan(data[i], ulong.MaxValue, XMath.Min);
        }

        public static void ExclusiveScanAddFloat(
            KernelIndex index, ArrayView1D<float, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.ExclusiveScan(data[i], 0.0f, (a, b) => a + b);
        }

        public static void ExclusiveScanMaxInt(
            KernelIndex index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.ExclusiveScan(data[i], int.MinValue, XMath.Max);
        }

        public static void InclusiveScanMinFloat(
            KernelIndex index, ArrayView1D<float, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.InclusiveScan(
                data[i],
                float.PositiveInfinity,
                XMath.Min);
        }

        public static void AllReduceMaxDouble(
            KernelIndex index, ArrayView1D<double, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.AllReduce(
                data[i],
                double.NegativeInfinity,
                XMath.Max);
        }

        public static void AllReduceAddHalf(
            KernelIndex index, ArrayView1D<Half, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.AllReduce(data[i], Half.Zero, (a, b) => a + b);
        }

        public static void AllReduceMaxShort(
            KernelIndex index, ArrayView1D<short, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.AllReduce(data[i], short.MinValue, XMath.Max);
        }

        // Generic lowering: no native operation
        public static void AllReduceMulInt(
            KernelIndex index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.AllReduce(data[i], 1, Mul);
        }

        // Native scans of the neutral element, which the identity is applied to
        public static void ExclusiveScanMaxIntZeroIdentity(
            KernelIndex index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.ExclusiveScan(data[i], 0, XMath.Max);
        }

        public static void InclusiveScanAddIntFiveIdentity(
            KernelIndex index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.InclusiveScan(data[i], 5, Add);
        }

        public static void ExclusiveScanAddIntFiveIdentity(
            KernelIndex index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.ExclusiveScan(data[i], 5, Add);
        }

        public static void InclusiveScanMinFloatOneIdentity(
            KernelIndex index, ArrayView1D<float, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.InclusiveScan(data[i], 1.0f, XMath.Min);
        }

        public static void ExclusiveScanAddFloatHalfIdentity(
            KernelIndex index, ArrayView1D<float, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.ExclusiveScan(data[i], 0.5f, (a, b) => a + b);
        }

        public static void AllReduceAddIntFiveIdentity(
            KernelIndex index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.AllReduce(data[i], 5, Add);
        }

        public static void ReduceMinUIntFiveIdentity(
            KernelIndex index, ArrayView1D<uint, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.Reduce(data[i], 5u, XMath.Min);
        }

        public static void AllReduceMaxFloatOneIdentity(
            KernelIndex index, ArrayView1D<float, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.AllReduce(data[i], 1.0f, XMath.Max);
        }

        public static void AllReduceAddLongRuntimeIdentity(
            KernelIndex index, ArrayView1D<long, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.AllReduce(data[i], data[0], (a, b) => a + b);
        }

        public static void InclusiveScanAddLongRuntimeIdentity(
            KernelIndex index, ArrayView1D<long, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.InclusiveScan(data[i], data[0], (a, b) => a + b);
        }

        // Generic lowering: exclusive minimums and maximums of floats, as the
        // value that the native scan gives the first work-item is unverified
        public static void ExclusiveScanMaxFloat(
            KernelIndex index, ArrayView1D<float, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.ExclusiveScan(
                data[i],
                float.NegativeInfinity,
                XMath.Max);
        }

        public static void ExclusiveScanMinFloat(
            KernelIndex index, ArrayView1D<float, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.ExclusiveScan(
                data[i],
                float.PositiveInfinity,
                XMath.Min);
        }

        public static void ExclusiveScanMinDouble(
            KernelIndex index, ArrayView1D<double, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.ExclusiveScan(
                data[i],
                double.PositiveInfinity,
                XMath.Min);
        }

        public static void ExclusiveScanMaxHalf(
            KernelIndex index, ArrayView1D<Half, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.ExclusiveScan(
                data[i],
                Half.NegativeInfinity,
                XMath.Max);
        }

        public static void RadixSortInt(
            KernelIndex index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.RadixSort<int, AscendingInt32>(data[i]);
        }

        // Implicitly grouped kernels: the work-items beyond the extent of a
        // partial last work-group return before the body and reach no
        // collective, so the generic lowering applies
        public static void ImplicitAllReduceAddInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(data[index], 0, Add);

        public static void ImplicitReduceMinUInt(
            Index1D index, ArrayView1D<uint, Stride1D.Dense> data) =>
            data[index] = Group.Reduce(data[index], uint.MaxValue, XMath.Min);

        public static void ImplicitInclusiveScanMaxLong(
            Index1D index, ArrayView1D<long, Stride1D.Dense> data) =>
            data[index] = Group.InclusiveScan(data[index], long.MinValue, XMath.Max);

        public static void ImplicitExclusiveScanAddFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(data[index], 0.0f, (a, b) => a + b);

        public static void ImplicitRadixSortInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.RadixSort<int, AscendingInt32>(data[index]);

        // Work-group broadcast and votes, in implicitly and explicitly grouped
        // kernels: only the explicitly grouped ones use the work-group functions
        public static void BroadcastInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.Broadcast(data[index], 3);

        public static void BarrierPopCount(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.BarrierPopCount(data[index] != 0);

        public static void BarrierAnd(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.BarrierAnd(data[index] != 0) ? 1 : 0;

        public static void BarrierOr(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.BarrierOr(data[index] != 0) ? 1 : 0;

        public static void GroupedBroadcastInt(
            KernelIndex index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.Broadcast(data[i], 3);
        }

        public static void GroupedBarrierPopCount(
            KernelIndex index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.BarrierPopCount(data[i] != 0);
        }

        public static void GroupedBarrierOr(
            KernelIndex index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.BarrierOr(data[i] != 0) ? 1 : 0;
        }

        public static void GroupedBarrierAnd(
            KernelIndex index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.BarrierAnd(data[i] != 0) ? 1 : 0;
        }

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
    /// Generates the code of the given kernel for the given target.
    /// </summary>
    private static CodeGenerationResult Generate(string kernelName, string target)
    {
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var properties = new CompilationProperties();
        var module = helper.CompileToModule(GetKernel(kernelName), properties);
        module = properties.OptimizationLevel.CreateTransformer().Apply(
            properties,
            helper.TypeManager,
            module);
        return CreateBackend(target)
            .GenerateCode(properties, helper.TypeManager, module);
    }

    /// <summary>
    /// Generates the OpenCL C source of the given kernel for the given target.
    /// </summary>
    private static string GenerateSource(string kernelName, string target) =>
        Generate(kernelName, target).SourceCode;

    /// <summary>
    /// The work-group functions, which OpenCL C 3.0 makes optional: broadcasts,
    /// votes, reductions and scans.
    /// </summary>
    private static Regex WorkGroupFunctionRegex() =>
        new(@"\bwork_group_(broadcast|all|any|reduce_\w+|scan_\w+)\s*\(");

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

            // Without the init of the slots, as every work-item of an explicitly
            // grouped kernel reaches the collective
            Assert.True(CountGroupBarriers(source) >= 2, $"{kernel}: expected barriers");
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
    /// barrier before the scatter of every digit, as the work-group functions
    /// order no local memory, and one after it.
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
        Assert.Equal(2 * 16, CountGroupBarriers(source));
        Assert.DoesNotContain("sub_group", source);
    }

    /// <summary>
    /// A group reduction, scan or radix sort of an implicitly grouped kernel
    /// keeps the generic lowering, with the init of the per-warp slots of the
    /// warps that return before the collective: the work-group functions must be
    /// reached by every work-item of the work-group, and the work-items of a
    /// partial last work-group beyond the extent return before the body.
    /// </summary>
    [Theory]
    [MemberData(nameof(Targets))]
    public void ImplicitlyGroupedKernels_KeepTheGenericLowering(string target)
    {
        string[] kernels =
        [
            nameof(WorkGroupKernels.ImplicitAllReduceAddInt),
            nameof(WorkGroupKernels.ImplicitReduceMinUInt),
            nameof(WorkGroupKernels.ImplicitInclusiveScanMaxLong),
            nameof(WorkGroupKernels.ImplicitExclusiveScanAddFloat),
            nameof(WorkGroupKernels.ImplicitRadixSortInt),
        ];
        foreach (var kernel in kernels)
        {
            var source = GenerateSource(kernel, target);
            Assert.True(
                !source.Contains("work_group_", StringComparison.Ordinal),
                $"{kernel}: unexpected work-group function in\n{source}");
            Assert.True(
                source.Contains("sub_group_", StringComparison.Ordinal),
                $"{kernel}: expected sub-group functions in\n{source}");
            Assert.True(CountGroupBarriers(source) >= 3, $"{kernel}: expected barriers");
        }
    }

    /// <summary>
    /// A group broadcast and the votes of the group predicate barriers of an
    /// implicitly grouped kernel are lowered as well, as the work-items beyond
    /// the extent return before the body and every work-item of the work-group
    /// must reach a work-group function: the broadcast exchanges its value
    /// through local memory, and the votes reduce with sub-group functions and
    /// barriers. The same operations of explicitly grouped kernels stay native.
    /// </summary>
    [Theory]
    [MemberData(nameof(Targets))]
    public void ImplicitlyGroupedKernels_LowerBroadcastsAndVotes(string target)
    {
        // The native vote synchronizes the group before it combines the
        // predicate
        const string VoteBarrier =
            "(barrier(CLK_LOCAL_MEM_FENCE | CLK_GLOBAL_MEM_FENCE), ";
        (string Implicit, string Grouped, string Call)[] cases =
        [
            (
                nameof(WorkGroupKernels.BroadcastInt),
                nameof(WorkGroupKernels.GroupedBroadcastInt),
                "work_group_broadcast("
            ),
            (
                nameof(WorkGroupKernels.BarrierPopCount),
                nameof(WorkGroupKernels.GroupedBarrierPopCount),
                VoteBarrier + "work_group_reduce_add(("
            ),
            (
                nameof(WorkGroupKernels.BarrierAnd),
                nameof(WorkGroupKernels.GroupedBarrierAnd),
                VoteBarrier + "(work_group_all("
            ),
            (
                nameof(WorkGroupKernels.BarrierOr),
                nameof(WorkGroupKernels.GroupedBarrierOr),
                VoteBarrier + "(work_group_any("
            ),
        ];
        foreach (var (implicitKernel, groupedKernel, call) in cases)
        {
            var implicitSource = GenerateSource(implicitKernel, target);
            Assert.True(
                !implicitSource.Contains("work_group_", StringComparison.Ordinal),
                $"{implicitKernel}: unexpected work-group function in\n" +
                implicitSource);
            Assert.True(
                CountGroupBarriers(implicitSource) >= 2,
                $"{implicitKernel}: expected barriers in\n{implicitSource}");
            Assert.Contains(call, GenerateSource(groupedKernel, target));
        }
    }

    /// <summary>
    /// The same collectives of explicitly grouped kernels are the native
    /// work-group functions, without a group barrier, and the radix sort ranks
    /// with work-group scans (see <see cref="GroupRadixSort_RanksWithWorkGroupScans"/>).
    /// </summary>
    [Theory]
    [MemberData(nameof(Targets))]
    public void ExplicitlyGroupedKernels_EmitWorkGroupFunctions(string target)
    {
        (string Implicit, string Grouped, string Call)[] cases =
        [
            (
                nameof(WorkGroupKernels.ImplicitAllReduceAddInt),
                nameof(WorkGroupKernels.AllReduceAddInt),
                "work_group_reduce_add("
            ),
            (
                nameof(WorkGroupKernels.ImplicitReduceMinUInt),
                nameof(WorkGroupKernels.ReduceMinUInt),
                "work_group_reduce_min((uint)("
            ),
            (
                nameof(WorkGroupKernels.ImplicitInclusiveScanMaxLong),
                nameof(WorkGroupKernels.InclusiveScanMaxLong),
                "work_group_scan_inclusive_max("
            ),
            (
                nameof(WorkGroupKernels.ImplicitExclusiveScanAddFloat),
                nameof(WorkGroupKernels.ExclusiveScanAddFloat),
                "work_group_scan_exclusive_add("
            ),
        ];
        foreach (var (implicitKernel, groupedKernel, call) in cases)
        {
            var implicitSource = GenerateSource(implicitKernel, target);
            var groupedSource = GenerateSource(groupedKernel, target);
            Assert.DoesNotContain(call, implicitSource);
            Assert.Contains(call, groupedSource);
            Assert.Equal(0, CountGroupBarriers(groupedSource));
        }
    }

    /// <summary>
    /// The generated code of a kernel tells whether it uses work-group
    /// functions: the native reductions and scans, the work-group broadcast and
    /// the votes of the predicate barriers of explicitly grouped kernels. The
    /// same collectives of implicitly grouped kernels, a reduction without a
    /// native operation and a kernel with only a barrier use none.
    /// </summary>
    [Theory]
    [InlineData(nameof(WorkGroupKernels.AllReduceAddInt), true)]
    [InlineData(nameof(WorkGroupKernels.ExclusiveScanAddFloat), true)]
    [InlineData(nameof(WorkGroupKernels.RadixSortInt), true)]
    [InlineData(nameof(WorkGroupKernels.GroupedBroadcastInt), true)]
    [InlineData(nameof(WorkGroupKernels.GroupedBarrierPopCount), true)]
    [InlineData(nameof(WorkGroupKernels.GroupedBarrierAnd), true)]
    [InlineData(nameof(WorkGroupKernels.GroupedBarrierOr), true)]
    [InlineData(nameof(WorkGroupKernels.BroadcastInt), false)]
    [InlineData(nameof(WorkGroupKernels.BarrierPopCount), false)]
    [InlineData(nameof(WorkGroupKernels.BarrierAnd), false)]
    [InlineData(nameof(WorkGroupKernels.BarrierOr), false)]
    [InlineData(nameof(WorkGroupKernels.ImplicitAllReduceAddInt), false)]
    [InlineData(nameof(WorkGroupKernels.ImplicitReduceMinUInt), false)]
    [InlineData(nameof(WorkGroupKernels.ImplicitInclusiveScanMaxLong), false)]
    [InlineData(nameof(WorkGroupKernels.ImplicitExclusiveScanAddFloat), false)]
    [InlineData(nameof(WorkGroupKernels.ImplicitRadixSortInt), false)]
    [InlineData(nameof(WorkGroupKernels.AllReduceMulInt), false)]
    [InlineData(nameof(WorkGroupKernels.BarrierOnly), false)]
    public void GeneratedCode_NamesItsWorkGroupFunctions(
        string kernelName,
        bool expected)
    {
        foreach (var target in new[] { "source", "intel", "amd" })
        {
            if (target == "source" &&
                kernelName == nameof(WorkGroupKernels.AllReduceMulInt))
            {
                // No warp reduction of a product without the warp size
                continue;
            }
            var compiled = Generate(kernelName, target);
            Assert.True(
                expected == compiled.UsesNativeGroupCollectives,
                $"{target} {kernelName}: {compiled.UsesNativeGroupCollectives}");
            Assert.Equal(
                expected,
                WorkGroupFunctionRegex().IsMatch(compiled.SourceCode));
        }
    }

    /// <summary>
    /// Every kernel whose generated code calls a work-group function requires
    /// <c>WorkGroupCollectives</c>, including the work-group broadcast and the
    /// votes of the predicate barriers of explicitly grouped kernels; implicitly
    /// grouped kernels with group collectives and a kernel with only a barrier
    /// do not.
    /// </summary>
    [Theory]
    [InlineData(nameof(WorkGroupKernels.AllReduceAddInt), true)]
    [InlineData(nameof(WorkGroupKernels.ExclusiveScanAddFloat), true)]
    [InlineData(nameof(WorkGroupKernels.RadixSortInt), true)]
    [InlineData(nameof(WorkGroupKernels.GroupedBroadcastInt), true)]
    [InlineData(nameof(WorkGroupKernels.GroupedBarrierPopCount), true)]
    [InlineData(nameof(WorkGroupKernels.BroadcastInt), false)]
    [InlineData(nameof(WorkGroupKernels.BarrierPopCount), false)]
    [InlineData(nameof(WorkGroupKernels.ImplicitAllReduceAddInt), false)]
    [InlineData(nameof(WorkGroupKernels.ImplicitExclusiveScanAddFloat), false)]
    [InlineData(nameof(WorkGroupKernels.ImplicitRadixSortInt), false)]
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

    /// <summary>
    /// The check of every registered kernel. xUnit runs the cases of a class one
    /// after another, so the cases are split among shards that run in parallel.
    /// </summary>
    public abstract class EveryKernelTests
    {
        /// <summary>
        /// The code generator marks exactly the kernels whose generated source calls
        /// a work-group function, for every registered kernel and every OpenCL
        /// target.
        /// </summary>
        [SkippableTheory]
        [ShardedMemberData(
            nameof(KernelRegistry.AllKernelNames),
            MemberType = typeof(KernelRegistry))]
        public void UsesNativeGroupCollectives_MatchesTheWorkGroupFunctionsOfEveryKernel(
            string kernelName)
        {
            var unsupported = BackendCapabilities.GetUnsupported(
                BackendType.OpenCL,
                KernelRegistry.GetRequiredCapabilities(kernelName));
            Skip.If(
                unsupported != BackendCapability.None,
                $"OpenCL does not support: {unsupported}");

            var kernel = KernelRegistry.Resolve(kernelName);
            var properties = new CompilationProperties();
            using var helper = new CompilationHelper(BackendType.OpenCL);
            foreach (var target in new[] { "source", "intel", "amd" })
            {
                CodeGenerationResult compiled;
                try
                {
                    compiled = AssertionRecorder.Run(() =>
                    {
                        var module = helper.CompileToModule(
                            kernel,
                            properties,
                            BackendType.OpenCL,
                            null,
                            out var failedMethods);
                        var optimized = properties.OptimizationLevel.CreateTransformer()
                            .Apply(properties, helper.TypeManager, module);
                        FailedMethodVerifier.Verify(optimized, failedMethods);
                        return CreateBackend(target).GenerateCode(
                            properties,
                            helper.TypeManager,
                            optimized);
                    });
                }
                catch (NotSupportedException) when (target == "source")
                {
                    // Without a warp size, warp radix sorts and warp reductions of
                    // other operations than addition, minimum and maximum are not
                    // lowered yet
                    continue;
                }
                Assert.True(
                    compiled.UsesNativeGroupCollectives ==
                        WorkGroupFunctionRegex().IsMatch(compiled.SourceCode),
                    $"{target}: {compiled.UsesNativeGroupCollectives}, source:" +
                    $"{Environment.NewLine}{compiled.SourceCode}");
            }
        }
    }

    private const int NumShards = 8;

    /// <summary>Shard 0 of the cases of every registered kernel.</summary>
    [TestShard(0, NumShards)]
    public sealed class Shard00 : EveryKernelTests { }

    /// <summary>Shard 1 of the cases of every registered kernel.</summary>
    [TestShard(1, NumShards)]
    public sealed class Shard01 : EveryKernelTests { }

    /// <summary>Shard 2 of the cases of every registered kernel.</summary>
    [TestShard(2, NumShards)]
    public sealed class Shard02 : EveryKernelTests { }

    /// <summary>Shard 3 of the cases of every registered kernel.</summary>
    [TestShard(3, NumShards)]
    public sealed class Shard03 : EveryKernelTests { }

    /// <summary>Shard 4 of the cases of every registered kernel.</summary>
    [TestShard(4, NumShards)]
    public sealed class Shard04 : EveryKernelTests { }

    /// <summary>Shard 5 of the cases of every registered kernel.</summary>
    [TestShard(5, NumShards)]
    public sealed class Shard05 : EveryKernelTests { }

    /// <summary>Shard 6 of the cases of every registered kernel.</summary>
    [TestShard(6, NumShards)]
    public sealed class Shard06 : EveryKernelTests { }

    /// <summary>Shard 7 of the cases of every registered kernel.</summary>
    [TestShard(7, NumShards)]
    public sealed class Shard07 : EveryKernelTests { }
}
