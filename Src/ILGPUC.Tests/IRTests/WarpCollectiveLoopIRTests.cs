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
using ILGPU.RadixSort;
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
/// and warp radix sorts for a warp size unknown at compile time, as on the generic
/// OpenCL target, and that the lowered loops compute the right results for every
/// sub-group size. No local device has OpenCL sub-groups, so the tests run the
/// lowered IR of every lane of a warp on a small simulator of a lockstep warp,
/// which returns a wrong but plausible value for a shuffle from a lane that does
/// not run and fails on branches that split the warp.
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
    /// A radix sort operation without bits to sort, which keeps the order of the
    /// lanes.
    /// </summary>
    private readonly struct ZeroBitsInt32 : IRadixSortOperation<int>
    {
        public static int NumBits => 0;

        public static int DefaultValue => 0;

        public static int ExtractRadixBits(int value, int shift, int bitMask) =>
            (value >> shift) & bitMask;
    }

    /// <summary>
    /// A radix sort without bits to sort, compiled like <see cref="LoopKernels"/>.
    /// </summary>
    private static class ZeroBitsKernels
    {
        public static int WarpRadixSortZeroBitsInt32(int value) =>
            Warp.RadixSort<int, ZeroBitsInt32>(value);
    }

    /// <summary>
    /// Radix sorts compiled directly via <see cref="CompilationHelper"/>, outside
    /// the <c>ILGPUC.Tests.Kernels</c> namespace like <see cref="LoopKernels"/>.
    /// </summary>
    private static class RadixSortKernels
    {
        public static int WarpRadixSortAscendingInt32(int value) =>
            Warp.RadixSort<int, AscendingInt32>(value);

        public static int WarpRadixSortDescendingInt32(int value) =>
            Warp.RadixSort<int, DescendingInt32>(value);

        public static uint WarpRadixSortAscendingUInt32(uint value) =>
            Warp.RadixSort<uint, AscendingUInt32>(value);

        public static long WarpRadixSortAscendingInt64(long value) =>
            Warp.RadixSort<long, AscendingInt64>(value);

        public static int WarpRadixSortsInSequence(int value) =>
            Warp.RadixSort<int, DescendingInt32>(
                Warp.RadixSort<int, AscendingInt32>(value) ^ 0x55);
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

    public static TheoryData<string> RadixSorts()
    {
        var data = new TheoryData<string>();
        foreach (var method in typeof(RadixSortKernels)
            .GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            data.Add(method.Name);
        }
        return data;
    }

    private static MethodInfo GetKernel(string kernelName) =>
        (typeof(LoopKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static) ??
        typeof(RadixSortKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static) ??
        typeof(ZeroBitsKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static))!;

    /// <summary>
    /// Lowers the warp collectives of the given method for the generic OpenCL
    /// target, whose warp size is unknown at compile time.
    /// </summary>
    private static Method Lower(string kernelName)
    {
        using var helper = new CompilationHelper();
        var kernel = GetKernel(kernelName);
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
                    if (value != actual[lane])
                        Assert.Fail(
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
                if (value is WarpReduce reduce &&
                        reduce.IntrinsicOp != BinaryArithmeticKind.Add ||
                    value is WarpScan)
                {
                    Assert.Fail($"{value} is left");
                }
            }
            foreach (var successor in block.Successors)
                hasLoop |= successor == block;
        }
        Assert.True(hasLoop, "no loop");
    }

    /// <summary>
    /// Returns the inputs of the radix sort lanes: different bits in every lane,
    /// negative and positive values, and equal keys in some lanes, as the high
    /// bits of a lane repeat every fifth lane.
    /// </summary>
    private static long GetRadixSortInput(int lane, Type type)
    {
        ulong bits = (ulong)(lane % 5 + 1) * 0x9E3779B97F4A7C15UL ^
            (ulong)(lane * 3 % 7);
        // The IR keeps 32-bit values sign-extended, also unsigned ones
        return type == typeof(long) ? (long)bits : (int)bits;
    }

    /// <summary>
    /// Returns the value of the given type of a value of the simulator.
    /// </summary>
    private static object ToArgument(long value, Type type) =>
        type == typeof(uint) ? (uint)value : Convert.ChangeType(value, type);

    /// <summary>
    /// Returns the sorted values of the running lanes: a stable sort by the bits
    /// that the radix sort operation extracts, from the lowest bit to the highest.
    /// </summary>
    private static long[] SortExpected(
        long[] inputs,
        Type operation,
        Type type)
    {
        var extract = operation.GetMethod("ExtractRadixBits")!;
        int numBits = (int)operation.GetProperty("NumBits")!.GetValue(null)!;
        UInt128 GetKey(long value)
        {
            UInt128 key = 0;
            for (int bit = 0; bit < numBits; ++bit)
            {
                int extracted = (int)extract.Invoke(
                    null,
                    [ToArgument(value, type), bit, 1])!;
                key |= (UInt128)(uint)extracted << bit;
            }
            return key;
        }
        return [.. inputs.OrderBy(GetKey)];
    }

    /// <summary>
    /// A warp radix sort on a warp size unknown at compile time sorts the values of
    /// the running lanes of every sub-group size, also of a short last sub-group
    /// whose warp dimension is larger than its number of lanes.
    /// </summary>
    [Theory]
    [MemberData(nameof(RadixSorts))]
    public void WarpRadixSort_UnknownWarpSize_SortsTheValuesOfEverySubGroupSize(
        string kernelName)
    {
        var method = Lower(kernelName);
        var kernel = GetKernel(kernelName);
        var type = kernel.ReturnType;
        foreach (var (lanes, dimension) in SubGroups)
        {
            var inputs = Enumerable.Range(0, lanes)
                .Select(lane => GetRadixSortInput(lane, type))
                .ToArray();
            long[] expected = kernelName switch
            {
                nameof(RadixSortKernels.WarpRadixSortsInSequence) => SortExpected(
                    [.. SortExpected(inputs, typeof(AscendingInt32), type)
                        .Select(value => (long)((int)value ^ 0x55))],
                    typeof(DescendingInt32),
                    type),
                _ => SortExpected(inputs, GetOperation(kernelName), type),
            };
            var actual = new WarpSimulator(method, lanes, dimension).Run(inputs);
            Assert.True(
                expected.SequenceEqual(actual),
                $"{lanes} lanes, warp dimension {dimension}: sorted " +
                $"[{string.Join(", ", actual)}], expected " +
                $"[{string.Join(", ", expected)}]");
        }
    }

    /// <summary>
    /// A warp radix sort of a key without bits on a warp size unknown at compile
    /// time returns the values of the lanes as they are, instead of sorting them by
    /// the bit 0.
    /// </summary>
    [Fact]
    public void WarpRadixSort_UnknownWarpSize_ZeroBitsKeepsTheLanes()
    {
        const string kernelName = nameof(ZeroBitsKernels.WarpRadixSortZeroBitsInt32);
        var method = Lower(kernelName);
        foreach (var (lanes, dimension) in SubGroups)
        {
            var inputs = Enumerable.Range(0, lanes)
                .Select(lane => (long)(lane * 7 % 5))
                .ToArray();
            var actual = new WarpSimulator(method, lanes, dimension).Run(inputs);
            Assert.True(
                inputs.SequenceEqual(actual),
                $"{lanes} lanes, warp dimension {dimension}: sorted " +
                $"[{string.Join(", ", actual)}], expected " +
                $"[{string.Join(", ", inputs)}]");
        }
    }

    /// <summary>
    /// Returns the radix sort operation of the given kernel.
    /// </summary>
    private static Type GetOperation(string kernelName) =>
        kernelName switch
        {
            nameof(RadixSortKernels.WarpRadixSortAscendingInt32) =>
                typeof(AscendingInt32),
            nameof(RadixSortKernels.WarpRadixSortDescendingInt32) =>
                typeof(DescendingInt32),
            nameof(RadixSortKernels.WarpRadixSortAscendingUInt32) =>
                typeof(AscendingUInt32),
            _ => typeof(AscendingInt64),
        };

    /// <summary>
    /// A warp radix sort on a warp size unknown at compile time is lowered to a
    /// loop over its bits around a loop over the lanes, with native sums only.
    /// </summary>
    [Theory]
    [MemberData(nameof(RadixSorts))]
    public void WarpRadixSort_UnknownWarpSize_IsLoweredToLoops(string kernelName)
    {
        var method = Lower(kernelName);
        int selfLoops = 0;
        bool hasScan = false;
        foreach (var block in method.Blocks)
        {
            foreach (var value in block.Values)
            {
                if (value is WarpRadixSort)
                    Assert.Fail($"{value} is left");
                if (value is WarpReduce
                        { IntrinsicOp: not BinaryArithmeticKind.Add } ||
                    value is WarpScan
                        { IntrinsicOp: not BinaryArithmeticKind.Add })
                {
                    Assert.Fail($"{value} is not native");
                }
                hasScan |= value is WarpScan;
            }
            foreach (var successor in block.Successors)
                selfLoops += successor == block ? 1 : 0;
        }
        Assert.True(hasScan, "no native scan");
        Assert.True(selfLoops >= 1, "no loop over the lanes");
    }

    /// <summary>
    /// Runs a method in every lane of a warp in lockstep.
    /// </summary>
    private sealed class WarpSimulator(Method method, int lanes, int dimension)
    {
        /// <summary>
        /// The index of every shuffle, in the order of their first run.
        /// </summary>
        private readonly Dictionary<Shuffle, int> _shuffles = [];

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
                    if (value is PhiValue)
                        Assert.Fail($"cannot simulate phi {value}");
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
                    // The number of running lanes and the counts of a radix sort
                    // are the only native reductions
                    Assert.Equal(BinaryArithmeticKind.Add, reduce.IntrinsicOp);
                    long total = Enumerable.Range(0, lanes)
                        .Sum(lane => Evaluate(reduce.Variable, lane));
                    for (int lane = 0; lane < lanes; ++lane)
                        _results[lane][reduce] = total;
                    break;
                }
                case WarpScan scan:
                {
                    // The counts of a radix sort are the only native scans
                    Assert.Equal(BinaryArithmeticKind.Add, scan.IntrinsicOp);
                    Assert.Equal(WarpScanKind.Inclusive, scan.Kind);
                    long prefix = 0;
                    for (int lane = 0; lane < lanes; ++lane)
                        _results[lane][scan] = prefix += Evaluate(scan.Variable, lane);
                    break;
                }
                case MethodCall call:
                {
                    // The key extraction of a radix sort, run as its .NET method
                    var target = Assert.IsAssignableFrom<MethodInfo>(call.Target.Source);
                    var parameters = target.GetParameters();
                    for (int lane = 0; lane < lanes; ++lane)
                    {
                        var arguments = new object[call.Arguments.Length];
                        for (int i = 0; i < arguments.Length; ++i)
                        {
                            arguments[i] = ToArgument(
                                Evaluate(call.Arguments[i], lane),
                                parameters[i].ParameterType);
                        }
                        _results[lane][call] = Convert.ToInt64(
                            target.Invoke(null, arguments));
                    }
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
                            : data[GetPoisonLane(shuffle, source)];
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

        /// <summary>
        /// Returns the lane whose value a shuffle from the given lane that does not
        /// run returns: a running lane, which differs between the shuffles of the
        /// same source lane, so that values shuffled together, such as the value of
        /// a lane and its index, do not fit together.
        /// </summary>
        private int GetPoisonLane(Shuffle shuffle, long source)
        {
            if (!_shuffles.TryGetValue(shuffle, out int index))
                _shuffles[shuffle] = index = _shuffles.Count;
            return (int)(((source + index) % lanes + lanes) % lanes);
        }

        private long Evaluate(Value value, int lane)
        {
            var results = _results[lane];
            if (results.TryGetValue(value, out long result))
                return result;
            if (value is BasicBlockValue)
                Assert.Fail($"lane {lane} uses {value} before it runs");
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
