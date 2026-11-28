// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpCollectiveLoopIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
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
/// Tests that <see cref="LowerWarpCollectives"/> lowers warp reductions and scans
/// without a native function, such as products and bitwise operations on OpenCL,
/// for a warp size unknown at compile time, as on the generic OpenCL target, and
/// that the lowered loops compute the right results for every sub-group size. No
/// local device has OpenCL sub-groups, so the tests run the lowered IR of every
/// lane of a warp on a small simulator of a lockstep warp, which returns a poison
/// value for a shuffle from a lane that does not run and fails on branches that
/// split the warp.
/// </summary>
public sealed class WarpCollectiveLoopIRTests
{
    /// <summary>
    /// Methods compiled directly via <see cref="CompilationHelper"/>. This class
    /// is intentionally outside the <c>ILGPUC.Tests.Kernels</c> namespace so
    /// <see cref="KernelRegistry"/> does not enroll it in the backend test
    /// matrix.
    /// </summary>
    private static class LoopKernels
    {
        private static int Mul(int first, int second) => first * second;

        private static long MulLong(long first, long second) => first * second;

        private static int And(int first, int second) => first & second;

        private static int Or(int first, int second) => first | second;

        private static int Xor(int first, int second) => first ^ second;

        private static long XorLong(long first, long second) => first ^ second;

        public static int WarpReduceMul(int value) => Warp.Reduce(value, Mul);

        public static int WarpAllReduceMul(int value) => Warp.AllReduce(value, Mul);

        public static long WarpAllReduceMulLong(long value) =>
            Warp.AllReduce(value, MulLong);

        public static int WarpAllReduceAnd(int value) => Warp.AllReduce(value, And);

        public static int WarpReduceOr(int value) => Warp.Reduce(value, Or);

        public static int WarpAllReduceXor(int value) => Warp.AllReduce(value, Xor);

        public static long WarpReduceXorLong(long value) =>
            Warp.Reduce(value, XorLong);

        public static int WarpAllReduceMulConstant(int value) =>
            Warp.AllReduce(-1, Mul) + 0 * value;

        public static int WarpAllReduceXorConstant(int value) =>
            Warp.AllReduce(5, Xor) + 0 * value;

        public static int WarpInclusiveScanMul(int value) =>
            Warp.InclusiveScan(value, Mul);

        public static long WarpInclusiveScanXorLong(long value) =>
            Warp.InclusiveScan(value, XorLong);

        public static int WarpInclusiveScanOr(int value) =>
            Warp.InclusiveScan(value, Or);

        public static int WarpExclusiveScanMul(int value) =>
            Warp.ExclusiveScan(value, 1, Mul);

        public static int WarpExclusiveScanAnd(int value) =>
            Warp.ExclusiveScan(value, -1, And);

        public static long WarpExclusiveScanMulLong(long value) =>
            Warp.ExclusiveScan(value, 1L, MulLong);

        // Identities that are not the neutral element of the operation, which
        // the scan applies once to the result of every lane

        public static int WarpExclusiveScanMulIdentity(int value) =>
            Warp.ExclusiveScan(value, 3, Mul);

        public static long WarpExclusiveScanMulLongIdentity(long value) =>
            Warp.ExclusiveScan(value, 7L, MulLong);

        public static int WarpExclusiveScanAndIdentity(int value) =>
            Warp.ExclusiveScan(value, 0x0F0F0F0F, And);

        public static int WarpExclusiveScanOrIdentity(int value) =>
            Warp.ExclusiveScan(value, 0x100, Or);

        public static long WarpExclusiveScanXorLongIdentity(long value) =>
            Warp.ExclusiveScan(value, 5L, XorLong);
    }

    /// <summary>
    /// The sub-groups to simulate: the number of lanes that run and the warp
    /// dimension, which is the number of lanes of the sub-group
    /// (<c>get_sub_group_size</c>) or a larger maximum sub-group size of a short
    /// last sub-group (<c>get_max_sub_group_size</c>). Sizes of 1 to 64 lanes,
    /// some of them no power of two.
    /// </summary>
    private static readonly (int Lanes, int Dimension)[] SubGroups =
    [
        (1, 1), (2, 2), (3, 3), (4, 4), (7, 7), (8, 8), (12, 12), (16, 16),
        (24, 24), (32, 32), (48, 48), (64, 64),
        (1, 16), (5, 8), (13, 16), (19, 32), (33, 64),
    ];

