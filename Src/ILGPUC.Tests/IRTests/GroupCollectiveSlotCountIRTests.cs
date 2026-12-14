// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupCollectiveSlotCountIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using ILGPU.Runtime.Cuda;
using ILGPU.Runtime.Metal;
using ILGPU.Runtime.OpenCL;
using ILGPU.Runtime.ROCm;
using ILGPUC.Backends;
using ILGPUC.Backends.OpenCL;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Tests that <see cref="LowerGroupCollectives"/> computes the right results for
/// groups with more warps than a warp has lanes, such as 1024 threads in warps
/// of 8 or 16 lanes on OpenCL devices, and for groups of one GPU warp. No local
/// device runs such groups, so the tests run the lowered IR of every thread of a
/// group on a small simulator of lockstep warps and group barriers, which also
/// fails on shared memory accesses out of bounds, on races between warps and on
/// branches that split a warp. For targets whose warp lanes do not run in
/// lockstep (<see cref="ArchitectureSpecification.LockstepWarps"/>), such as GPU
/// warps, it also fails on races between the lanes of a warp. The native group
/// reductions and scans of OpenCL synchronize the warps but order no shared
/// memory, as the OpenCL C specification gives the work-group functions no
/// memory ordering.
/// </summary>
public abstract class GroupCollectiveSlotCountIRTests
{
    /// <summary>
    /// Methods compiled directly via <see cref="CompilationHelper"/>. This class
    /// is intentionally outside the <c>ILGPUC.Tests.Kernels</c> namespace so
    /// <see cref="KernelRegistry"/> does not enroll it in the backend test
    /// matrix.
    /// </summary>
    private static class SlotCountKernels
    {
        private static int Add(int first, int second) => first + second;

        public static int GroupReduceAdd(int value) =>
            Group.Reduce(value, 0, Add);

        public static int GroupAllReduceAdd(int value) =>
            Group.AllReduce(value, 0, Add);

        public static int GroupAllReduceMin(int value) =>
            Group.AllReduce(value, int.MaxValue, XMath.Min);

        public static int GroupInclusiveScanAdd(int value) =>
            Group.InclusiveScan(value, 0, Add);

        public static int GroupExclusiveScanAdd(int value) =>
            Group.ExclusiveScan(value, 0, Add);

        public static int GroupExclusiveScanMax(int value) =>
            Group.ExclusiveScan(value, int.MinValue, XMath.Max);

        // Identities that are not the neutral element of the operation
        public static int GroupInclusiveScanAddFive(int value) =>
            Group.InclusiveScan(value, 5, Add);

        public static int GroupExclusiveScanAddFive(int value) =>
            Group.ExclusiveScan(value, 5, Add);

        public static int GroupExclusiveScanMaxZero(int value) =>
            Group.ExclusiveScan(value, 0, XMath.Max);

        public static int GroupInclusiveScanMaxThirty(int value) =>
            Group.InclusiveScan(value, 30, XMath.Max);

        public static int GroupReduceAddFive(int value) =>
            Group.Reduce(value, 5, Add);

        public static int GroupAllReduceAddFive(int value) =>
            Group.AllReduce(value, 5, Add);

        public static int GroupAllReduceMaxHundred(int value) =>
            Group.AllReduce(value, 100, XMath.Max);

        public static int GroupRadixSort(int value) =>
            Group.RadixSort<int, AscendingInt32>(value);

        public static int GroupBarrierPopCount(int value) =>
            Group.BarrierPopCount(value % 3 == 0);

        public static bool GroupBarrierAnd(int value) =>
            Group.BarrierAnd(value != 7);

        public static int GroupBroadcast(int value, int origin) =>
            Group.Broadcast(value, origin);

        private static float AddFloat(float first, float second) => first + second;

        private static long AddLong(long first, long second) => first + second;

        public static float GroupAllReduceAddFloat(float value) =>
            Group.AllReduce(value, 0.0f, AddFloat);

        public static float GroupExclusiveScanMaxFloat(float value) =>
            Group.ExclusiveScan(value, float.MinValue, XMath.Max);

        public static long GroupInclusiveScanAddLong(long value) =>
            Group.InclusiveScan(value, 0L, AddLong);

        public static long GroupAllReduceMinLong(long value) =>
            Group.AllReduce(value, long.MaxValue, XMath.Min);
    }

    /// <summary>
    /// The element type of a kernel, whose values the simulator holds as 64-bit
    /// integers: the integer itself, or the bits of a floating-point value.
    /// </summary>
    private enum ElementKind { Int32, Int64, Float32 }

    private static ElementKind GetElementKind(string kernelName) =>
        kernelName switch
        {
            nameof(SlotCountKernels.GroupAllReduceAddFloat) or
            nameof(SlotCountKernels.GroupExclusiveScanMaxFloat) =>
                ElementKind.Float32,
            nameof(SlotCountKernels.GroupInclusiveScanAddLong) or
            nameof(SlotCountKernels.GroupAllReduceMinLong) =>
                ElementKind.Int64,
            _ => ElementKind.Int32,
        };

    private static long FromFloat(float value) =>
        BitConverter.SingleToInt32Bits(value);

    private static float ToFloat(long value) =>
        BitConverter.Int32BitsToSingle((int)value);

    /// <summary>
    /// A target to lower for: the warp size of the specification (null if
    /// unknown at compile time), the largest group, the warp size of the
    /// simulated device, whether the warp dimension of a short last warp is its
    /// number of lanes, as the sub-group size of OpenCL is, whether the target
    /// has the native group reductions and scans of OpenCL C 2.0, which
    /// explicitly grouped launches use, the accelerator type of the collectives
    /// that every backend lowers, and the group sizes to simulate, if not the
    /// default ones.
    /// </summary>
    public sealed record Target(
        string Name,
        int? WarpSize,
        int MaxNumThreadsPerGroup,
        int DeviceWarpSize,
        bool ShortLastWarpDimension = false,
        bool NativeGroupCollectives = false,
        AcceleratorType AcceleratorType = AcceleratorType.CPU,
        int[]? GroupSizes = null);

    private static readonly Target[] Targets =
    [
        // OpenCL devices with sub-groups of 4 and 8 lanes: 64 and 128 warps
        new("Warps4Max256", 4, 256, 4),
        new("Warps8Max1024", 8, 1024, 8),
        // The sub-group size the OpenCL backends assume for Intel GPUs
        new("Warps16Max1024", 16, 1024, 16),
        // CUDA and Metal: as many warps as lanes
        new("Warps32Max1024", 32, 1024, 32),
        // The CPU: every group is one warp
        new("SingleWarp8", 8, 8, 8),
        // 255 lanes is the widest warp whose counts fit a byte, and 256 lanes is
        // the first warp that needs the 16-bit fields of a long
        new("SingleWarp255", 255, 255, 255),
        new("SingleWarp256", 256, 256, 256),
        // Groups of one GPU warp, whose lanes do not run in lockstep: CUDA, and
        // ROCm with wavefronts of 64 and 32 lanes
        new(
            "Cuda32Single", 32, 32, 32,
            AcceleratorType: AcceleratorType.Cuda,
            GroupSizes: [1, 5, 31, 32]),
        new(
            "Rocm64Single", 64, 64, 64,
            AcceleratorType: AcceleratorType.ROCm,
            GroupSizes: [1, 5, 32, 63, 64]),
        new(
            "Rocm32Single", 32, 32, 32,
            AcceleratorType: AcceleratorType.ROCm,
            GroupSizes: [1, 5, 31, 32]),
        // Groups of one sub-group of the Intel and AMD OpenCL targets
        new(
            "Intel16Single", 16, 16, 16,
            AcceleratorType: AcceleratorType.OpenCL,
            GroupSizes: [1, 5, 15, 16]),
        new(
            "Amd64Single", 64, 64, 64,
            AcceleratorType: AcceleratorType.OpenCL,
            GroupSizes: [1, 5, 32, 63, 64]),
        // A sub-group size unknown at compile time, which the driver picks
        new("UnknownMax512Device8", null, 512, 8),
        new("UnknownMax512Device16", null, 512, 16),
        new("UnknownMax512Device32", null, 512, 32),
        // The generic OpenCL target on devices with sub-groups of 8 to 64 lanes,
        // and of a size that is no power of two
        new("UnknownMax1024Device8", null, 1024, 8, true),
        new("UnknownMax512Device12", null, 512, 12, true),
        new("UnknownMax1024Device16", null, 1024, 16, true),
        new("UnknownMax1024Device32", null, 1024, 32, true),
        new("UnknownMax1024Device64", null, 1024, 64, true),
        // Warps of more lanes than a byte counts: a CPU with 512 SIMD lanes,
        // whose groups are one warp, and an OpenCL device whose sub-group is
        // the whole X dimension of a work-group, of a size unknown at compile
        // time
        new("SingleWarp512", 512, 512, 512),
        // A known warp of more lanes than a byte counts in a group of several
        // warps, whose counts are split into ints after the cross-warp scan
        new("Warps512Max1024", 512, 1024, 512),
        new("UnknownMax1024Device512", null, 1024, 512, true),
        // OpenCL C 2.0 with the native work-group reductions and scans
        new("NativeUnknownMax512Device16", null, 512, 16, true, true),
        new("NativeWarps16Max1024", 16, 1024, 16, false, true),
    ];

