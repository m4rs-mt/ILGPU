// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SubGroupBallotRankIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using ILGPU.Runtime.OpenCL;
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
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Tests that the ballot ranks of <see cref="LowerWarpCollectives"/> sort the
/// running lanes of a warp and count the lanes whose value is 0 or 1 for the
/// sub-groups of the OpenCL targets, 16 lanes on Intel and 64 on AMD, including a
/// partial last sub-group of a work-group. No local device has such sub-groups, so
/// the tests run the lowered IR of every lane on a lockstep simulator, in which the
/// counts are those of the running lanes, as both forms of the OpenCL counts give,
/// and a shuffle from a lane that does not run returns the lane index of the
/// shuffling lane, which a scatter takes for its own target if it lets a lane that
/// does not run override a lane that runs. The sorts move the values through the
/// shared slots of the warp, which the simulator keeps in one memory of the warp:
/// the stores of all lanes complete before the loads, so the warp barriers between
/// them order nothing more.
/// </summary>
public sealed class SubGroupBallotRankIRTests
{
    /// <summary>
    /// Sorts and counts of the value of a lane.
    /// </summary>
    private static class RankKernels
    {
        public static int SortInt32(int value) =>
            Warp.RadixSort<int, AscendingInt32>(value);

        public static int SortDescendingInt32(int value) =>
            Warp.RadixSort<int, DescendingInt32>(value);

        public static short SortInt16(short value) =>
            Warp.RadixSort<short, AscendingInt16>(value);

        public static byte SortDescendingUInt8(byte value) =>
            Warp.RadixSort<byte, DescendingUInt8>(value);

        public static long SortInt64(long value) =>
            Warp.RadixSort<long, AscendingInt64>(value);

        public static int BitCounts(int value)
        {
            int bit = value > 0 ? 1 : 0;
            return Warp.AllReduce(bit, (a, b) => a + b) +
                Warp.ExclusiveScan(bit, 0, (a, b) => a + b) * 64 +
                Warp.InclusiveScan(bit, (a, b) => a + b) * 4096;
        }
    }

    /// <summary>
    /// The value of a load from a shared slot that no lane stored to.
    /// </summary>
    private const long Poison = 0x5EED;

    /// <summary>
    /// The kernels and the sub-group sizes of the OpenCL targets.
    /// </summary>
    public static TheoryData<string, int> Kernels()
    {
        var data = new TheoryData<string, int>();
        foreach (var kernel in typeof(RankKernels).GetMethods(
            BindingFlags.Public | BindingFlags.Static))
        {
            data.Add(kernel.Name, 16);
            data.Add(kernel.Name, 64);
        }
        return data;
    }

    /// <summary>
    /// The lowered sorts and counts compute the results of the running lanes of
    /// full and partial sub-groups.
    /// </summary>
    [Theory]
    [MemberData(nameof(Kernels))]
    public void BallotRanks_ComputeTheResultsOfTheRunningLanes(
        string kernelName,
        int warpSize)
    {
        var kernel = typeof(RankKernels).GetMethod(kernelName)!;
        var method = Lower(
            kernel,
            warpSize,
            new CLAcceleratorCapabilities(),
            GroupCollectiveFeatures.BallotRank);
        bool ballots = false;
        foreach (var block in method.Blocks)
        {
            foreach (var value in block)
                ballots |= value.Value is PredicateBarrier;
        }
        Assert.True(ballots, "no ballot counts");
        CheckRunningLanes(kernel, method, warpSize);
    }

    /// <summary>
    /// The sorts of targets without ballot ranks count the running lanes of the
    /// warp for the total of the 0-bits, which the targets with ballot ranks never
    /// do (the CPU and the OpenCL form of the count are the two that remain, see
    /// <c>LowerWarpCollectives</c>). The lowered sorts compute the results of the
    /// running lanes of full and partial warps.
    /// </summary>
    [Theory]
    [InlineData(nameof(RankKernels.SortInt32), 16, false)]
    [InlineData(nameof(RankKernels.SortInt32), 16, true)]
    [InlineData(nameof(RankKernels.SortDescendingInt32), 32, false)]
    [InlineData(nameof(RankKernels.SortDescendingInt32), 32, true)]
    [InlineData(nameof(RankKernels.SortInt16), 16, false)]
    [InlineData(nameof(RankKernels.SortInt16), 32, true)]
    [InlineData(nameof(RankKernels.SortDescendingUInt8), 16, false)]
    [InlineData(nameof(RankKernels.SortDescendingUInt8), 32, true)]
    public void RunningLaneCount_ComputesTheResultsOfTheRunningLanes(
        string kernelName,
        int warpSize,
        bool openCL)
    {
        var kernel = typeof(RankKernels).GetMethod(kernelName)!;
        var method = Lower(
            kernel,
            warpSize,
            openCL ? new CLAcceleratorCapabilities() : CPUAcceleratorCapabilities.Default,
            GroupCollectiveFeatures.None);

        // The running lane count: a warp ballot, or the sum of 1 of all lanes
        bool counts = false;
        foreach (var block in method.Blocks)
        {
            foreach (var value in block)
            {
                counts |= value.Value is PredicateBarrier
                {
                    PredicateKind: PredicateBarrierPredicateKind.PopCount
                } or WarpReduce { Kind: WarpReduceKind.AllReduce };
                Assert.False(
                    value.Value is PredicateBarrier
                    {
                        PredicateKind: PredicateBarrierPredicateKind.ExclusivePopCount
                    },
                    "ballot ranks without the feature");
            }
        }
        Assert.True(counts, "no running lane count");
        CheckRunningLanes(kernel, method, warpSize);
    }

