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
using ILGPU.Runtime.Metal;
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
/// Tests that <see cref="LowerGroupCollectives"/> computes the right results for
/// groups with more warps than a warp has lanes, such as 1024 threads in warps
/// of 8 or 16 lanes on OpenCL devices. No local device runs such groups, so the
/// tests run the lowered IR of every thread of a group on a small simulator of
/// lockstep warps and group barriers, which also fails on shared memory accesses
/// out of bounds and on races between warps.
/// </summary>
public sealed class GroupCollectiveSlotCountIRTests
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

        public static int GroupRadixSort(int value) =>
            Group.RadixSort<int, AscendingInt32>(value);

        public static int GroupBarrierPopCount(int value) =>
            Group.BarrierPopCount(value % 3 == 0);

        public static bool GroupBarrierAnd(int value) =>
            Group.BarrierAnd(value != 7);

        public static int GroupBroadcast(int value, int origin) =>
            Group.Broadcast(value, origin);
    }

    /// <summary>
    /// A target to lower for: the warp size of the specification (null if
    /// unknown at compile time), the largest group, and the warp size of the
    /// simulated device.
    /// </summary>
    public sealed record Target(
        string Name,
        int? WarpSize,
        int MaxNumThreadsPerGroup,
        int DeviceWarpSize);

    private static readonly Target[] Targets =
    [
        // OpenCL devices with sub-groups of 4 and 8 lanes: 64 and 128 warps
        new("Warps4Max256", 4, 256, 4),
        new("Warps8Max1024", 8, 1024, 8),
        // The sub-group size the OpenCL backends assume for Intel GPUs
        new("Warps16Max1024", 16, 1024, 16),
        // CUDA and Metal: as many warps as lanes
        new("Warps32Max1024", 32, 1024, 32),
        // A sub-group size unknown at compile time, which the driver picks
        new("UnknownMax512Device8", null, 512, 8),
        new("UnknownMax512Device16", null, 512, 16),
        new("UnknownMax512Device32", null, 512, 32),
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
                data.Add(kernel, target.Name);
        }
        return data;
    }

    /// <summary>
    /// Returns the input of a thread: distinct small values, some negative.
    /// </summary>
    private static int GetInput(int thread) => (thread * 37 + 11) % 101 - 50;

    /// <summary>
    /// Returns the group sizes to simulate: full and partial last warps, the
    /// largest group, and a single warp.
    /// </summary>
    private static int[] GetGroupSizes(string kernelName, Target target)
    {
        int max = target.MaxNumThreadsPerGroup;
        int warp = target.DeviceWarpSize;

        // A radix sort runs a scan for every bit, so it simulates fewer sizes
        int[] sizes = kernelName == nameof(SlotCountKernels.GroupRadixSort)
            ? [max, max - warp - 1, 2 * warp + 1]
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
    private static long?[] GetExpected(string kernelName, int[] inputs, int origin)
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
                for (int i = 0, sum = 0; i < n; ++i)
                    result[i] = sum += inputs[i];
                break;
            case nameof(SlotCountKernels.GroupExclusiveScanAdd):
                for (int i = 0, sum = 0; i < n; sum += inputs[i++])
                    result[i] = sum;
                break;
            case nameof(SlotCountKernels.GroupExclusiveScanMax):
                for (int i = 0, max = int.MinValue; i < n; ++i)
                {
                    result[i] = max;
                    max = Math.Max(max, inputs[i]);
                }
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
            default:
                throw new ArgumentOutOfRangeException(nameof(kernelName));
        }
        return result;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void GroupCollective_ComputesResultsOfGroupsWithManyWarps(
        string kernelName,
        string targetName)
    {
        var target = Targets.Single(t => t.Name == targetName);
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
            : CPUAcceleratorCapabilities.Default;
        var specification = new ArchitectureSpecification(
            capabilities,
            target.WarpSize,
            new AcceleratorArchitecture(0, 0),
            SupportsViews: false,
            target.MaxNumThreadsPerGroup);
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

        foreach (int groupSize in GetGroupSizes(kernelName, target))
        {
            var inputs = Enumerable.Range(0, groupSize).Select(GetInput).ToArray();
            int origin = groupSize * 2 / 3;
            var expected = GetExpected(kernelName, inputs, origin);
            foreach (bool reverseWarps in new[] { false, true })
            {
                var simulator = new GroupSimulator(
                    method,
                    groupSize,
                    target.DeviceWarpSize,
                    specification,
                    reverseWarps);
                var actual = simulator.Run(
                    (thread, parameter) => parameter == 0 ? inputs[thread] : origin);
                for (int thread = 0; thread < groupSize; ++thread)
                {
                    if (expected[thread] is not long value)
                        continue;
                    Assert.True(
                        value == actual[thread],
                        $"group of {groupSize} threads in warps of " +
                        $"{target.DeviceWarpSize}: thread {thread} computed " +
                        $"{actual[thread]} instead of {value}");
                }
            }
        }
    }

    /// <summary>
    /// A shared memory location: an element of a shared global.
    /// </summary>
    private readonly record struct Address(Global Global, long Index);

    /// <summary>
    /// A view of a shared global.
    /// </summary>
    private readonly record struct SharedView(Global Global, long Length);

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
    /// Runs a method without control flow for every thread of a group: the warps
    /// run one after the other between two group barriers, and the lanes of a
    /// warp run in lockstep.
    /// </summary>
    private sealed class GroupSimulator
    {
        private readonly Method _method;
        private readonly int _groupSize;
        private readonly int _warpSize;
        private readonly ArchitectureSpecification _specification;
        private readonly bool _reverseWarps;
        private readonly Dictionary<Value, object>[] _values;
        private readonly Dictionary<Global, long[]> _memory = [];
        private readonly Dictionary<Address, Cell> _cells = [];
        private Func<int, int, long> _parameters = (_, _) => 0;

        public GroupSimulator(
            Method method,
            int groupSize,
            int warpSize,
            ArchitectureSpecification specification,
            bool reverseWarps)
        {
            _method = method;
            _groupSize = groupSize;
            _warpSize = warpSize;
            _specification = specification;
            _reverseWarps = reverseWarps;
            _values = new Dictionary<Value, object>[groupSize];
            for (int i = 0; i < groupSize; ++i)
                _values[i] = [];
        }

        private int NumWarps => (_groupSize + _warpSize - 1) / _warpSize;

        public long[] Run(Func<int, int, long> parameters)
        {
            _parameters = parameters;

            // Collect the values of the blocks, which branch unconditionally
            var operations = new List<Value>();
            var block = _method.EntryBlock;
            while (true)
            {
                foreach (var (value, _) in block.BasicBlockValues)
                    operations.Add(value);
                if (block.TerminationKind == BlockTerminationKind.Return)
                    break;
                Assert.Equal(BlockTerminationKind.Unconditional, block.TerminationKind);
                block = block.Successors[0];
            }
            var returnValue = block.TerminationValue!;

            // Run the warps between two group barriers
            var phase = new List<int>();
            for (int i = 0; i <= operations.Count; ++i)
            {
                if (i < operations.Count && operations[i] is not Barrier)
                {
                    phase.Add(i);
                    continue;
                }
                if (i < operations.Count)
                {
                    Assert.Equal(
                        BarrierKind.GroupLevel,
                        ((Barrier)operations[i]).Kind);
                }

                var warps = Enumerable.Range(0, NumWarps);
                foreach (int warp in _reverseWarps ? warps.Reverse() : warps)
                {
                    foreach (int operation in phase)
                        RunOperation(operations[operation], operation, warp);
                }
                phase.Clear();
                _cells.Clear();
            }

            var results = new long[_groupSize];
            for (int thread = 0; thread < _groupSize; ++thread)
                results[thread] = AsLong(Evaluate(returnValue, thread));
            return results;
        }

        private IEnumerable<int> GetLanes(int warp)
        {
            int first = warp * _warpSize;
            return Enumerable.Range(first, Math.Min(_warpSize, _groupSize - first));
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

        private long Read(Address address, int warp, int thread)
        {
            var cell = GetCell(address);
            Assert.False(
                cell.Writer >= 0 && cell.Writer != warp,
                $"thread {thread} of warp {warp} reads element {address.Index} " +
                $"that warp {cell.Writer} writes between the same barriers");
            Assert.False(
                cell.HasConflictingWrites,
                $"thread {thread} reads element {address.Index}, to which " +
                "threads stored different values between the same barriers");
            cell.Readers.Add(warp);
            return cell.Value;
        }

        private void Write(Address address, long value, int warp, int operation)
        {
            var cell = GetCell(address);
            Assert.False(
                cell.Readers.Any(reader => reader != warp),
                $"warp {warp} writes element {address.Index} that another warp " +
                "reads between the same barriers");
            bool concurrent = cell.Writer >= 0 &&
                (cell.Writer != warp || cell.WriteOperation == operation);
            if (concurrent)
                cell.HasConflictingWrites |= cell.Value != value;
            else
                cell.HasConflictingWrites = false;
            cell.Value = value;
            cell.Writer = warp;
            cell.WriteOperation = operation;
            GetMemory(address.Global)[address.Index] = value;
        }

        private void RunOperation(Value value, int operation, int warp)
        {
            var lanes = GetLanes(warp).ToArray();
            switch (value)
            {
                case Load load:
                    foreach (int thread in lanes)
                    {
                        var address = (Address)Evaluate(load.Source, thread);
                        _values[thread][load] = Read(address, warp, thread);
                    }
                    break;
                case Store store:
                    var stores = lanes.Select(thread => (
                        (Address)Evaluate(store.Target, thread),
                        AsLong(Evaluate(store.Value, thread)))).ToArray();
                    foreach (var (address, stored) in stores)
                        Write(address, stored, warp, operation);
                    break;
                case WarpReduce reduce:
                {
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
                        _values[lanes[i]][reduce] =
                            reduce.Kind == WarpReduceKind.AllReduce || i == 0
                                ? total
                                : 0x5EED;
                    }
                    break;
                }
                case WarpScan scan:
                {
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
                        _values[thread][scan] = scan.Kind == WarpScanKind.Exclusive
                            ? AsLong(prefix!)
                            : inclusive;
                        prefix = inclusive;
                    }
                    break;
                }
                case Shuffle shuffle:
                {
                    Assert.Equal(ShuffleKind.Generic, shuffle.Kind);
                    var data = lanes.ToDictionary(
                        thread => thread - lanes[0],
                        thread => AsLong(Evaluate(shuffle.Variable, thread)));
                    foreach (int thread in lanes)
                    {
                        int source = (int)AsLong(Evaluate(shuffle.Origin, thread));
                        _values[thread][shuffle] = data.TryGetValue(
                            source,
                            out long shuffled) ? shuffled : 0x5EED;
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
                        _values[thread][call] = Convert.ToInt64(result);
                    }
                    break;
                default:
                    throw new NotSupportedException(
                        $"cannot simulate {value.GetType().Name} {value}");
            }
        }

        private object Evaluate(Value value, int thread)
        {
            var values = _values[thread];
            if (values.TryGetValue(value, out var result))
                return result;
            result = value switch
            {
                PrimitiveValue primitive =>
                    primitive.BasicValueType == BasicValueType.Int1
                        ? primitive.Int1Value ? 1L : 0L
                        : primitive.Int64Value,
                Parameter parameter => _parameters(thread, parameter.Index),
                GroupIndexValue => (long)thread,
                GroupDimensionValue => (long)_groupSize,
                SubGroupLaneIndexValue => (long)(thread % _warpSize),
                SubGroupIndexValue => (long)(thread / _warpSize),
                SubGroupDimensionValue => (long)_warpSize,
                BinaryArithmeticValue binary => Apply(
                    binary.Kind,
                    binary.BasicValueType,
                    AsLong(Evaluate(binary.Left, thread)),
                    AsLong(Evaluate(binary.Right, thread))),
                CompareValue compare => Compare(
                    compare.Kind,
                    AsLong(Evaluate(compare.Left, thread)),
                    AsLong(Evaluate(compare.Right, thread))) ? 1L : 0L,
                Predicate predicate => AsLong(Evaluate(predicate.Condition, thread)) != 0
                    ? Evaluate(predicate.TrueValue, thread)
                    : Evaluate(predicate.FalseValue, thread),
                ConvertValue convert => Truncate(
                    convert.BasicValueType,
                    AsLong(Evaluate(convert.Value, thread))),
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
            Assert.True(
                index >= 0 && index < view.Length && index < length,
                $"thread {thread} accesses element {index} of shared memory " +
                $"with {Math.Min(view.Length, length)} elements");
            return new Address(view.Global, index);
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
                BinaryArithmeticKind.Div => left / right,
                BinaryArithmeticKind.Rem => left % right,
                BinaryArithmeticKind.Min => Math.Min(left, right),
                BinaryArithmeticKind.Max => Math.Max(left, right),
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