    public static TheoryData<string, string> Cases()
    {
        var kernels = typeof(SlotCountKernels)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Select(method => method.Name);
        var data = new TheoryData<string, string>();
        foreach (var kernel in kernels)
        {
            foreach (var target in Targets)
            {
                // Group broadcasts are lowered on CUDA, ROCm and Metal only, whose
                // warps have the same warp dimension
                if (kernel == nameof(SlotCountKernels.GroupBroadcast) &&
                    target.ShortLastWarpDimension)
                {
                    continue;
                }

                // Group-level predicate barriers and broadcasts are lowered on
                // Metal only, which has no native group reductions
                if (target.NativeGroupCollectives &&
                    kernel is nameof(SlotCountKernels.GroupBarrierPopCount) or
                        nameof(SlotCountKernels.GroupBarrierAnd) or
                        nameof(SlotCountKernels.GroupBroadcast))
                {
                    continue;
                }
                data.Add(kernel, target.Name);
            }
        }
        return data;
    }

    /// <summary>
    /// Returns the input of a thread: distinct small values, some negative.
    /// </summary>
    private static int GetInput(int thread) => (thread * 37 + 11) % 101 - 50;

    /// <summary>
    /// Returns an integer input in the representation of the simulator, as
    /// <see cref="GetInputs"/> does for the inputs of a group.
    /// </summary>
    private static long ToElement(string kernelName, int value) =>
        GetElementKind(kernelName) switch
        {
            ElementKind.Float32 => FromFloat(value / 2.0f),
            ElementKind.Int64 => value * 3_000_000_011L,
            _ => value,
        };

    /// <summary>
    /// Returns the inputs of a group in the representation of the simulator:
    /// floats are halves of small integers, whose sums are exact in any order,
    /// and longs exceed the 32-bit range.
    /// </summary>
    private static long[] GetInputs(string kernelName, int groupSize)
    {
        var inputs = Enumerable.Range(0, groupSize).Select(GetInput);
        return GetElementKind(kernelName) switch
        {
            ElementKind.Float32 => [.. inputs.Select(i => FromFloat(i / 2.0f))],
            ElementKind.Int64 => [.. inputs.Select(i => i * 3_000_000_011L)],
            _ => [.. inputs.Select(i => (long)i)],
        };
    }

    /// <summary>
    /// Returns the group sizes to simulate: full and partial last warps, the
    /// largest group, and a single warp.
    /// </summary>
    private static int[] GetGroupSizes(string kernelName, Target target)
    {
        if (target.GroupSizes is not null)
            return target.GroupSizes;
        int max = target.MaxNumThreadsPerGroup;
        int warp = target.DeviceWarpSize;

        // A radix sort runs a scan for every bit, so it simulates fewer sizes. It
        // still simulates a partial and a single-lane warp, which are the only
        // partial groups of a target whose largest group is one warp.
        int[] sizes = kernelName == nameof(SlotCountKernels.GroupRadixSort)
            ? [max, max - warp - 1, 2 * warp + 1, warp - 1, 1]
            : [max, max - 1, max - warp - 1, max / 2 + 3, 2 * warp + 1, warp, 1];
        return sizes
            .Where(size => size > 0 && size <= max)
            .Distinct()
            .ToArray();
    }