    /// <summary>
    /// Runs the lowered method with lanes that run, and checks the results.
    /// </summary>
    private static void CheckRunningLanes(
        MethodInfo kernel,
        Method method,
        int warpSize)
    {
        var kernelName = kernel.Name;
        var type = kernel.ReturnType;
        foreach (int lanes in new[] { 1, 3, warpSize / 2 + 1, warpSize - 1, warpSize })
        {
            var inputs = Enumerable.Range(0, lanes)
                .Select(lane => GetInput(type, lane, warpSize))
                .ToArray();
            var expected = GetExpected(kernelName, type, inputs);
            var actual = new WarpSimulator(method, lanes).Run(inputs);
            for (int lane = 0; lane < lanes; ++lane)
            {
                Assert.True(
                    expected[lane] == Normalize(type, actual[lane]),
                    $"{lanes} of {warpSize} lanes: lane {lane} computes " +
                    $"{actual[lane]}, expected {expected[lane]} " +
                    $"(inputs {string.Join(", ", inputs)})");
            }
        }
    }

    /// <summary>
    /// Returns an input of the given type with repeated, negative and large
    /// values.
    /// </summary>
    private static long GetInput(Type type, int lane, int warpSize)
    {
        long value = (lane * 7919L + warpSize * 31L) % 23L - 9L;
        return type == typeof(long)
            ? value * 0x1_0000_0001L
            : type == typeof(byte)
                ? (sbyte)(value * 13)
                : type == typeof(short) ? (short)(value * 3001) : value * 100_003;
    }

    /// <summary>
    /// Returns the value of the given type as the simulator holds it.
    /// </summary>
    private static long Normalize(Type type, long value) =>
        type == typeof(long) ? value
        : type == typeof(byte) ? (sbyte)value
        : type == typeof(short) ? (short)value
        : (int)value;

    /// <summary>
    /// Returns the expected results of the running lanes.
    /// </summary>
    private static long[] GetExpected(string kernelName, Type type, long[] inputs)
    {
        switch (kernelName)
        {
            case nameof(RankKernels.BitCounts):
                var bits = inputs.Select(input => input > 0 ? 1L : 0L).ToArray();
                long total = bits.Sum();
                return [.. Enumerable.Range(0, inputs.Length).Select(lane =>
                    total +
                    bits.Take(lane).Sum() * 64 +
                    bits.Take(lane + 1).Sum() * 4096)];
            case nameof(RankKernels.SortDescendingUInt8):
                return [.. inputs.OrderByDescending(input => (byte)input)];
            case nameof(RankKernels.SortDescendingInt32):
                return [.. inputs.OrderByDescending(input => input)];
            default:
                return [.. inputs.Order().Select(input => Normalize(type, input))];
        }
    }

    /// <summary>
    /// Optimizes the given method and lowers its warp collectives for a target of
    /// the given capabilities and group features with warps of the given size.
    /// </summary>
    private static Method Lower(
        MethodInfo kernel,
        int warpSize,
        AcceleratorCapabilities capabilities,
        GroupCollectiveFeatures features)
    {
        using var helper = new CompilationHelper();
        var properties = new CompilationProperties();
        var specification = new ArchitectureSpecification(
            capabilities,
            warpSize,
            new AcceleratorArchitecture(0, 0),
            SupportsViews: false,
            MaxNumThreadsPerGroup: 1024,
            GroupFeatures: features);
        var lowered = AssertionRecorder.Run(() =>
        {
            var module = helper.CompileToModule(kernel, properties);
            module = properties.OptimizationLevel.CreateTransformer().Apply(
                properties,
                helper.TypeManager,
                module);
            var transformer = Transformer.Create(
                args => new RecognizeCollectiveOps(args),
                args => new LowerWarpCollectives(args, specification));
            return transformer.Apply(properties, helper.TypeManager, module);
        });
        Method? method = null;
        foreach (var candidate in lowered.Methods)
        {
            if (candidate.HasImplementation && candidate.Source == kernel)
                method = candidate;
        }
        Assert.NotNull(method);
        return method;
    }