    public static TheoryData<string> Kernels()
    {
        var data = new TheoryData<string>();
        foreach (var method in typeof(LoopKernels)
            .GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            data.Add(method.Name);
        }
        return data;
    }

    /// <summary>
    /// Returns the input of a lane: odd values, so that products are not zero,
    /// with different bits in every lane.
    /// </summary>
    private static long GetInput(int lane, bool is64Bit)
    {
        ulong bits = (ulong)(lane + 1) * 0x9E3779B97F4A7C15UL;
        long value = (long)(bits | 1UL);
        return is64Bit ? value : (int)value;
    }

    /// <summary>
    /// Returns the expected result of every lane, or null for a lane whose result
    /// is undefined (the lanes but the first of a reduction).
    /// </summary>
    private static long?[] GetExpected(string kernelName, long[] inputs, bool is64Bit)
    {
        long Truncate(long value) => is64Bit ? value : (int)value;
        Func<long, long, long> op = kernelName switch
        {
            _ when kernelName.Contains("Mul", StringComparison.Ordinal) =>
                (left, right) => Truncate(left * right),
            _ when kernelName.Contains("And", StringComparison.Ordinal) =>
                (left, right) => left & right,
            _ when kernelName.Contains("Xor", StringComparison.Ordinal) =>
                (left, right) => left ^ right,
            _ => (left, right) => left | right,
        };
        if (kernelName.EndsWith("Constant", StringComparison.Ordinal))
        {
            long constant = kernelName.Contains("Mul", StringComparison.Ordinal)
                ? -1
                : 5;
            inputs = [.. inputs.Select(_ => constant)];
        }

        int n = inputs.Length;
        var result = new long?[n];
        if (kernelName.Contains("Reduce", StringComparison.Ordinal))
        {
            long total = inputs.Aggregate(op);
            if (kernelName.Contains("AllReduce", StringComparison.Ordinal))
                Array.Fill(result, total);
            else
                result[0] = total;
        }
        else if (kernelName.Contains("InclusiveScan", StringComparison.Ordinal))
        {
            long prefix = inputs[0];
            result[0] = prefix;
            for (int i = 1; i < n; ++i)
                result[i] = prefix = op(prefix, inputs[i]);
        }
        else
        {
            // The identity is applied once to the scan from the neutral element
            long neutral = kernelName.Contains("Mul", StringComparison.Ordinal)
                ? 1
                : kernelName.Contains("And", StringComparison.Ordinal) ? -1 : 0;
            long? identity = kernelName switch
            {
                _ when !kernelName.EndsWith("Identity", StringComparison.Ordinal) =>
                    null,
                _ when kernelName.Contains("MulLong", StringComparison.Ordinal) => 7L,
                _ when kernelName.Contains("Mul", StringComparison.Ordinal) => 3L,
                _ when kernelName.Contains("And", StringComparison.Ordinal) =>
                    0x0F0F0F0FL,
                _ when kernelName.Contains("Xor", StringComparison.Ordinal) => 5L,
                _ => 0x100L,
            };
            long prefix = neutral;
            for (int i = 0; i < n; ++i)
            {
                result[i] = identity is long value ? op(value, prefix) : prefix;
                prefix = op(prefix, inputs[i]);
            }
        }
        return result;
    }