    /// <summary>
    /// Returns the expected result of every thread of a group, or null for a
    /// thread whose result is undefined.
    /// </summary>
    private static long?[] GetExpected(string kernelName, long[] inputs, int origin)
    {
        int n = inputs.Length;
        var result = new long?[n];
        switch (kernelName)
        {
            case nameof(SlotCountKernels.GroupReduceAdd):
                result[0] = inputs.Sum();
                break;
            case nameof(SlotCountKernels.GroupAllReduceAdd):
                Array.Fill(result, inputs.Sum());
                break;
            case nameof(SlotCountKernels.GroupAllReduceMin):
                Array.Fill(result, inputs.Min());
                break;
            case nameof(SlotCountKernels.GroupInclusiveScanAdd):
                for (int i = 0; i < n; ++i)
                    result[i] = (i > 0 ? result[i - 1] : 0) + inputs[i];
                break;
            case nameof(SlotCountKernels.GroupExclusiveScanAdd):
                for (int i = 0; i < n; ++i)
                    result[i] = i > 0 ? result[i - 1] + inputs[i - 1] : 0;
                break;
            case nameof(SlotCountKernels.GroupExclusiveScanMax):
                for (int i = 0, max = int.MinValue; i < n; ++i)
                {
                    result[i] = max;
                    max = Math.Max(max, (int)inputs[i]);
                }
                break;
            // A scan applies its identity exactly once: it starts from it
            case nameof(SlotCountKernels.GroupInclusiveScanAddFive):
                long inclusiveSum = 5;
                for (int i = 0; i < n; ++i)
                    result[i] = inclusiveSum += inputs[i];
                break;
            case nameof(SlotCountKernels.GroupExclusiveScanAddFive):
                long exclusiveSum = 5;
                for (int i = 0; i < n; exclusiveSum += inputs[i++])
                    result[i] = exclusiveSum;
                break;
            case nameof(SlotCountKernels.GroupExclusiveScanMaxZero):
                long runningMax = 0;
                for (int i = 0; i < n; ++i)
                {
                    result[i] = runningMax;
                    runningMax = Math.Max(runningMax, inputs[i]);
                }
                break;
            case nameof(SlotCountKernels.GroupInclusiveScanMaxThirty):
                long maxThirty = 30;
                for (int i = 0; i < n; ++i)
                    result[i] = maxThirty = Math.Max(maxThirty, inputs[i]);
                break;
            // A reduction applies its identity exactly once
            case nameof(SlotCountKernels.GroupReduceAddFive):
                result[0] = 5 + inputs.Sum();
                break;
            case nameof(SlotCountKernels.GroupAllReduceAddFive):
                Array.Fill(result, 5 + inputs.Sum());
                break;
            case nameof(SlotCountKernels.GroupAllReduceMaxHundred):
                Array.Fill(result, Math.Max(100, inputs.Max()));
                break;
            case nameof(SlotCountKernels.GroupRadixSort):
                var sorted = inputs.OrderBy(value => value).ToArray();
                for (int i = 0; i < n; ++i)
                    result[i] = sorted[i];
                break;
            case nameof(SlotCountKernels.GroupBarrierPopCount):
                Array.Fill(result, inputs.Count(value => value % 3 == 0));
                break;
            case nameof(SlotCountKernels.GroupBarrierAnd):
                Array.Fill(result, inputs.All(value => value != 7) ? 1 : 0);
                break;
            case nameof(SlotCountKernels.GroupBroadcast):
                Array.Fill(result, inputs[origin]);
                break;
            case nameof(SlotCountKernels.GroupAllReduceAddFloat):
                Array.Fill(result, FromFloat(inputs.Sum(i => ToFloat(i))));
                break;
            case nameof(SlotCountKernels.GroupExclusiveScanMaxFloat):
                for (int i = 0; i < n; ++i)
                {
                    result[i] = i > 0
                        ? FromFloat(Math.Max(ToFloat(result[i - 1]!.Value),
                            ToFloat(inputs[i - 1])))
                        : FromFloat(float.MinValue);
                }
                break;
            case nameof(SlotCountKernels.GroupInclusiveScanAddLong):
                for (int i = 0; i < n; ++i)
                    result[i] = (i > 0 ? result[i - 1] : 0) + inputs[i];
                break;
            case nameof(SlotCountKernels.GroupAllReduceMinLong):
                Array.Fill(result, inputs.Min());
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kernelName));
        }
        return result;
    }

    /// <summary>
    /// Lowers the collectives of the given method for the given target and
    /// returns its specification and the lowered method.
    /// </summary>
    private static (ArchitectureSpecification, Method) Lower(
        string kernelName,
        Target target,
        bool groupedLaunch = false,
        bool exactGroupThreadCount = false)
    {
        using var helper = new CompilationHelper();
        var kernel = typeof(SlotCountKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        var properties = new CompilationProperties();

        // Group-level predicate barriers and broadcasts are lowered on Metal
        // only, the others on every backend
        AcceleratorCapabilities capabilities = kernelName is
            nameof(SlotCountKernels.GroupBarrierPopCount) or
            nameof(SlotCountKernels.GroupBarrierAnd) or
            nameof(SlotCountKernels.GroupBroadcast)
            ? new MetalAcceleratorCapabilities()
            : target.NativeGroupCollectives
                ? new CLAcceleratorCapabilities()
                : target.AcceleratorType switch
                {
                    AcceleratorType.Cuda => CudaAcceleratorCapabilities.FromArchitecture(
                        new AcceleratorArchitecture(7, 0)),
                    AcceleratorType.ROCm => ROCmAcceleratorCapabilities
                        .FromArchitectureString(
                            target.WarpSize == 64 ? "gfx90a" : "gfx1030"),
                    AcceleratorType.OpenCL => new CLAcceleratorCapabilities(),
                    _ => CPUAcceleratorCapabilities.Default,
                };
        var specification = new ArchitectureSpecification(
            capabilities,
            target.WarpSize,
            new AcceleratorArchitecture(0, 0),
            SupportsViews: false,
            target.MaxNumThreadsPerGroup,
            GroupFeatures: target.NativeGroupCollectives
                ? GroupCollectiveFeatures.WorkGroupReduce |
                    GroupCollectiveFeatures.WorkGroupScan
                : GroupCollectiveFeatures.None)
        {
            GroupedLaunch = groupedLaunch,
            ExactGroupThreadCount = exactGroupThreadCount,
        };
        var lowered = AssertionRecorder.Run(() =>
        {
            var module = helper.CompileToModule(kernel, properties);
            var transformer = Transformer.Create(
                args => new RecognizeCollectiveOps(args),
                args => new LowerGroupCollectives(args, specification));
            return transformer.Apply(properties, helper.TypeManager, module);
        });
        Method? method = null;
        foreach (var candidate in lowered.Methods)
        {
            if (candidate.HasImplementation && candidate.Source?.Name == kernelName)
                method = candidate;
        }
        Assert.NotNull(method);
        return (specification, method);
    }

    [Theory]
    [ShardedMemberData(nameof(Cases))]
    public void GroupCollective_ComputesResultsOfGroupsWithManyWarps(
        string kernelName,
        string targetName)
    {
        var target = Targets.Single(t => t.Name == targetName);
        var (specification, method) = Lower(kernelName, target);

        AssertSimulatedResults(method, kernelName, target, specification);
    }

    /// <summary>
    /// Runs the method for groups of several sizes on the simulator, with the
    /// warps in either order, and checks the result of every thread.
    /// </summary>
    private static void AssertSimulatedResults(
        Method method,
        string kernelName,
        Target target,
        ArchitectureSpecification specification)
    {
        foreach (int groupSize in GetGroupSizes(kernelName, target))
        {
            var inputs = GetInputs(kernelName, groupSize);
            int origin = groupSize * 2 / 3;
            var expected = GetExpected(kernelName, inputs, origin);
            foreach (bool reverseWarps in new[] { false, true })
            {
                var simulator = new GroupSimulator(
                    method,
                    groupSize,
                    target.DeviceWarpSize,
                    target.ShortLastWarpDimension,
                    specification,
                    reverseWarps);
                var actual = simulator.Run(
                    (thread, parameter) => parameter == 0 ? inputs[thread] : origin);
                for (int thread = 0; thread < groupSize; ++thread)
                {
                    if (expected[thread] is not long value)
                        continue;
                    if (value != actual[thread])
                        Assert.Fail(
                            $"group of {groupSize} threads in warps of " +
                            $"{target.DeviceWarpSize}: thread {thread} computed " +
                            $"{actual[thread]} instead of {value}");
                }
            }
        }
    }

    /// <summary>
    /// Returns the input of a thread in the given call of a collective.
    /// </summary>
    private static int GetCallInput(int thread, int call) =>
        GetInput(thread) + call * 23 - (thread & call) * 7;

    /// <summary>
    /// Runs every collective twice on the same shared memory, as two iterations
    /// of a loop around one call site, with no barrier between the end of the
    /// first call and the start of the second, so that a fast warp starts the
    /// second call while a slower warp still finishes the first. The shared
    /// memory starts with values that are no identity of any operation, so a
    /// slot that a call reads before any thread stored to it changes the result.
    /// </summary>
    [Theory]
    [ShardedMemberData(nameof(Cases))]
    public void GroupCollective_TwoCallsFromOneCallSite_DoNotRace(
        string kernelName,
        string targetName) =>
        RunTwoCalls(kernelName, targetName, groupedLaunch: false);

    /// <summary>
    /// Runs every collective of an explicitly grouped launch, whose per-warp
    /// slots need no initialization, twice on the same shared memory, as
    /// <see cref="GroupCollective_TwoCallsFromOneCallSite_DoNotRace"/> does. The
    /// first call reads the slots of the warps beyond the group before any
    /// thread stored to them.
    /// </summary>
    [Theory]
    [ShardedMemberData(nameof(Cases))]
    public void GroupCollective_GroupedLaunch_TwoCallsFromOneCallSite_DoNotRace(
        string kernelName,
        string targetName) =>
        RunTwoCalls(kernelName, targetName, groupedLaunch: true);

    /// <summary>
    /// Runs every collective of the last group of an implicitly grouped launch on
    /// a target with an exact group thread count, such as Metal, whose per-warp
    /// slots need no initialization, twice on the same shared memory, as
    /// <see cref="GroupCollective_TwoCallsFromOneCallSite_DoNotRace"/> does. The
    /// group has fewer threads than its group dimension, which is the largest
    /// group of the target, so a bound of the warps by the group dimension reads
    /// the slots of warps that the group does not have.
    /// </summary>
    [Theory]
    [ShardedMemberData(nameof(Cases))]
    public void GroupCollective_ExactGroupThreadCount_TwoCallsFromOneCallSite_DoNotRace(
        string kernelName,
        string targetName) =>
        RunTwoCalls(
            kernelName,
            targetName,
            groupedLaunch: false,
            exactGroupThreadCount: true);

    private static void RunTwoCalls(
        string kernelName,
        string targetName,
        bool groupedLaunch,
        bool exactGroupThreadCount = false)
    {
        const int Calls = 2;
        var target = Targets.Single(t => t.Name == targetName);
        var (specification, method) = Lower(
            kernelName,
            target,
            groupedLaunch,
            exactGroupThreadCount);

        foreach (int groupSize in GetGroupSizes(kernelName, target))
        {
            var inputs = new long[Calls][];
            var expected = new long?[Calls][];
            int origin = groupSize * 2 / 3;
            for (int call = 0; call < Calls; ++call)
            {
                int current = call;
                inputs[call] = Enumerable.Range(0, groupSize)
                    .Select(thread => ToElement(
                        kernelName,
                        GetCallInput(thread, current)))
                    .ToArray();
                expected[call] = GetExpected(kernelName, inputs[call], origin);
            }
            foreach (bool reverseWarps in new[] { false, true })
            {
                var simulator = new GroupSimulator(
                    method,
                    groupSize,
                    target.DeviceWarpSize,
                    target.ShortLastWarpDimension,
                    specification,
                    reverseWarps)
                {
                    Calls = Calls,
                    PoisonSign = reverseWarps ? -1 : 1,
                    GroupDimension = exactGroupThreadCount
                        ? target.MaxNumThreadsPerGroup
                        : groupSize,
                };
                var actual = simulator.RunCalls(
                    (call, thread, parameter) =>
                        parameter == 0 ? inputs[call][thread] : origin);
                for (int call = 0; call < Calls; ++call)
                {
                    for (int thread = 0; thread < groupSize; ++thread)
                    {
                        if (expected[call][thread] is not long value)
                            continue;
                        if (value != actual[call][thread])
                            Assert.Fail(
                                $"call {call} of {Calls}, group of {groupSize} threads " +
                                $"in warps of {target.DeviceWarpSize}: thread {thread} " +
                                $"computed {actual[call][thread]} instead of {value}");
                    }
                }
            }
        }
    }

    /// <summary>
    /// The OpenCL targets that run the whole optimizer and backend pipeline: the
    /// warp size of the backend (null if unknown at compile time, as on the
    /// generic target) and the sub-group size of the simulated device.
    /// </summary>
    private static readonly Target[] OpenCLTargets =
    [
        new("OpenCLWarps8", 8, 1024, 8),
        new("OpenCLWarps16", 16, 1024, 16),
        new("OpenCLWarps32", 32, 1024, 32),
        new("OpenCLUnknownDevice8", null, 1024, 8, true),
        new("OpenCLUnknownDevice12", null, 1024, 12, true),
        new("OpenCLUnknownDevice16", null, 1024, 16, true),
        new("OpenCLUnknownDevice32", null, 1024, 32, true),
        new("OpenCLUnknownDevice64", null, 1024, 64, true),
    ];

    public static TheoryData<string, string> OpenCLCases()
    {
        var data = new TheoryData<string, string>();
        foreach (var method in typeof(SlotCountKernels)
            .GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            // The group-level predicate barriers and broadcasts are not lowered
            // on OpenCL
            if (method.Name is
                nameof(SlotCountKernels.GroupBarrierPopCount) or
                nameof(SlotCountKernels.GroupBarrierAnd) or
                nameof(SlotCountKernels.GroupBroadcast))
            {
                continue;
            }
            foreach (var target in OpenCLTargets)
                data.Add(method.Name, target.Name);
        }
        return data;
    }

    /// <summary>
    /// Runs the whole optimizer and OpenCL backend pipeline, which lowers the
    /// warp collectives of the group lowering a second time, builds the loops
    /// over the rounds for an unknown warp size and promotes the locals to phis,
    /// and runs the final IR that the code generator receives on the simulator.
    /// </summary>
    [Theory]
    [ShardedMemberData(nameof(OpenCLCases))]
    public void GroupCollective_FinalOpenCLIR_ComputesResultsOfGroupsWithManyWarps(
        string kernelName,
        string targetName)
    {
        var target = OpenCLTargets.Single(t => t.Name == targetName);
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var kernel = typeof(SlotCountKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        var properties = new CompilationProperties();
        var backend = new OpenCLBackend(2, 0, CLVendor.Intel, target.WarpSize);
        var specification = new ArchitectureSpecification(
            backend.Capabilities,
            target.WarpSize,
            new AcceleratorArchitecture(0, 0),
            SupportsViews: false,
            target.MaxNumThreadsPerGroup);
        var final = AssertionRecorder.Run(() =>
        {
            var module = helper.CompileToModule(kernel, properties);
            module = properties.OptimizationLevel.CreateTransformer().Apply(
                properties,
                helper.TypeManager,
                module);
            return backend.CreateBackendTransformer(properties).Apply(
                properties,
                helper.TypeManager,
                module);
        });
        Method? method = null;
        foreach (var candidate in final.Methods)
        {
            if (candidate.HasImplementation && candidate.Source?.Name == kernelName)
                method = candidate;
        }
        Assert.NotNull(method);

        AssertSimulatedResults(method, kernelName, target, specification);
    }

    /// <summary>
    /// Kernels with 256 and 257 group reductions in sequence: as many as and one
    /// more than the passes that lower the collectives of a block for a warp size
    /// unknown at compile time. Every helper runs the one before it twice.
    /// </summary>
    private static class SequenceKernels
    {
        private static int Add(int first, int second) => first + second;

        private static int Reduce1(int value) => Group.Reduce(value, 0, Add);

        private static int Reduce2(int value) => Reduce1(Reduce1(value));

        private static int Reduce4(int value) => Reduce2(Reduce2(value));

        private static int Reduce8(int value) => Reduce4(Reduce4(value));

        private static int Reduce16(int value) => Reduce8(Reduce8(value));

        private static int Reduce32(int value) => Reduce16(Reduce16(value));

        private static int Reduce64(int value) => Reduce32(Reduce32(value));

        private static int Reduce128(int value) => Reduce64(Reduce64(value));

        private static int Reduce256(int value) => Reduce128(Reduce128(value));

        public static void GroupReduce256Kernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Reduce256(data[index]);

        public static void GroupReduce257Kernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Reduce1(Reduce256(data[index]));
    }

    /// <summary>
    /// Generates the code of the given kernel for the generic OpenCL target,
    /// whose sub-group size the driver picks, for OpenCL C 1.2, which has no
    /// work-group reductions, so that the reductions are lowered.
    /// </summary>
    private static CodeGenerationResult GenerateGenericOpenCL(string kernelName)
    {
        var kernel = typeof(SequenceKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var properties = new CompilationProperties();
        var module = helper.CompileToModule(kernel, properties);
        module = properties.OptimizationLevel.CreateTransformer().Apply(
            properties,
            helper.TypeManager,
            module);
        return new OpenCLBackend(1, 2).GenerateCode(
            properties,
            helper.TypeManager,
            module);
    }

    /// <summary>
    /// The tests that run once, instead of in every shard: the radix sorts of the
    /// groups of the targets and the sequences of group collectives.
    /// </summary>
    public sealed class SingleRunTests
    {
        /// <summary>
        /// The targets of groups with more than one warp, whose radix sorts scan the
        /// counts of the warps, as names.
        /// </summary>
        public static TheoryData<string> MultiWarpTargets() =>
            new(Targets
                .Where(target => target.MaxNumThreadsPerGroup > target.DeviceWarpSize)
                .Select(target => target.Name));

        /// <summary>
        /// The targets of groups that are one warp, as names.
        /// </summary>
        public static TheoryData<string> SingleWarpTargets() =>
            new(Targets
                .Where(target => target.MaxNumThreadsPerGroup == target.DeviceWarpSize)
                .Select(target => target.Name));

        /// <summary>
        /// A radix sort of a single warp whose keys are all equal puts the count of
        /// every lane in the field of one digit value per digit, which is 256 in the
        /// byte of an int for warps of 256 lanes and overflows it for wider warps.
        /// </summary>
        [Theory]
        [MemberData(nameof(SingleWarpTargets))]
        public void GroupRadixSort_SingleWarpOfEqualKeys_KeepsTheKeys(string targetName)
        {
            var target = Targets.Single(t => t.Name == targetName);
            var (specification, method) = Lower(
                nameof(SlotCountKernels.GroupRadixSort),
                target);
            foreach (int key in new[] { 0, -1, 7, int.MinValue, int.MaxValue })
            {
                foreach (int groupSize in new[] { target.MaxNumThreadsPerGroup, 5 })
                {
                    var simulator = new GroupSimulator(
                        method,
                        groupSize,
                        target.DeviceWarpSize,
                        target.ShortLastWarpDimension,
                        specification,
                        reverseWarps: false);
                    var actual = simulator.Run((_, _) => key);
                    for (int thread = 0; thread < groupSize; ++thread)
                    {
                        if (actual[thread] != key)
                            Assert.Fail(
                                $"group of {groupSize} threads of key {key}: thread " +
                                $"{thread} computed {actual[thread]} instead of {key}");
                    }
                }
            }
        }

        /// <summary>
        /// Only the first warp of a group radix sort scans the counts of the warps:
        /// every other warp runs the two warp collectives per digit that rank its
        /// elements and count its digit values, and waits at the barrier while the
        /// first warp scans.
        /// </summary>
        [Theory]
        [MemberData(nameof(MultiWarpTargets))]
        public void GroupRadixSort_OnlyTheFirstWarpScansTheCountsOfTheWarps(
            string targetName)
        {
            // 16 digits of 2 bits
            const int WarpCollectivesPerWarp = 2 * 16;
            var target = Targets.Single(t => t.Name == targetName);
            foreach (bool groupedLaunch in new[] { false, true })
            {
                // Explicitly grouped launches of targets with native work-group
                // collectives rank with them and scan no counts of warps
                if (groupedLaunch && target.NativeGroupCollectives)
                    continue;
                var (specification, method) = Lower(
                    nameof(SlotCountKernels.GroupRadixSort),
                    target,
                    groupedLaunch);
                int groupSize = target.MaxNumThreadsPerGroup;
                var simulator = new GroupSimulator(
                    method,
                    groupSize,
                    target.DeviceWarpSize,
                    target.ShortLastWarpDimension,
                    specification,
                    reverseWarps: false);
                simulator.Run((thread, _) => GetInput(thread));
                var counts = simulator.WarpCollectives;
                if (counts[0] <= WarpCollectivesPerWarp)
                    Assert.Fail(
                        $"the first warp ran {counts[0]} warp collectives, more " +
                        $"than {WarpCollectivesPerWarp} expected");
                for (int warp = 1; warp < counts.Length; ++warp)
                {
                    if (counts[warp] != WarpCollectivesPerWarp)
                        Assert.Fail(
                            $"warp {warp} of {counts.Length} ran {counts[warp]} warp " +
                            $"collectives instead of {WarpCollectivesPerWarp}");
                }
            }
        }

        /// <summary>
        /// A block with as many group collectives in sequence as the passes that
        /// lower them for a warp size unknown at compile time is lowered: every
        /// reduction to its 3 barriers.
        /// </summary>
        [Fact]
        public void GroupCollectivesInSequence_UpToThePassCap_AreLowered()
        {
            var source = GenerateGenericOpenCL(
                nameof(SequenceKernels.GroupReduce256Kernel)).SourceCode;
            Assert.Equal(
                3 * 256,
                source.Split("barrier(CLK_LOCAL_MEM_FENCE").Length - 1);
        }

        /// <summary>
        /// A block with more group collectives in sequence than the passes that lower
        /// them for a warp size unknown at compile time is rejected with a diagnostic
        /// that names its method, instead of failing in the code generator.
        /// </summary>
        [Fact]
        public void GroupCollectivesInSequence_BeyondThePassCap_AreRejected()
        {
            var exception = Assert.Throws<KernelCompilationException>(
                () => GenerateGenericOpenCL(
                    nameof(SequenceKernels.GroupReduce257Kernel)));
            Assert.Equal("ILGPU1200", exception.Id);
            Assert.Equal(
                "Method 'GroupReduce257Kernel' runs more than 256 group collectives " +
                "in sequence, such as Group.Reduce, which is not supported for a " +
                "warp size unknown at compile time, as on the generic OpenCL target. " +
                "Run the collectives in a loop instead of unrolling them, or compile " +
                "for an OpenCL target with a known sub-group size.",
                exception.Message);
        }
    }

    /// <summary>
    /// The number of shards of the theories over all cases.
    /// </summary>
    private const int NumShards = 16;

    /// <summary>Runs the cases of the shard 0.</summary>
    [TestShard(0, NumShards)]
    public sealed class Shard00 : GroupCollectiveSlotCountIRTests { }

    /// <summary>Runs the cases of the shard 1.</summary>
    [TestShard(1, NumShards)]
    public sealed class Shard01 : GroupCollectiveSlotCountIRTests { }

    /// <summary>Runs the cases of the shard 2.</summary>
    [TestShard(2, NumShards)]
    public sealed class Shard02 : GroupCollectiveSlotCountIRTests { }

    /// <summary>Runs the cases of the shard 3.</summary>
    [TestShard(3, NumShards)]
    public sealed class Shard03 : GroupCollectiveSlotCountIRTests { }

    /// <summary>Runs the cases of the shard 4.</summary>
    [TestShard(4, NumShards)]
    public sealed class Shard04 : GroupCollectiveSlotCountIRTests { }

    /// <summary>Runs the cases of the shard 5.</summary>
    [TestShard(5, NumShards)]
    public sealed class Shard05 : GroupCollectiveSlotCountIRTests { }

    /// <summary>Runs the cases of the shard 6.</summary>
    [TestShard(6, NumShards)]
    public sealed class Shard06 : GroupCollectiveSlotCountIRTests { }

    /// <summary>Runs the cases of the shard 7.</summary>
    [TestShard(7, NumShards)]
    public sealed class Shard07 : GroupCollectiveSlotCountIRTests { }

    /// <summary>Runs the cases of the shard 8.</summary>
    [TestShard(8, NumShards)]
    public sealed class Shard08 : GroupCollectiveSlotCountIRTests { }

    /// <summary>Runs the cases of the shard 9.</summary>
    [TestShard(9, NumShards)]
    public sealed class Shard09 : GroupCollectiveSlotCountIRTests { }

    /// <summary>Runs the cases of the shard 10.</summary>
    [TestShard(10, NumShards)]
    public sealed class Shard10 : GroupCollectiveSlotCountIRTests { }

    /// <summary>Runs the cases of the shard 11.</summary>
    [TestShard(11, NumShards)]
    public sealed class Shard11 : GroupCollectiveSlotCountIRTests { }

    /// <summary>Runs the cases of the shard 12.</summary>
    [TestShard(12, NumShards)]
    public sealed class Shard12 : GroupCollectiveSlotCountIRTests { }

    /// <summary>Runs the cases of the shard 13.</summary>
    [TestShard(13, NumShards)]
    public sealed class Shard13 : GroupCollectiveSlotCountIRTests { }

    /// <summary>Runs the cases of the shard 14.</summary>
    [TestShard(14, NumShards)]
    public sealed class Shard14 : GroupCollectiveSlotCountIRTests { }

    /// <summary>Runs the cases of the shard 15.</summary>
    [TestShard(15, NumShards)]
    public sealed class Shard15 : GroupCollectiveSlotCountIRTests { }

    /// <summary>
    /// A shared memory location: an element of a shared global.
    /// </summary>
    private readonly record struct Address(Global Global, long Index);

    /// <summary>
    /// A view of a shared global.
    /// </summary>
    private readonly record struct SharedView(Global Global, long Length);

    /// <summary>
    /// The address of a local variable of a thread.
    /// </summary>
    private readonly record struct LocalAddress(Alloca Alloca);

    /// <summary>
    /// The state of a shared memory element between two barriers.
    /// </summary>
    private sealed class Cell
    {
        public long Value;
        public int Writer = -1;
        public int WriteOperation = -1;
        public bool HasConflictingWrites;
        public readonly HashSet<int> Readers = [];
    }

    /// <summary>
    /// Runs a method for every thread of a group: the warps run one after the
    /// other between two group barriers, and the lanes of a warp run in lockstep
    /// and take the same branches. If the lanes of a warp of the target do not
    /// run in lockstep, a shared memory element that one lane writes and another
    /// lane reads or writes between the same barriers is a race, as warp
    /// collectives order no memory accesses.
    /// </summary>
    private sealed class GroupSimulator
    {
        /// <summary>
        /// The largest number of operations that a warp runs between two
        /// barriers.
        /// </summary>
        private const int MaxOperationsPerPhase = 1_000_000;

        private readonly Method _method;
        private readonly int _groupSize;
        private readonly int _warpSize;
        private readonly bool _shortLastWarpDimension;
        private readonly ArchitectureSpecification _specification;
        private readonly bool _lockstep;
        private readonly bool _reverseWarps;
        private readonly Dictionary<Value, object>[] _results;
        private readonly Dictionary<Value, object>[] _pureValues;
        private readonly Dictionary<Alloca, long>[] _locals;
        private readonly Dictionary<BasicBlock, List<Value>> _operations = [];
        private readonly Dictionary<BasicBlock, List<PhiValue>> _phis = [];
        private readonly Dictionary<Global, long[]> _memory = [];
        private readonly Dictionary<Address, Cell> _cells = [];
        private Func<int, int, int, long> _parameters = (_, _, _) => 0;
        private int[] _calls = [];
        private long[][] _callResults = [];
        private int _operation;

        public GroupSimulator(
            Method method,
            int groupSize,
            int warpSize,
            bool shortLastWarpDimension,
            ArchitectureSpecification specification,
            bool reverseWarps)
        {
            _method = method;
            _groupSize = groupSize;
            _warpSize = warpSize;
            _shortLastWarpDimension = shortLastWarpDimension;
            _specification = specification;
            _lockstep = specification.LockstepWarps;
            _reverseWarps = reverseWarps;
            _results = new Dictionary<Value, object>[groupSize];
            _pureValues = new Dictionary<Value, object>[groupSize];
            _locals = new Dictionary<Alloca, long>[groupSize];
            for (int i = 0; i < groupSize; ++i)
            {
                _results[i] = [];
                _pureValues[i] = [];
                _locals[i] = [];
            }
        }

        private int NumWarps => (_groupSize + _warpSize - 1) / _warpSize;

        /// <summary>
        /// The number of calls of the method that every thread runs one after
        /// the other on the same shared memory, with no barrier between them.
        /// </summary>
        public int Calls { get; init; } = 1;

        /// <summary>
        /// The group dimension, which is larger than the number of threads of
        /// the group in the last group of an implicitly grouped Metal launch.
        /// </summary>
        public int GroupDimension { get; init; }

        /// <summary>
        /// If not zero, shared memory starts with large values of alternating
        /// signs, which start with this sign, instead of zeros, so that no value
        /// in it is the identity of an operation.
        /// </summary>
        public int PoisonSign { get; init; }

        /// <summary>
        /// The number of warp reductions and scans that every warp ran.
        /// </summary>
        public int[] WarpCollectives { get; private set; } = [];

        public long[] Run(Func<int, int, long> parameters) =>
            RunCalls((_, thread, index) => parameters(thread, index))[0];

        /// <summary>
        /// Runs <see cref="Calls"/> calls of the method in every thread and
        /// returns the results of every call, given the parameters of a thread
        /// in a call.
        /// </summary>
        public long[][] RunCalls(Func<int, int, int, long> parameters)
        {
            _parameters = parameters;
            _calls = new int[NumWarps];
            WarpCollectives = new int[NumWarps];
            _callResults = new long[Calls][];
            for (int call = 0; call < Calls; ++call)
                _callResults[call] = new long[_groupSize];

            // Run the warps between two group barriers, which every warp must
            // reach, until every warp returns from its last call
            var positions = Enumerable.Range(0, NumWarps)
                .Select(_ => (Block: _method.EntryBlock, Index: 0))
                .ToArray();
            var warps = Enumerable.Range(0, NumWarps).ToArray();
            if (_reverseWarps)
                Array.Reverse(warps);
            while (true)
            {
                var barriers = warps
                    .Select(warp => (
                        Barrier: RunWarp(warp, ref positions[warp]),
                        Call: _calls[warp]))
                    .ToArray();
                Assert.True(
                    barriers.All(barrier => barrier == barriers[0]),
                    "the warps reach different barriers, or some of them return " +
                    "before a barrier");
                if (barriers[0].Barrier is null)
                    break;

                // A barrier orders shared memory, a native group collective
                // does not: the accesses before and after it stay in one phase
                if (barriers[0].Barrier is Barrier)
                    _cells.Clear();
                else
                    RunGroupCollective(barriers[0].Barrier!);
            }
            return _callResults;
        }

        /// <summary>
        /// Runs a native group reduction or scan, which every thread of the
        /// group has reached.
        /// </summary>
        private void RunGroupCollective(Value value)
        {
            var threads = Enumerable.Range(0, _groupSize).ToArray();
            switch (value)
            {
                case GroupReduce reduce:
                {
                    long total = threads
                        .Select(thread => AsLong(Evaluate(reduce.Variable, thread)))
                        .Aggregate((left, right) => Apply(
                            reduce.IntrinsicOp!.Value,
                            reduce.BasicValueType,
                            left,
                            right));
                    foreach (int thread in threads)
                    {
                        // Only the first thread gets the result of a reduction
                        _results[thread][reduce] =
                            reduce.Kind == GroupReduceKind.AllReduce || thread == 0
                                ? total
                                : 0x5EED;
                    }
                    break;
                }
                case GroupScan scan:
                {
                    var op = scan.IntrinsicOp!.Value;
                    object? prefix = scan.Kind == GroupScanKind.Exclusive
                        ? Evaluate(scan.Identity, 0)
                        : null;
                    foreach (int thread in threads)
                    {
                        long data = AsLong(Evaluate(scan.Variable, thread));
                        long inclusive = prefix is null
                            ? data
                            : Apply(op, scan.BasicValueType, AsLong(prefix), data);
                        _results[thread][scan] = scan.Kind == GroupScanKind.Exclusive
                            ? AsLong(prefix!)
                            : inclusive;
                        prefix = inclusive;
                    }
                    break;
                }
                default:
                    throw new NotSupportedException(
                        $"cannot simulate {value.GetType().Name} {value}");
            }
        }

        /// <summary>
        /// Runs a warp from its position to the next barrier or native group
        /// collective, which it returns, or to its return from its last call,
        /// for which it returns null. A warp that returns from an earlier call
        /// starts its next call without a barrier.
        /// </summary>
        private Value? RunWarp(int warp, ref (BasicBlock Block, int Index) position)
        {
            var (block, index) = position;
            var lanes = GetLanes(warp).ToArray();
            for (int count = 0; ; ++count)
            {
                if (count >= MaxOperationsPerPhase)
                    Assert.Fail(
                        $"warp {warp} runs more than {MaxOperationsPerPhase} " +
                        "operations between two barriers");
                var operations = GetOperations(block);
                if (index < operations.Count)
                {
                    var value = operations[index++];
                    if (value is Barrier barrier)
                    {
                        Assert.Equal(BarrierKind.GroupLevel, barrier.Kind);
                        position = (block, index);
                        return barrier;
                    }
                    if (value is GroupReduce or GroupScan)
                    {
                        position = (block, index);
                        return value;
                    }
                    RunOperation(value, _operation++, warp);
                    continue;
                }

                var previous = block;
                switch (block.TerminationKind)
                {
                    case BlockTerminationKind.Return:
                        int call = _calls[warp];
                        foreach (int thread in lanes)
                        {
                            _callResults[call][thread] =
                                AsLong(Evaluate(block.TerminationValue!, thread));
                        }
                        if (call + 1 == Calls)
                        {
                            position = (block, index);
                            return null;
                        }

                        // The next call starts with the state of a new call
                        _calls[warp] = call + 1;
                        foreach (int thread in lanes)
                        {
                            _results[thread].Clear();
                            _locals[thread].Clear();
                        }
                        block = _method.EntryBlock;
                        break;
                    case BlockTerminationKind.Unconditional:
                        block = block.Successors[0];
                        break;
                    case BlockTerminationKind.Conditional:
                        var conditions = lanes
                            .Select(thread =>
                                AsLong(Evaluate(block.TerminationValue!, thread)) != 0)
                            .Distinct()
                            .ToArray();
                        if (conditions.Length != 1)
                            Assert.Fail(
                                $"the lanes of warp {warp} take different " +
                                "branches");
                        block = block.Successors[conditions[0] ? 0 : 1];
                        break;
                    default:
                        throw new NotSupportedException(
                            $"cannot simulate {block.TerminationKind} terminations");
                }

                // The phis of the next block take the values from the block that
                // branched to it, all at once, before the values of the next block
                // are computed again
                var phis = GetPhis(block);
                var phiValues = phis
                    .SelectMany(phi => lanes.Select(thread => (
                        Phi: phi,
                        Thread: thread,
                        Value: Evaluate(GetPhiArgument(phi, previous), thread))))
                    .ToArray();
                index = 0;
                foreach (int thread in lanes)
                    _pureValues[thread].Clear();
                foreach (var (phi, thread, value) in phiValues)
                    _results[thread][phi] = value;
            }
        }

        private List<Value> GetOperations(BasicBlock block)
        {
            if (!_operations.TryGetValue(block, out var operations))
            {
                operations = [];
                foreach (var (value, _) in block.BasicBlockValues)
                {
                    if (value is not PhiValue)
                        operations.Add(value);
                }
                _operations.Add(block, operations);
            }
            return operations;
        }

        private List<PhiValue> GetPhis(BasicBlock block)
        {
            if (!_phis.TryGetValue(block, out var phis))
            {
                phis = [];
                foreach (var (value, _) in block.BasicBlockValues)
                {
                    if (value is PhiValue phi)
                        phis.Add(phi);
                }
                _phis.Add(block, phis);
            }
            return phis;
        }

        private static Value GetPhiArgument(PhiValue phi, BasicBlock source)
        {
            for (int i = 0; i < phi.NumSources; ++i)
            {
                if (phi.Sources[i] == source)
                    return phi.Arguments[i];
            }
            throw new InvalidOperationException(
                $"{phi} has no argument for the branch from {source}");
        }

        private IEnumerable<int> GetLanes(int warp)
        {
            int first = warp * _warpSize;
            return Enumerable.Range(first, Math.Min(_warpSize, _groupSize - first));
        }

        private long GetWarpDimension(int thread)
        {
            int first = thread / _warpSize * _warpSize;
            return _shortLastWarpDimension
                ? Math.Min(_warpSize, _groupSize - first)
                : _warpSize;
        }

        private static long AsLong(object value) => (long)value;

        private long[] GetMemory(Global global)
        {
            if (_memory.TryGetValue(global, out var memory))
                return memory;
            long length = global.ArrayLength!.Value.Int64Value;
            int maxThreads = _specification.MaxNumThreadsPerGroup;
            length *= global.ArrayScale switch
            {
                GlobalArrayScale.None => 1,
                GlobalArrayScale.GroupThreads => maxThreads,
                _ => _specification.WarpSize is int warpSize
                    ? (maxThreads + warpSize - 1) / warpSize
                    : maxThreads,
            };
            memory = new long[length];
            for (int i = 0; PoisonSign != 0 && i < memory.Length; ++i)
                memory[i] = (i % 2 == 0 ? PoisonSign : -PoisonSign) * 0x5EEDBAD;
            _memory.Add(global, memory);
            return memory;
        }

        private Cell GetCell(Address address)
        {
            if (!_cells.TryGetValue(address, out var cell))
            {
                cell = new Cell { Value = GetMemory(address.Global)[address.Index] };
                _cells.Add(address, cell);
            }
            return cell;
        }

        /// <summary>
        /// Returns the unit that runs the memory accesses of a thread in program
        /// order: its warp if the lanes of a warp run in lockstep, and the
        /// thread itself otherwise.
        /// </summary>
        private int GetAgent(int warp, int thread) => _lockstep ? warp : thread;

        /// <summary>
        /// Returns the name of an agent in messages.
        /// </summary>
        private string GetAgentName(int agent) =>
            _lockstep ? $"warp {agent}" : $"thread {agent}";

        private long Read(Address address, int warp, int thread)
        {
            var cell = GetCell(address);
            int agent = GetAgent(warp, thread);
            if (cell.Writer >= 0 && cell.Writer != agent)
                Assert.Fail(
                    $"thread {thread} of warp {warp} reads element {address.Index} " +
                    $"that {GetAgentName(cell.Writer)} writes between the same barriers");
            if (cell.HasConflictingWrites)
                Assert.Fail(
                    $"thread {thread} reads element {address.Index}, to which " +
                    "threads stored different values between the same barriers");
            cell.Readers.Add(agent);
            return cell.Value;
        }

        private void Write(
            Address address,
            long value,
            int warp,
            int thread,
            int operation)
        {
            var cell = GetCell(address);
            int agent = GetAgent(warp, thread);
            foreach (int reader in cell.Readers)
            {
                if (reader != agent)
                    Assert.Fail(
                        $"{GetAgentName(agent)} writes element {address.Index} that " +
                        $"{GetAgentName(reader)} reads between the same barriers");
            }
            bool concurrent = cell.Writer >= 0 &&
                (cell.Writer != agent || cell.WriteOperation == operation);
            if (concurrent)
                cell.HasConflictingWrites |= cell.Value != value;
            else
                cell.HasConflictingWrites = false;
            cell.Value = value;
            cell.Writer = agent;
            cell.WriteOperation = operation;
            GetMemory(address.Global)[address.Index] = value;
        }

        private void RunOperation(Value value, int operation, int warp)
        {
            var lanes = GetLanes(warp).ToArray();
            switch (value)
            {
                case Alloca alloca:
                    foreach (int thread in lanes)
                        _results[thread][alloca] = new LocalAddress(alloca);
                    break;
                case Load load:
                    foreach (int thread in lanes)
                    {
                        _results[thread][load] = Evaluate(load.Source, thread) switch
                        {
                            LocalAddress local => _locals[thread][local.Alloca],
                            var address => Read((Address)address, warp, thread),
                        };
                    }
                    break;
                case Store store:
                    var stores = lanes.Select(thread => (
                        Thread: thread,
                        Target: Evaluate(store.Target, thread),
                        Value: AsLong(Evaluate(store.Value, thread)))).ToArray();
                    foreach (var (thread, target, stored) in stores)
                    {
                        if (target is LocalAddress local)
                            _locals[thread][local.Alloca] = stored;
                        else
                            Write((Address)target, stored, warp, thread, operation);
                    }
                    break;
                case WarpReduce reduce:
                {
                    ++WarpCollectives[warp];
                    var data = lanes.Select(
                        thread => AsLong(Evaluate(reduce.Variable, thread))).ToArray();
                    long total = data.Aggregate((left, right) => Apply(
                        reduce.IntrinsicOp!.Value,
                        reduce.BasicValueType,
                        left,
                        right));
                    for (int i = 0; i < lanes.Length; ++i)
                    {
                        // Only the first lane gets the result of a reduction
                        _results[lanes[i]][reduce] =
                            reduce.Kind == WarpReduceKind.AllReduce || i == 0
                                ? total
                                : 0x5EED;
                    }
                    break;
                }
                case WarpScan scan:
                {
                    ++WarpCollectives[warp];
                    var op = scan.IntrinsicOp!.Value;
                    object? prefix = scan.Kind == WarpScanKind.Exclusive
                        ? Evaluate(scan.Identity!, lanes[0])
                        : null;
                    foreach (int thread in lanes)
                    {
                        long data = AsLong(Evaluate(scan.Variable, thread));
                        long inclusive = prefix is null
                            ? data
                            : Apply(op, scan.BasicValueType, AsLong(prefix), data);
                        _results[thread][scan] = scan.Kind == WarpScanKind.Exclusive
                            ? AsLong(prefix!)
                            : inclusive;
                        prefix = inclusive;
                    }
                    break;
                }
                case Shuffle shuffle:
                {
                    if (shuffle.Kind is not (ShuffleKind.Generic or ShuffleKind.Up))
                        Assert.Fail($"Unexpected shuffle kind {shuffle.Kind}");
                    var data = lanes.ToDictionary(
                        thread => thread - lanes[0],
                        thread => AsLong(Evaluate(shuffle.Variable, thread)));
                    foreach (int thread in lanes)
                    {
                        int source = (int)AsLong(Evaluate(shuffle.Origin, thread));
                        // An up-shuffle reads the lane below by the given delta, and
                        // a lane without a source keeps its own value
                        if (shuffle.Kind == ShuffleKind.Up)
                        {
                            int lane = thread - lanes[0];
                            source = lane - source >= 0 ? lane - source : lane;
                        }
                        _results[thread][shuffle] = data.TryGetValue(
                            source,
                            out long shuffled) ? shuffled : 0x5EED;
                    }
                    break;
                }
                case Broadcast broadcast:
                {
                    // A group broadcast of a group of one warp
                    Assert.Equal(BroadcastKind.WarpLevel, broadcast.Kind);
                    var data = lanes.ToDictionary(
                        thread => thread - lanes[0],
                        thread => AsLong(Evaluate(broadcast.Variable, thread)));
                    foreach (int thread in lanes)
                    {
                        int source = (int)AsLong(Evaluate(broadcast.Origin, thread));
                        _results[thread][broadcast] = data.TryGetValue(
                            source,
                            out long broadcasted) ? broadcasted : 0x5EED;
                    }
                    break;
                }
                case MethodCall call:
                    foreach (int thread in lanes)
                    {
                        var arguments = new List<object?>();
                        foreach (var argument in call.Arguments)
                            arguments.Add((int)AsLong(Evaluate(argument, thread)));
                        var source = call.Target.Source!;
                        var result = source.Invoke(null, [.. arguments]);
                        _results[thread][call] = Convert.ToInt64(result);
                    }
                    break;
                default:
                    throw new NotSupportedException(
                        $"cannot simulate {value.GetType().Name} {value}");
            }
        }

        private object Evaluate(Value value, int thread)
        {
            if (value is BasicBlockValue)
            {
                if (!_results[thread].TryGetValue(value, out var basicBlockResult))
                    Assert.Fail($"thread {thread} uses {value} before it runs");
                return basicBlockResult;
            }

            var values = _pureValues[thread];
            if (values.TryGetValue(value, out var result))
                return result;
            result = value switch
            {
                PrimitiveValue primitive => primitive.BasicValueType switch
                {
                    BasicValueType.Int1 => primitive.Int1Value ? 1L : 0L,
                    BasicValueType.Float32 => FromFloat(primitive.Float32Value),
                    BasicValueType.Float64 => BitConverter.DoubleToInt64Bits(
                        primitive.Float64Value),
                    _ => primitive.Int64Value,
                },
                Parameter parameter => _parameters(
                    _calls[thread / _warpSize],
                    thread,
                    parameter.Index),
                GroupIndexValue => (long)thread,
                GroupDimensionValue => (long)Math.Max(GroupDimension, _groupSize),
                GroupThreadCountValue => (long)_groupSize,
                SubGroupLaneIndexValue => (long)(thread % _warpSize),
                SubGroupIndexValue => (long)(thread / _warpSize),
                SubGroupDimensionValue => GetWarpDimension(thread),
                BinaryArithmeticValue binary => Apply(
                    binary.Kind,
                    binary.BasicValueType,
                    AsLong(Evaluate(binary.Left, thread)),
                    AsLong(Evaluate(binary.Right, thread)),
                    binary.IsUnsigned),
                CompareValue compare => Compare(
                    compare.Kind,
                    compare.Left.BasicValueType,
                    AsLong(Evaluate(compare.Left, thread)),
                    AsLong(Evaluate(compare.Right, thread)),
                    compare.IsUnsignedOrUnordered) ? 1L : 0L,
                Predicate predicate => AsLong(Evaluate(predicate.Condition, thread)) != 0
                    ? Evaluate(predicate.TrueValue, thread)
                    : Evaluate(predicate.FalseValue, thread),
                ConvertValue convert => ConvertInteger(
                    convert.Value.BasicValueType,
                    convert.BasicValueType,
                    AsLong(Evaluate(convert.Value, thread)),
                    convert.IsSourceUnsigned),
                NewView view => new SharedView(
                    (Global)view.Pointer,
                    AsLong(Evaluate(view.Length, thread))),
                LoadElementAddress address => GetAddress(
                    (SharedView)Evaluate(address.Source, thread),
                    AsLong(Evaluate(address.Offset, thread)),
                    thread),
                _ => throw new NotSupportedException(
                    $"cannot simulate {value.GetType().Name} {value} " +
                    "(no result yet, or an unsupported value)"),
            };
            values[value] = result;
            return result;
        }

        private Address GetAddress(SharedView view, long index, int thread)
        {
            Assert.Equal(MemoryAddressSpace.Shared, view.Global.AddressSpace);
            long length = GetMemory(view.Global).Length;
            if (!(index >= 0 && index < view.Length && index < length))
                Assert.Fail(
                    $"thread {thread} accesses element {index} of shared memory " +
                    $"with {Math.Min(view.Length, length)} elements");
            return new Address(view.Global, index);
        }

        /// <summary>
        /// Converts a value of an integer type to another integer type: an unsigned
        /// source is zero-extended, a signed one sign-extended, and the result is
        /// truncated to the target type. Conversions that involve floats are not
        /// modelled.
        /// </summary>
        private static long ConvertInteger(
            BasicValueType source,
            BasicValueType target,
            long value,
            bool sourceUnsigned)
        {
            if (source is BasicValueType.Float32 or BasicValueType.Float64 ||
                target is BasicValueType.Float32 or BasicValueType.Float64)
            {
                throw new NotSupportedException(
                    $"cannot simulate the conversion of {source} to {target}");
            }
            return Truncate(
                target,
                sourceUnsigned ? (long)ToUnsigned(source, value) : value);
        }

        private static long Truncate(BasicValueType type, long value) =>
            type switch
            {
                BasicValueType.Float32 or BasicValueType.Float64 => value,
                BasicValueType.Int1 => value != 0 ? 1 : 0,
                BasicValueType.Int8 => (sbyte)value,
                BasicValueType.Int16 => (short)value,
                BasicValueType.Int32 => (int)value,
                BasicValueType.Int64 => value,
                _ => throw new NotSupportedException($"cannot simulate {type}"),
            };

        private static long Apply(
            BinaryArithmeticKind kind,
            BasicValueType type,
            long left,
            long right,
            bool unsigned = false)
        {
            switch (type)
            {
                case BasicValueType.Float32:
                    return FromFloat((float)ApplyFloat(
                        kind,
                        ToFloat(left),
                        ToFloat(right)));
                case BasicValueType.Float64:
                    return BitConverter.DoubleToInt64Bits(ApplyFloat(
                        kind,
                        BitConverter.Int64BitsToDouble(left),
                        BitConverter.Int64BitsToDouble(right)));
                default:
                    return ApplyInt(kind, type, left, right, unsigned);
            }
        }

        private static double ApplyFloat(
            BinaryArithmeticKind kind,
            double left,
            double right) =>
            kind switch
            {
                BinaryArithmeticKind.Add => left + right,
                BinaryArithmeticKind.Sub => left - right,
                BinaryArithmeticKind.Mul => left * right,
                BinaryArithmeticKind.Div => left / right,
                BinaryArithmeticKind.Min => Math.Min(left, right),
                BinaryArithmeticKind.Max => Math.Max(left, right),
                _ => throw new NotSupportedException($"cannot simulate float {kind}"),
            };

        private static long ApplyInt(
            BinaryArithmeticKind kind,
            BasicValueType type,
            long left,
            long right,
            bool unsigned) =>
            Truncate(type, kind switch
            {
                BinaryArithmeticKind.Add => left + right,
                BinaryArithmeticKind.Sub => left - right,
                BinaryArithmeticKind.Mul => left * right,
                BinaryArithmeticKind.Div => unsigned
                    ? (long)(ToUnsigned(type, left) / ToUnsigned(type, right))
                    : left / right,
                BinaryArithmeticKind.Rem => unsigned
                    ? (long)(ToUnsigned(type, left) % ToUnsigned(type, right))
                    : left % right,
                BinaryArithmeticKind.Min => unsigned
                    ? (long)Math.Min(ToUnsigned(type, left), ToUnsigned(type, right))
                    : Math.Min(left, right),
                BinaryArithmeticKind.Max => unsigned
                    ? (long)Math.Max(ToUnsigned(type, left), ToUnsigned(type, right))
                    : Math.Max(left, right),
                BinaryArithmeticKind.And => left & right,
                BinaryArithmeticKind.Or => left | right,
                BinaryArithmeticKind.Xor => left ^ right,
                BinaryArithmeticKind.Shl => left << (int)right,
                BinaryArithmeticKind.Shr => unsigned
                    ? (long)(ToUnsigned(type, left) >> (int)right)
                    : left >> (int)right,
                _ => throw new NotSupportedException($"cannot simulate {kind}"),
            });

        private static ulong ToUnsigned(BasicValueType type, long value) =>
            type switch
            {
                BasicValueType.Int8 => (byte)value,
                BasicValueType.Int16 => (ushort)value,
                BasicValueType.Int32 => (uint)value,
                _ => (ulong)value,
            };

        private static bool Compare(
            CompareKind kind,
            BasicValueType type,
            long left,
            long right,
            bool unsigned)
        {
            if (type == BasicValueType.Float32)
                return CompareValues(kind, ToFloat(left), ToFloat(right));
            if (type == BasicValueType.Float64)
            {
                return CompareValues(
                    kind,
                    BitConverter.Int64BitsToDouble(left),
                    BitConverter.Int64BitsToDouble(right));
            }
            return unsigned
                ? CompareValues(kind, ToUnsigned(type, left), ToUnsigned(type, right))
                : CompareValues(kind, left, right);
        }

        private static bool CompareValues<T>(CompareKind kind, T left, T right)
            where T : IComparisonOperators<T, T, bool> =>
            kind switch
            {
                CompareKind.Equal => left == right,
                CompareKind.NotEqual => left != right,
                CompareKind.LessThan => left < right,
                CompareKind.LessEqual => left <= right,
                CompareKind.GreaterThan => left > right,
                CompareKind.GreaterEqual => left >= right,
                _ => throw new NotSupportedException($"cannot simulate {kind}"),
            };
    }
}