    /// <summary>
    /// Runs a method of a single block in the running lanes of a warp in lockstep.
    /// </summary>
    private sealed class WarpSimulator(Method method, int lanes)
    {
        private readonly Dictionary<Value, long>[] _results =
            [.. Enumerable.Range(0, lanes).Select(_ => new Dictionary<Value, long>())];

        /// <summary>
        /// The shared slots of the warp by their element index.
        /// </summary>
        private readonly Dictionary<long, long> _memory = [];

        public long[] Run(long[] inputs)
        {
            var block = method.EntryBlock;
            Assert.Equal(BlockTerminationKind.Return, block.TerminationKind);
            foreach (var value in block)
                RunOperation(value, inputs);
            return [.. Enumerable.Range(0, lanes)
                .Select(lane => Evaluate(block.TerminationValue!, lane, inputs))];
        }

        private void RunOperation(Value value, long[] inputs)
        {
            switch (value)
            {
                case PredicateBarrier barrier:
                {
                    Assert.Equal(PredicateBarrierKind.WarpLevel, barrier.Kind);
                    var predicates = Enumerable.Range(0, lanes)
                        .Select(lane => Evaluate(barrier.Predicate, lane, inputs) != 0)
                        .ToArray();
                    for (int lane = 0; lane < lanes; ++lane)
                    {
                        _results[lane][barrier] = barrier.PredicateKind switch
                        {
                            PredicateBarrierPredicateKind.PopCount =>
                                predicates.Count(predicate => predicate),
                            PredicateBarrierPredicateKind.ExclusivePopCount =>
                                predicates.Take(lane).Count(predicate => predicate),
                            _ => throw new NotSupportedException(
                                $"cannot simulate {barrier.PredicateKind}"),
                        };
                    }
                    break;
                }
                case WarpReduce reduce:
                {
                    // The sum of the lanes that run
                    Assert.Equal(WarpReduceKind.AllReduce, reduce.Kind);
                    Assert.Equal(BinaryArithmeticKind.Add, reduce.IntrinsicOp);
                    long sum = Enumerable.Range(0, lanes)
                        .Sum(lane => Evaluate(reduce.Variable, lane, inputs));
                    for (int lane = 0; lane < lanes; ++lane)
                        _results[lane][reduce] = sum;
                    break;
                }
                case Shuffle shuffle:
                {
                    Assert.True(
                        shuffle.Kind is ShuffleKind.Generic or ShuffleKind.Up,
                        $"cannot simulate {shuffle.Kind}");
                    var data = Enumerable.Range(0, lanes)
                        .Select(lane => Evaluate(shuffle.Variable, lane, inputs))
                        .ToArray();
                    for (int lane = 0; lane < lanes; ++lane)
                    {
                        // A lane that does not run holds a stale value: the lane
                        // index of the shuffling lane makes the scatter of the
                        // radix sort match its own lane, so that the result is
                        // right only if the lanes that run are scattered last
                        long source = Evaluate(shuffle.Origin, lane, inputs);
                        if (shuffle.Kind == ShuffleKind.Up)
                            source = lane - source;
                        _results[lane][shuffle] = source >= 0 && source < lanes
                            ? data[source]
                            : lane;
                    }
                    break;
                }
                case Store store:
                {
                    var targets = Enumerable.Range(0, lanes)
                        .Select(lane => Evaluate(store.Target, lane, inputs))
                        .ToArray();
                    var data = Enumerable.Range(0, lanes)
                        .Select(lane => Evaluate(store.Value, lane, inputs))
                        .ToArray();
                    Assert.True(
                        targets.Distinct().Count() == lanes,
                        $"lanes store to the same slot: {string.Join(", ", targets)}");
                    for (int lane = 0; lane < lanes; ++lane)
                        _memory[targets[lane]] = data[lane];
                    break;
                }
                case Load load:
                    for (int lane = 0; lane < lanes; ++lane)
                    {
                        long source = Evaluate(load.Source, lane, inputs);
                        _results[lane][load] = _memory.TryGetValue(
                            source,
                            out long data)
                            ? data
                            : Poison;
                    }
                    break;
                case Barrier barrier:
                    Assert.Equal(BarrierKind.WarpLevel, barrier.Kind);
                    break;
                case MethodCall call:
                    for (int lane = 0; lane < lanes; ++lane)
                    {
                        var target = Assert.IsAssignableFrom<MethodInfo>(
                            call.Target.Source);
                        var parameters = target.GetParameters();
                        var arguments = new object[parameters.Length];
                        for (int i = 0; i < arguments.Length; ++i)
                        {
                            arguments[i] = ToArgument(
                                parameters[i].ParameterType,
                                Evaluate(call.Arguments[i], lane, inputs));
                        }
                        _results[lane][call] =
                            Convert.ToInt64(target.Invoke(null, arguments));
                    }
                    break;
                default:
                    throw new NotSupportedException(
                        $"cannot simulate {value.GetType().Name}");
            }
        }