    /// <summary>
    /// Lowers the warp collectives of the given method for the generic OpenCL
    /// target, whose warp size is unknown at compile time.
    /// </summary>
    private static Method Lower(string kernelName)
    {
        using var helper = new CompilationHelper();
        var kernel = typeof(LoopKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        var properties = new CompilationProperties();
        var specification = new ArchitectureSpecification(
            new CLAcceleratorCapabilities(),
            WarpSize: null,
            new AcceleratorArchitecture(0, 0),
            SupportsViews: false,
            MaxNumThreadsPerGroup: 1024);
        var lowered = AssertionRecorder.Run(() =>
        {
            var module = helper.CompileToModule(kernel, properties);
            var transformer = Transformer.Create(
                args => new RecognizeCollectiveOps(args),
                args => new LowerWarpCollectives(args, specification));
            return transformer.Apply(properties, helper.TypeManager, module);
        });
        Method? method = null;
        foreach (var candidate in lowered.Methods)
        {
            if (candidate.HasImplementation && candidate.Source?.Name == kernelName)
                method = candidate;
        }
        Assert.NotNull(method);
        return method;
    }

    [Theory]
    [MemberData(nameof(Kernels))]
    public void WarpCollective_UnknownWarpSize_ComputesResultsOfEverySubGroupSize(
        string kernelName)
    {
        var method = Lower(kernelName);
        bool is64Bit = typeof(LoopKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!.ReturnType == typeof(long);
        foreach (var (lanes, dimension) in SubGroups)
        {
            var inputs = Enumerable.Range(0, lanes)
                .Select(lane => GetInput(lane, is64Bit))
                .ToArray();
            var expected = GetExpected(kernelName, inputs, is64Bit);
            var actual = new WarpSimulator(method, lanes, dimension).Run(inputs);
            for (int lane = 0; lane < lanes; ++lane)
            {
                if (expected[lane] is long value)
                {
                    Assert.True(
                        value == actual[lane],
                        $"{lanes} lanes, warp dimension {dimension}: lane {lane} " +
                        $"computes {actual[lane]}, expected {value}");
                }
            }
        }
    }

    /// <summary>
    /// The lowered loops keep native reductions and scans (additions, minimums
    /// and maximums) and the shuffles they consist of, and leave no reduction or
    /// scan without a native function.
    /// </summary>
    [Theory]
    [MemberData(nameof(Kernels))]
    public void WarpCollective_UnknownWarpSize_IsLoweredToALoop(string kernelName)
    {
        var method = Lower(kernelName);
        bool hasLoop = false;
        foreach (var block in method.Blocks)
        {
            foreach (var value in block.Values)
            {
                Assert.False(
                    value is WarpReduce reduce &&
                        reduce.IntrinsicOp != BinaryArithmeticKind.Add ||
                    value is WarpScan,
                    $"{value} is left");
            }
            foreach (var successor in block.Successors)
                hasLoop |= successor == block;
        }
        Assert.True(hasLoop, "no loop");
    }

    /// <summary>
    /// Runs a method in every lane of a warp in lockstep.
    /// </summary>
    private sealed class WarpSimulator(Method method, int lanes, int dimension)
    {
        /// <summary>
        /// The value of a shuffle from a lane that does not run.
        /// </summary>
        private const long Poison = 0x5EEDBAD;

        /// <summary>
        /// The largest number of blocks that the warp runs.
        /// </summary>
        private const int MaxBlocks = 10_000;

        private readonly Dictionary<Value, long>[] _results =
            [.. Enumerable.Range(0, lanes).Select(_ => new Dictionary<Value, long>())];
        private readonly Dictionary<Alloca, long>[] _locals =
            [.. Enumerable.Range(0, lanes).Select(_ => new Dictionary<Alloca, long>())];
        private long[] _inputs = [];

        public long[] Run(long[] inputs)
        {
            _inputs = inputs;
            var block = method.EntryBlock;
            for (int count = 0; count < MaxBlocks; ++count)
            {
                // The pure values of a block may differ from their last run
                foreach (var results in _results)
                {
                    foreach (var pure in results.Keys.OfType<PureValue>().ToArray())
                        results.Remove(pure);
                }

                foreach (var (value, _) in block.BasicBlockValues)
                {
                    Assert.False(value is PhiValue, $"cannot simulate phi {value}");
                    RunOperation(value);
                }

                switch (block.TerminationKind)
                {
                    case BlockTerminationKind.Return:
                        return [.. Enumerable.Range(0, lanes)
                            .Select(lane => Evaluate(block.TerminationValue!, lane))];
                    case BlockTerminationKind.Unconditional:
                        block = block.Successors[0];
                        break;
                    case BlockTerminationKind.Conditional:
                        var conditions = Enumerable.Range(0, lanes)
                            .Select(lane => Evaluate(block.TerminationValue!, lane) != 0)
                            .Distinct()
                            .ToArray();
                        Assert.True(
                            conditions.Length == 1,
                            "the lanes of the warp take different branches");
                        block = block.Successors[conditions[0] ? 0 : 1];
                        break;
                    default:
                        throw new NotSupportedException(
                            $"cannot simulate {block.TerminationKind} terminations");
                }
            }
            throw new InvalidOperationException(
                $"the warp runs more than {MaxBlocks} blocks");
        }

        private void RunOperation(Value value)
        {
            switch (value)
            {
                case Alloca alloca:
                    for (int lane = 0; lane < lanes; ++lane)
                        _results[lane][alloca] = 0;
                    break;
                case Load load:
                    for (int lane = 0; lane < lanes; ++lane)
                    {
                        var alloca = Assert.IsType<Alloca>(load.Source);
                        _results[lane][load] = _locals[lane][alloca];
                    }
                    break;
                case Store store:
                    var stored = Enumerable.Range(0, lanes)
                        .Select(lane => Evaluate(store.Value, lane))
                        .ToArray();
                    for (int lane = 0; lane < lanes; ++lane)
                    {
                        var alloca = Assert.IsType<Alloca>(store.Target);
                        _locals[lane][alloca] = stored[lane];
                    }
                    break;
                case WarpReduce reduce:
                {
                    // The number of running lanes is the only native reduction
                    Assert.Equal(BinaryArithmeticKind.Add, reduce.IntrinsicOp);
                    long total = Enumerable.Range(0, lanes)
                        .Sum(lane => Evaluate(reduce.Variable, lane));
                    for (int lane = 0; lane < lanes; ++lane)
                        _results[lane][reduce] = total;
                    break;
                }
                case Shuffle shuffle:
                {
                    var data = Enumerable.Range(0, lanes)
                        .Select(lane => Evaluate(shuffle.Variable, lane))
                        .ToArray();
                    for (int lane = 0; lane < lanes; ++lane)
                    {
                        long origin = Evaluate(shuffle.Origin, lane);
                        long source = shuffle.Kind switch
                        {
                            ShuffleKind.Down => lane + origin,
                            ShuffleKind.Up => lane - origin,
                            ShuffleKind.Xor => lane ^ origin,
                            _ => origin,
                        };
                        _results[lane][shuffle] = source >= 0 && source < lanes
                            ? data[source]
                            : Poison;
                    }
                    break;
                }
                case Broadcast broadcast:
                {
                    Assert.Equal(BroadcastKind.WarpLevel, broadcast.Kind);
                    long origin = Evaluate(broadcast.Origin, 0);
                    Assert.True(origin >= 0 && origin < lanes, "broadcast origin");
                    long broadcastValue = Evaluate(broadcast.Variable, (int)origin);
                    for (int lane = 0; lane < lanes; ++lane)
                        _results[lane][broadcast] = broadcastValue;
                    break;
                }
                default:
                    throw new NotSupportedException(
                        $"cannot simulate {value.GetType().Name} {value}");
            }
        }

        private long Evaluate(Value value, int lane)
        {
            var results = _results[lane];
            if (results.TryGetValue(value, out long result))
                return result;
            Assert.False(
                value is BasicBlockValue,
                $"lane {lane} uses {value} before it runs");
            result = value switch
            {
                PrimitiveValue primitive =>
                    primitive.BasicValueType == BasicValueType.Int1
                        ? primitive.Int1Value ? 1L : 0L
                        : primitive.Int64Value,
                Parameter parameter when parameter.Index == 0 => _inputs[lane],
                SubGroupLaneIndexValue => lane,
                SubGroupDimensionValue => dimension,
                BinaryArithmeticValue binary => Apply(
                    binary.Kind,
                    binary.BasicValueType,
                    Evaluate(binary.Left, lane),
                    Evaluate(binary.Right, lane)),
                CompareValue compare => Compare(
                    compare.Kind,
                    Evaluate(compare.Left, lane),
                    Evaluate(compare.Right, lane)) ? 1L : 0L,
                Predicate predicate => Evaluate(predicate.Condition, lane) != 0
                    ? Evaluate(predicate.TrueValue, lane)
                    : Evaluate(predicate.FalseValue, lane),
                ConvertValue convert => Truncate(
                    convert.BasicValueType,
                    Evaluate(convert.Value, lane)),
                _ => throw new NotSupportedException(
                    $"cannot simulate {value.GetType().Name} {value}"),
            };
            results[value] = result;
            return result;
        }

        private static long Truncate(BasicValueType type, long value) =>
            type switch
            {
                BasicValueType.Int1 => value != 0 ? 1 : 0,
                BasicValueType.Int32 => (int)value,
                BasicValueType.Int64 => value,
                _ => throw new NotSupportedException($"cannot simulate {type}"),
            };

        private static long Apply(
            BinaryArithmeticKind kind,
            BasicValueType type,
            long left,
            long right) =>
            Truncate(type, kind switch
            {
                BinaryArithmeticKind.Add => left + right,
                BinaryArithmeticKind.Sub => left - right,
                BinaryArithmeticKind.Mul => left * right,
                BinaryArithmeticKind.And => left & right,
                BinaryArithmeticKind.Or => left | right,
                BinaryArithmeticKind.Xor => left ^ right,
                _ => throw new NotSupportedException($"cannot simulate {kind}"),
            });

        private static bool Compare(CompareKind kind, long left, long right) =>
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