        private static object ToArgument(Type type, long value) =>
            Type.GetTypeCode(type) switch
            {
                TypeCode.Int32 => (object)(int)value,
                TypeCode.Int64 => (object)value,
                TypeCode.Int16 => (object)(short)value,
                TypeCode.Byte => (object)(byte)value,
                _ => throw new NotSupportedException($"cannot simulate {type}"),
            };

        private long Evaluate(Value value, int lane, long[] inputs)
        {
            var results = _results[lane];
            if (results.TryGetValue(value, out long result))
                return result;
            // The message names the node only: the text of a pure value lists all
            // of its operands, which nest the selects of the whole scatter
            if (value is BasicBlockValue)
            {
                Assert.Fail(
                    $"lane {lane} uses {value.GetType().Name} {value.Id} before " +
                    "it runs");
            }
            result = value switch
            {
                PrimitiveValue primitive =>
                    primitive.BasicValueType == BasicValueType.Int1
                        ? primitive.Int1Value ? 1L : 0L
                        : primitive.Int64Value,
                Parameter { Index: 0 } => inputs[lane],
                SubGroupLaneIndexValue => lane,
                // A single warp: its slots start at the first element of the slots
                SubGroupIndexValue => 0L,
                NewView => 0L,
                LoadElementAddress address =>
                    Evaluate(address.Source, lane, inputs) +
                    Evaluate(address.Offset, lane, inputs),
                BinaryArithmeticValue binary => Truncate(
                    binary.BasicValueType,
                    binary.Kind switch
                    {
                        BinaryArithmeticKind.Add =>
                            Evaluate(binary.Left, lane, inputs) +
                            Evaluate(binary.Right, lane, inputs),
                        BinaryArithmeticKind.Sub =>
                            Evaluate(binary.Left, lane, inputs) -
                            Evaluate(binary.Right, lane, inputs),
                        BinaryArithmeticKind.Mul =>
                            Evaluate(binary.Left, lane, inputs) *
                            Evaluate(binary.Right, lane, inputs),
                        BinaryArithmeticKind.Shl =>
                            Evaluate(binary.Left, lane, inputs) <<
                            (int)Evaluate(binary.Right, lane, inputs),
                        _ => throw new NotSupportedException(
                            $"cannot simulate {binary.Kind}"),
                    }),
                UnaryArithmeticValue { Kind: UnaryArithmeticKind.Not } not =>
                    Evaluate(not.Value, lane, inputs) == 0 ? 1L : 0L,
                CompareValue compare => compare.Kind switch
                {
                    CompareKind.Equal =>
                        Evaluate(compare.Left, lane, inputs) ==
                        Evaluate(compare.Right, lane, inputs),
                    CompareKind.GreaterEqual =>
                        Evaluate(compare.Left, lane, inputs) >=
                        Evaluate(compare.Right, lane, inputs),
                    CompareKind.GreaterThan =>
                        Evaluate(compare.Left, lane, inputs) >
                        Evaluate(compare.Right, lane, inputs),
                    CompareKind.LessEqual =>
                        Evaluate(compare.Left, lane, inputs) <=
                        Evaluate(compare.Right, lane, inputs),
                    _ => throw new NotSupportedException(
                        $"cannot simulate {compare.Kind}"),
                } ? 1L : 0L,
                Predicate predicate =>
                    Evaluate(predicate.Condition, lane, inputs) != 0
                        ? Evaluate(predicate.TrueValue, lane, inputs)
                        : Evaluate(predicate.FalseValue, lane, inputs),
                ConvertValue convert => Truncate(
                    convert.BasicValueType,
                    Evaluate(convert.Value, lane, inputs)),
                _ => throw new NotSupportedException(
                    $"cannot simulate {value.GetType().Name}"),
            };
            results[value] = result;
            return result;
        }

        private static long Truncate(BasicValueType type, long value) =>
            type switch
            {
                BasicValueType.Int1 => value != 0 ? 1 : 0,
                BasicValueType.Int8 => (sbyte)value,
                BasicValueType.Int16 => (short)value,
                BasicValueType.Int32 => (int)value,
                BasicValueType.Int64 => value,
                _ => throw new NotSupportedException($"cannot simulate {type}"),
            };
    }
}
