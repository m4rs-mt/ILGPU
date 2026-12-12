// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LowerThreadIntrinsicsIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.BasicBlockValues.Construction;
using ILGPUC.IR.PureValues;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Xunit;
using IRModule = ILGPUC.IR.ModuleValues.Module;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Regression tests for <see cref="LowerThreadIntrinsics"/>: built-in
/// (primitive) broadcasts and shuffles must be left unchanged by the pass.
/// Under the converter contract, returning <c>null</c> from a converter
/// deletes the value — the pass must return the same reference instead.
/// A structure collective is split into one collective per field, each with
/// the identity of its field, and a collective on a pointer is rejected with
/// ILGPU1200. Every collective that the pass creates is in the value chain of
/// its block.
/// </summary>
public sealed class LowerThreadIntrinsicsIRTests
{
    /// <summary>
    /// Kernels compiled directly via <see cref="CompilationHelper"/>. This
    /// class is intentionally outside the <c>ILGPUC.Tests.Kernels</c>
    /// namespace so <see cref="KernelRegistry"/> does not enroll it in the
    /// backend test matrix.
    /// </summary>
    private static class RegressionKernels
    {
        /// <summary>
        /// Contains a built-in (Int32) warp shuffle.
        /// </summary>
        public static void BuiltInShuffleKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Warp.Shuffle(data[index], 1);
        }

        /// <summary>
        /// Contains a built-in (Int32) warp broadcast.
        /// </summary>
        public static void BuiltInBroadcastKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Warp.Broadcast(data[index]);
        }

        public static void WarpReduceKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Warp.Reduce(data[index], (x, y) => x + y);
        }

        public static void WarpExclusiveScanKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Warp.ExclusiveScan(data[index], 0, (x, y) => x + y);
        }

        public static void GroupReduceKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Group.Reduce(data[index], 0, (x, y) => x + y);
        }

        public static void GroupAllReduceKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Group.AllReduce(data[index], 0, (x, y) => x + y);
        }

        public static void GroupInclusiveScanKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Group.InclusiveScan(data[index], 0, (x, y) => x + y);
        }

        public static void GroupExclusiveScanKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Group.ExclusiveScan(data[index], 0, (x, y) => x + y);
        }

        public static void ShortWarpBroadcastKernel(
            Index1D index, ArrayView1D<short, Stride1D.Dense> data)
        {
            data[index] = Warp.Broadcast(data[index]);
        }

        public static void ByteWarpShuffleKernel(
            Index1D index, ArrayView1D<byte, Stride1D.Dense> data)
        {
            data[index] = Warp.Shuffle(data[index], 1);
        }

        public static void ShortGroupBroadcastKernel(
            Index1D index, ArrayView1D<short, Stride1D.Dense> data)
        {
            data[index] = Group.Broadcast(data[index], 0);
        }

        public static void ShortWarpReduceKernel(
            Index1D index, ArrayView1D<short, Stride1D.Dense> data)
        {
            data[index] = Warp.Reduce(data[index], (x, y) => Math.Max(x, y));
        }

        public static void SByteWarpInclusiveScanKernel(
            Index1D index, ArrayView1D<sbyte, Stride1D.Dense> data)
        {
            data[index] = Warp.InclusiveScan(data[index], (x, y) => Math.Min(x, y));
        }

        public static void ShortGroupReduceKernel(
            Index1D index, ArrayView1D<short, Stride1D.Dense> data)
        {
            data[index] = Group.Reduce(
                data[index],
                short.MinValue,
                (x, y) => Math.Max(x, y));
        }

        public static void UShortGroupExclusiveScanKernel(
            Index1D index, ArrayView1D<ushort, Stride1D.Dense> data)
        {
            data[index] = Group.ExclusiveScan(
                data[index],
                ushort.MaxValue,
                (x, y) => Math.Min(x, y));
        }

        public static void StructureWarpShuffleKernel(
            Index1D index, ArrayView1D<Triple, Stride1D.Dense> data)
        {
            data[index] = Warp.Shuffle(data[index], 1);
        }

        public static void StructureGroupBroadcastKernel(
            Index1D index, ArrayView1D<Triple, Stride1D.Dense> data)
        {
            data[index] = Group.Broadcast(data[index], 0);
        }

        public static void ShuffleDownKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data, int delta)
        {
            data[index] = Warp.ShuffleDown(data[index], delta);
        }

        public static void ShuffleUpKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data, int delta)
        {
            data[index] = Warp.ShuffleUp(data[index], delta);
        }

        public static void ShuffleXorKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data, int mask)
        {
            data[index] = Warp.ShuffleXor(data[index], mask);
        }

        public static void ShuffleLaneKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data, int sourceLane)
        {
            data[index] = Warp.Shuffle(data[index], sourceLane);
        }

        public static void ShuffleXorOutOfWarpKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Warp.ShuffleXor(data[index], 1024);
        }

        public static void ShuffleLaneOutOfWarpKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Warp.Shuffle(data[index], 1024);
        }

        public static void ShuffleXorInWarpKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Warp.ShuffleXor(data[index], 1);
        }

        public static void StructureShuffleDownKernel(
            Index1D index, ArrayView1D<Triple, Stride1D.Dense> data, int delta)
        {
            data[index] = Warp.ShuffleDown(data[index], delta);
        }

        public static void StructureShuffleXorKernel(
            Index1D index, ArrayView1D<Triple, Stride1D.Dense> data, int mask)
        {
            data[index] = Warp.ShuffleXor(data[index], mask);
        }
    }

    /// <summary>
    /// The specification the tests of collectives without shuffles whose source
    /// lane could lie outside the warp lower with.
    /// </summary>
    private static readonly ArchitectureSpecification DefaultSpecification =
        CreateSpecification(BackendType.CPU);

    /// <summary>
    /// Creates the specification of the backend of the given type, with the
    /// warp size of the backend or the given one.
    /// </summary>
    /// <param name="type">The backend type.</param>
    /// <param name="warpSize">
    /// The warp size to specify instead of the one of the backend.
    /// </param>
    /// <param name="unknownWarpSize">True to specify no warp size.</param>
    private static ArchitectureSpecification CreateSpecification(
        BackendType type,
        int? warpSize = null,
        bool unknownWarpSize = false)
    {
        var backend = CompilationHelper.CreateBackend(type);
        return new ArchitectureSpecification(
            backend.Capabilities,
            unknownWarpSize ? null : warpSize ?? backend.CurrentWarpSize,
            new AcceleratorArchitecture(0, 0),
            SupportsViews: false,
            MaxNumThreadsPerGroup: 1024);
    }

    /// <summary>
    /// A structure with a field of each width class: one the collectives
    /// exchange as it is, one of 64 bits and one they widen to 32 bits.
    /// </summary>
    public struct Triple
    {
        public int X;
        public long Y;
        public short Z;
    }

    /// <summary>
    /// The identity of each field of the structure collectives built by
    /// <see cref="StructureCollectives"/>.
    /// </summary>
    private static readonly long[] FieldIdentities = [3, 5, -7];

    /// <summary>
    /// Turns every <see cref="WarpScan"/>, <see cref="GroupReduce"/> and
    /// <see cref="GroupScan"/> with an identity into an <c>Add</c> collective of
    /// the same kind over a structure <c>{ int, long, short }</c> of its value,
    /// with the identity <c>{ 3, 5, -7 }</c>, and returns the sum of the fields of
    /// the result. The frontend never builds a structure collective with a
    /// recognized operation, so this pass stands in for one.
    /// </summary>
    private sealed class StructureCollectives(TransformationArgs args) :
        Transformation(args)
    {
        protected override void OnMap(ModuleTransform transform)
        {
            base.OnMap(transform);

            // Each converter creates the structure collective as an operand of
            // the field it returns, which only a deferred mapping places in the
            // block
            DeferBlockValueMapping = true;
            MapBasicBlockValue<WarpScan>(static (transform, value) =>
                value.Identity is null
                ? value
                : GetSum(transform, value, transform.CreateWarpScan(
                    value.Location,
                    CreateStructure(transform, value),
                    BinaryArithmeticKind.Add,
                    ArithmeticFlags.None,
                    value.Kind,
                    CreateIdentity(transform, value))));
            MapBasicBlockValue<GroupReduce>(static (transform, value) =>
                GetSum(transform, value, transform.CreateGroupReduce(
                    value.Location,
                    CreateStructure(transform, value),
                    BinaryArithmeticKind.Add,
                    ArithmeticFlags.None,
                    value.Kind,
                    CreateIdentity(transform, value))));
            MapBasicBlockValue<GroupScan>(static (transform, value) =>
                GetSum(transform, value, transform.CreateGroupScan(
                    value.Location,
                    CreateStructure(transform, value),
                    BinaryArithmeticKind.Add,
                    ArithmeticFlags.None,
                    value.Kind,
                    CreateIdentity(transform, value))));
        }

        private static Value CreateStructure(
            BasicBlockTransform transform,
            ThreadValue value)
        {
            var variable = transform.Rewrite(value.Variable);
            var builder = transform.CreateDynamicStructure(value.Location, 3);
            builder.Add(variable);
            builder.Add(transform.CreateConvert(
                value.Location,
                variable,
                BasicValueType.Int64));
            builder.Add(transform.CreateConvert(
                value.Location,
                variable,
                BasicValueType.Int16));
            return builder.Seal();
        }

        private static Value CreateIdentity(
            BasicBlockTransform transform,
            ThreadValue value)
        {
            var builder = transform.CreateDynamicStructure(value.Location, 3);
            builder.Add(transform.CreatePrimitiveValue(
                value.Location,
                (int)FieldIdentities[0]));
            builder.Add(transform.CreatePrimitiveValue(
                value.Location,
                FieldIdentities[1]));
            builder.Add(transform.CreatePrimitiveValue(
                value.Location,
                (short)FieldIdentities[2]));
            return builder.Seal();
        }

        private static Value? GetSum(
            BasicBlockTransform transform,
            ThreadValue value,
            Value? collective)
        {
            var location = value.Location;
            var sum = transform.CreateGetField(location, collective, new FieldSpan(0));
            for (int i = 1; i < FieldIdentities.Length; ++i)
            {
                var field = transform.CreateGetField(
                    location,
                    collective,
                    new FieldSpan(i));
                sum = transform.CreateArithmetic(
                    location,
                    sum,
                    transform.CreateConvert(location, field, BasicValueType.Int32),
                    BinaryArithmeticKind.Add);
            }
            return sum;
        }
    }

    /// <summary>
    /// Turns every <see cref="WarpReduce"/>, <see cref="WarpScan"/>,
    /// <see cref="GroupReduce"/> and <see cref="GroupScan"/> into an <c>Add</c>
    /// collective of the same kind over its value as a pointer, with its identity
    /// as a pointer, and returns the result as an integer. The frontend never
    /// builds a pointer collective with a recognized operation, as C# has no
    /// such operation on two pointers, so this pass stands in for one.
    /// </summary>
    private sealed class PointerCollectives(TransformationArgs args) :
        Transformation(args)
    {
        protected override void OnMap(ModuleTransform transform)
        {
            base.OnMap(transform);

            // Each converter creates the pointer collective as an operand of
            // the cast it returns, which only a deferred mapping places in the
            // block
            DeferBlockValueMapping = true;
            MapBasicBlockValue<WarpReduce>(static (transform, value) =>
                GetInteger(transform, value, transform.CreateWarpReduce(
                    value.Location,
                    GetPointer(transform, value.Variable),
                    BinaryArithmeticKind.Add,
                    ArithmeticFlags.None,
                    value.Kind)));
            MapBasicBlockValue<WarpScan>(static (transform, value) =>
                GetInteger(transform, value, transform.CreateWarpScan(
                    value.Location,
                    GetPointer(transform, value.Variable),
                    BinaryArithmeticKind.Add,
                    ArithmeticFlags.None,
                    value.Kind,
                    GetPointer(transform, value.Identity))));
            MapBasicBlockValue<GroupReduce>(static (transform, value) =>
                GetInteger(transform, value, transform.CreateGroupReduce(
                    value.Location,
                    GetPointer(transform, value.Variable),
                    BinaryArithmeticKind.Add,
                    ArithmeticFlags.None,
                    value.Kind,
                    GetPointer(transform, value.Identity))));
            MapBasicBlockValue<GroupScan>(static (transform, value) =>
                GetInteger(transform, value, transform.CreateGroupScan(
                    value.Location,
                    GetPointer(transform, value.Variable),
                    BinaryArithmeticKind.Add,
                    ArithmeticFlags.None,
                    value.Kind,
                    GetPointer(transform, value.Identity))));
        }

        private static Value? GetPointer(
            BasicBlockTransform transform,
            Value? value) =>
            value is null
            ? null
            : transform.CreateIntAsPointerCast(
                value.Location,
                transform.Rewrite(value));

        private static Value? GetInteger(
            BasicBlockTransform transform,
            ThreadValue value,
            Value? collective) =>
            transform.CreatePointerAsIntCast(
                value.Location,
                collective,
                value.BasicValueType);
    }

    /// <summary>
    /// Counts values of type <typeparamref name="T"/> across all implemented
    /// methods of the given module.
    /// </summary>
    private static int CountValues<T>(IRModule module)
        where T : class
    {
        int count = 0;
        foreach (var method in module.Methods)
        {
            if (!method.HasImplementation)
                continue;
            foreach (var block in method.Blocks)
            {
                foreach (var (value, _) in block.BasicBlockValues)
                {
                    if (value is T)
                        ++count;
                }
            }
        }
        return count;
    }

    /// <summary>
    /// Compiles the given kernel, applies <see cref="LowerThreadIntrinsics"/>
    /// in isolation, and returns the number of <typeparamref name="T"/>
    /// values before and after the pass.
    /// </summary>
    private static (int Before, int After) ApplyPass<T>(string kernelName)
        where T : class
    {
        using var helper = new CompilationHelper();
        var kernel = typeof(RegressionKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;

        var properties = new CompilationProperties();
        var module = helper.CompileToModule(kernel, properties);
        int before = CountValues<T>(module);

        var transformer = Transformer.Create(
            static args => new LowerThreadIntrinsics(args, DefaultSpecification));
        var transformed = transformer.Apply(
            properties, helper.TypeManager, module);
        int after = CountValues<T>(transformed);

        return (before, after);
    }

    /// <summary>
    /// Returns the variable and the identity of a collective with an identity.
    /// </summary>
    private static (Value Variable, Value? Identity)? GetCollective(Value value) =>
        value switch
        {
            WarpScan scan => (scan.Variable, scan.Identity),
            GroupReduce reduce => (reduce.Variable, reduce.Identity),
            GroupScan scan => (scan.Variable, scan.Identity),
            _ => null,
        };

    /// <summary>
    /// Returns the collectives with an identity that the values of the kernel of
    /// the given module use, directly or through their operands.
    /// </summary>
    private static List<(Value Variable, Value? Identity)> GetCollectives(
        IRModule module,
        string kernelName)
    {
        var collectives = new List<(Value Variable, Value? Identity)>();
        var visited = new HashSet<Value>();
        var worklist = new Stack<Value>();
        foreach (var method in module.Methods)
        {
            if (!method.HasImplementation || method.Source?.Name != kernelName)
                continue;
            foreach (var block in method.Blocks)
            {
                foreach (var (value, _) in block.BasicBlockValues)
                    worklist.Push(value);
            }
        }
        while (worklist.TryPop(out var value))
        {
            if (!visited.Add(value))
                continue;
            if (GetCollective(value) is { } collective)
                collectives.Add(collective);
            foreach (var operand in value.Values)
                worklist.Push(operand);
        }
        return collectives;
    }

    /// <summary>
    /// Returns the thread values of the kernel of the given module that are in
    /// the value chains of its blocks, and those that its values use, directly
    /// or through pure values, without being in any value chain.
    /// </summary>
    private static (int Linked, List<Value> Unlinked) GetThreadValueLinks(
        IRModule module,
        string kernelName)
    {
        var linked = new HashSet<Value>();
        var worklist = new Stack<Value>();
        foreach (var method in module.Methods)
        {
            if (!method.HasImplementation || method.Source?.Name != kernelName)
                continue;
            foreach (var block in method.Blocks)
            {
                foreach (var (value, _) in block.BasicBlockValues)
                {
                    linked.Add(value);
                    worklist.Push(value);
                }
                if (block.TerminationValue is { } terminationValue)
                    worklist.Push(terminationValue);
            }
        }

        int numLinked = 0;
        foreach (var value in linked)
        {
            if (value is ThreadValue)
                ++numLinked;
        }

        var unlinked = new List<Value>();
        var visited = new HashSet<Value>();
        while (worklist.TryPop(out var value))
        {
            if (!visited.Add(value))
                continue;
            if (value is ThreadValue && !linked.Contains(value))
                unlinked.Add(value);
            foreach (var operand in value.Values)
                worklist.Push(operand);
        }
        return (numLinked, unlinked);
    }

    /// <summary>
    /// Asserts that every thread value of the kernel of the given module is in
    /// the value chain of a block, and that there are the given number of them.
    /// </summary>
    private static void AssertThreadValuesLinked(
        IRModule module,
        string kernelName,
        int expectedCount)
    {
        var (linked, unlinked) = GetThreadValueLinks(module, kernelName);
        Assert.True(
            unlinked.Count == 0,
            "Thread values outside the value chains: " + string.Join(", ", unlinked));
        Assert.Equal(expectedCount, linked);
    }

    /// <summary>
    /// A collective of a value below 32 bits is lowered to a collective of the
    /// widened value, of which the pass returns the narrowing; a collective of a
    /// structure is lowered to one collective per field, of which the pass
    /// returns the structure. Either result is a pure value that uses the new
    /// collectives, which must still be placed in the block of the collective.
    /// </summary>
    [Theory]
    [InlineData(nameof(RegressionKernels.ShortWarpBroadcastKernel), 1)]
    [InlineData(nameof(RegressionKernels.ByteWarpShuffleKernel), 1)]
    [InlineData(nameof(RegressionKernels.ShortGroupBroadcastKernel), 1)]
    [InlineData(nameof(RegressionKernels.ShortWarpReduceKernel), 1)]
    [InlineData(nameof(RegressionKernels.SByteWarpInclusiveScanKernel), 1)]
    [InlineData(nameof(RegressionKernels.ShortGroupReduceKernel), 1)]
    [InlineData(nameof(RegressionKernels.UShortGroupExclusiveScanKernel), 1)]
    [InlineData(nameof(RegressionKernels.StructureWarpShuffleKernel), 3)]
    [InlineData(nameof(RegressionKernels.StructureGroupBroadcastKernel), 3)]
    public void LoweredCollective_IsInValueChain(string kernelName, int numCollectives)
    {
        using var helper = new CompilationHelper();
        var kernel = typeof(RegressionKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;

        var properties = new CompilationProperties();
        var module = helper.CompileToModule(kernel, properties);
        AssertThreadValuesLinked(module, kernelName, 1);

        var transformer = Transformer.Create(
            static args => new LowerThreadIntrinsics(args, DefaultSpecification));
        var transformed = transformer.Apply(
            properties, helper.TypeManager, module);
        AssertThreadValuesLinked(transformed, kernelName, numCollectives);
    }

    [Theory]
    [InlineData(nameof(RegressionKernels.WarpExclusiveScanKernel))]
    [InlineData(nameof(RegressionKernels.GroupReduceKernel))]
    [InlineData(nameof(RegressionKernels.GroupAllReduceKernel))]
    [InlineData(nameof(RegressionKernels.GroupInclusiveScanKernel))]
    [InlineData(nameof(RegressionKernels.GroupExclusiveScanKernel))]
    public void StructureCollective_IsInValueChain(string kernelName)
    {
        using var helper = new CompilationHelper();
        var kernel = typeof(RegressionKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;

        // A structure { int, long, short } is lowered to one collective per
        // field, the one of the short field widened to 32 bits
        var properties = new CompilationProperties();
        var module = helper.CompileToModule(kernel, properties);
        var transformer = Transformer.Create(
            static args => new StructureCollectives(args),
            static args => new LowerThreadIntrinsics(args, DefaultSpecification));
        var transformed = transformer.Apply(
            properties, helper.TypeManager, module);
        AssertThreadValuesLinked(transformed, kernelName, FieldIdentities.Length);
    }

    [Theory]
    [InlineData(nameof(RegressionKernels.WarpExclusiveScanKernel))]
    [InlineData(nameof(RegressionKernels.GroupReduceKernel))]
    [InlineData(nameof(RegressionKernels.GroupAllReduceKernel))]
    [InlineData(nameof(RegressionKernels.GroupInclusiveScanKernel))]
    [InlineData(nameof(RegressionKernels.GroupExclusiveScanKernel))]
    public void StructureCollective_GetsIdentityOfEachField(string kernelName)
    {
        using var helper = new CompilationHelper();
        var kernel = typeof(RegressionKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;

        var properties = new CompilationProperties();
        var module = helper.CompileToModule(kernel, properties);
        Assert.Single(GetCollectives(module, kernelName));

        var transformer = Transformer.Create(
            static args => new StructureCollectives(args),
            static args => new LowerThreadIntrinsics(args, DefaultSpecification));
        var transformed = transformer.Apply(
            properties, helper.TypeManager, module);

        // One collective per field, each with the identity of its field,
        // widened to 32 bits with the variable for the short field
        var collectives = GetCollectives(transformed, kernelName);
        Assert.Equal(FieldIdentities.Length, collectives.Count);
        var identities = new List<long>();
        foreach (var (variable, identity) in collectives)
        {
            Assert.NotNull(identity);
            Assert.Equal(variable.Type, identity.Type);
            identities.Add(Assert.IsType<PrimitiveValue>(identity).RawValue);
        }
        identities.Sort();
        Assert.Equal([-7, 3, 5], identities);
    }

    [Theory]
    [InlineData(nameof(RegressionKernels.WarpReduceKernel), "Warp.Reduce")]
    [InlineData(
        nameof(RegressionKernels.WarpExclusiveScanKernel),
        "Warp.ExclusiveScan")]
    [InlineData(nameof(RegressionKernels.GroupReduceKernel), "Group.Reduce")]
    [InlineData(
        nameof(RegressionKernels.GroupInclusiveScanKernel),
        "Group.InclusiveScan")]
    public void PointerCollective_IsRejected(string kernelName, string collective)
    {
        using var helper = new CompilationHelper();
        var kernel = typeof(RegressionKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;

        var properties = new CompilationProperties();
        var module = helper.CompileToModule(kernel, properties);

        // A pointer has the basic value type of an integer, but no operation
        // combines two addresses
        var transformer = Transformer.Create(
            static args => new PointerCollectives(args),
            static args => new LowerThreadIntrinsics(args, DefaultSpecification));
        var exception = Assert.Throws<KernelCompilationException>(
            () => transformer.Apply(properties, helper.TypeManager, module));
        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Equal(
            $"{collective} does not support values of type 'void*'. " +
            "Only primitive types and structures of primitive types can be " +
            "broadcast, shuffled, reduced or scanned.",
            exception.Message);
    }

    /// <summary>
    /// Replaces every <see cref="GroupReduce"/> with one whose identity is a
    /// short, while its value is an int.
    /// </summary>
    private sealed class MismatchedIdentity(TransformationArgs args) :
        Transformation(args)
    {
        protected override void OnMap(ModuleTransform transform)
        {
            base.OnMap(transform);

            MapBasicBlockValue<GroupReduce>(static (transform, value) =>
                transform.CreateGroupReduce(
                    value.Location,
                    transform.Rewrite(value.Variable),
                    BinaryArithmeticKind.Add,
                    ArithmeticFlags.None,
                    value.Kind,
                    transform.CreatePrimitiveValue(value.Location, (short)-7)));
        }
    }

    [Fact]
    public void MismatchedIdentity_IsRejectedWhenBuilt()
    {
        using var helper = new CompilationHelper();
        var kernel = typeof(RegressionKernels).GetMethod(
            nameof(RegressionKernels.GroupReduceKernel),
            BindingFlags.Public | BindingFlags.Static)!;

        var properties = new CompilationProperties();
        var module = helper.CompileToModule(kernel, properties);

        // The lowering splits and widens the identity together with the value,
        // so every collective is built with an identity of the value's type
        var transformer = Transformer.Create(
            static args => new MismatchedIdentity(args));
        var exception = Assert.ThrowsAny<Exception>(
            () => transformer.Apply(properties, helper.TypeManager, module));
        Assert.Contains(
            "does not have the type",
            exception.ToString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public void BuiltInShuffle_SurvivesLowerThreadIntrinsics()
    {
        var (before, after) = ApplyPass<Shuffle>(
            nameof(RegressionKernels.BuiltInShuffleKernel));

        // The kernel must actually contain a built-in shuffle...
        Assert.True(before > 0, "expected a Shuffle value in the raw module");
        // ...and the pass must leave it unchanged instead of deleting it.
        Assert.Equal(before, after);
    }

    [Fact]
    public void BuiltInBroadcast_SurvivesLowerThreadIntrinsics()
    {
        var (before, after) = ApplyPass<Broadcast>(
            nameof(RegressionKernels.BuiltInBroadcastKernel));

        Assert.True(before > 0, "expected a Broadcast value in the raw module");
        Assert.Equal(before, after);
    }

    #region Shuffles whose source lane lies outside the warp

    /// <summary>
    /// Compiles the given kernel, lowers it with the given specification and
    /// returns the values reachable from its blocks.
    /// </summary>
    private static List<Value> LowerShuffles(
        string kernelName,
        ArchitectureSpecification specification)
    {
        using var helper = new CompilationHelper();
        var kernel = typeof(RegressionKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;

        var properties = new CompilationProperties();
        var module = helper.CompileToModule(kernel, properties);
        var transformer = Transformer.Create(
            args => new LowerThreadIntrinsics(args, specification));
        var lowered = transformer.Apply(properties, helper.TypeManager, module);

        var values = new List<Value>();
        var visited = new HashSet<Value>();
        var worklist = new Stack<Value>();
        foreach (var method in lowered.Methods)
        {
            if (!method.HasImplementation || method.Source?.Name != kernelName)
                continue;
            foreach (var block in method.Blocks)
            {
                foreach (var (value, _) in block.BasicBlockValues)
                    worklist.Push(value);
                if (block.TerminationValue is { } terminationValue)
                    worklist.Push(terminationValue);
            }
        }
        while (worklist.TryPop(out var value))
        {
            if (!visited.Add(value))
                continue;
            values.Add(value);
            foreach (var operand in value.Values)
                worklist.Push(operand);
        }
        return values;
    }

    /// <summary>
    /// Returns the values of the given type.
    /// </summary>
    private static List<T> Of<T>(List<Value> values)
        where T : Value =>
        values.OfType<T>().ToList();

    /// <summary>
    /// Returns the predicates that select the result of a shuffle.
    /// </summary>
    private static List<Predicate> GetResultSelects(List<Value> values) =>
        values.OfType<Predicate>().Where(p => p.TrueValue is Shuffle).ToList();

    /// <summary>
    /// Asserts that the condition compares the given operand with the warp
    /// dimension, which is a constant if the warp size is known.
    /// </summary>
    private static CompareValue AssertInWarp(
        Value condition,
        CompareKind kind,
        int? warpSize)
    {
        var compare = Assert.IsType<CompareValue>(condition);
        Assert.Equal(kind, compare.Kind);
        if (warpSize is int size)
            Assert.Equal(size, (int)Assert.IsType<PrimitiveValue>(compare.Right).RawValue);
        else
            Assert.IsType<SubGroupDimensionValue>(compare.Right);
        return compare;
    }

    /// <summary>
    /// The native down and up shuffles of CUDA, ROCm and Metal return the own
    /// value of a lane whose source lane lies outside the warp, while those of
    /// OpenCL and the CPU do not: the result is selected there only.
    /// </summary>
    [Theory]
    [InlineData(nameof(RegressionKernels.ShuffleDownKernel), BackendType.OpenCL, true)]
    [InlineData(nameof(RegressionKernels.ShuffleDownKernel), BackendType.CPU, true)]
    [InlineData(nameof(RegressionKernels.ShuffleDownKernel), BackendType.Cuda, false)]
    [InlineData(nameof(RegressionKernels.ShuffleDownKernel), BackendType.ROCm, false)]
    [InlineData(nameof(RegressionKernels.ShuffleDownKernel), BackendType.Metal, false)]
    [InlineData(nameof(RegressionKernels.ShuffleUpKernel), BackendType.OpenCL, true)]
    [InlineData(nameof(RegressionKernels.ShuffleUpKernel), BackendType.CPU, true)]
    [InlineData(nameof(RegressionKernels.ShuffleUpKernel), BackendType.Cuda, false)]
    [InlineData(nameof(RegressionKernels.ShuffleUpKernel), BackendType.ROCm, false)]
    [InlineData(nameof(RegressionKernels.ShuffleUpKernel), BackendType.Metal, false)]
    public void ShuffleDownUp_SelectsOwnValueOnlyWhereNativeShuffleDoesNot(
        string kernelName,
        BackendType type,
        bool selects)
    {
        var specification = CreateSpecification(type);
        var values = LowerShuffles(kernelName, specification);
        var shuffle = Assert.Single(Of<Shuffle>(values));
        if (!selects)
        {
            Assert.Empty(GetResultSelects(values));
            return;
        }

        // Every lane shuffles, and only the result is selected: the own value
        // when the lane plus or minus the delta lies outside the warp
        var select = Assert.Single(GetResultSelects(values));
        Assert.Same(shuffle, select.TrueValue);
        Assert.Same(shuffle.Variable, select.FalseValue);
        if (shuffle.Kind == ShuffleKind.Down)
        {
            var compare = AssertInWarp(
                select.Condition,
                CompareKind.LessThan,
                specification.WarpSize);
            var sum = Assert.IsType<BinaryArithmeticValue>(compare.Left);
            Assert.Equal(BinaryArithmeticKind.Add, sum.Kind);
            Assert.IsType<SubGroupLaneIndexValue>(sum.Left);
            Assert.Same(shuffle.Origin, sum.Right);
        }
        else
        {
            // The source lane, the lane minus the delta, lies in the warp if the
            // lane is at least the delta
            Assert.Equal(ShuffleKind.Up, shuffle.Kind);
            var compare = Assert.IsType<CompareValue>(select.Condition);
            Assert.Equal(CompareKind.GreaterEqual, compare.Kind);
            Assert.IsType<SubGroupLaneIndexValue>(compare.Left);
            Assert.Same(shuffle.Origin, compare.Right);
        }
    }

    /// <summary>
    /// Without a known warp size, the condition compares with the warp
    /// dimension as a value.
    /// </summary>
    [Fact]
    public void ShuffleDown_WithoutWarpSize_ComparesWithWarpDimension()
    {
        var specification = CreateSpecification(
            BackendType.OpenCL,
            unknownWarpSize: true);
        var values = LowerShuffles(
            nameof(RegressionKernels.ShuffleDownKernel),
            specification);
        var select = Assert.Single(GetResultSelects(values));
        AssertInWarp(select.Condition, CompareKind.LessThan, null);
    }

    /// <summary>
    /// For a power-of-two warp size, a mask outside the warp becomes 0, which
    /// makes the shuffle read the own lane, and the mask is selected, not the
    /// result.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.CPU)]
    public void ShuffleXor_PowerOfTwoWarp_SelectsMask(BackendType type)
    {
        var specification = CreateSpecification(type);
        var values = LowerShuffles(
            nameof(RegressionKernels.ShuffleXorKernel),
            specification);
        var shuffle = Assert.Single(Of<Shuffle>(values));
        Assert.Empty(GetResultSelects(values));

        var origin = Assert.IsType<Predicate>(shuffle.Origin);
        Assert.Equal(0, Assert.IsType<PrimitiveValue>(origin.FalseValue).RawValue);
        var compare = AssertInWarp(
            origin.Condition,
            CompareKind.LessThan,
            specification.WarpSize);
        Assert.True(compare.IsUnsignedOrUnordered);
        Assert.Same(origin.TrueValue, compare.Left);
    }

    /// <summary>
    /// For a warp size that is not a power of two or not known, the source lane
    /// of a xor shuffle depends on the lane, so its result is selected.
    /// </summary>
    [Theory]
    [InlineData(24)]
    [InlineData(null)]
    public void ShuffleXor_OtherWarpSize_SelectsResult(int? warpSize)
    {
        var specification = CreateSpecification(
            BackendType.OpenCL,
            warpSize,
            unknownWarpSize: warpSize is null);
        var values = LowerShuffles(
            nameof(RegressionKernels.ShuffleXorKernel),
            specification);
        var shuffle = Assert.Single(Of<Shuffle>(values));
        Assert.IsNotType<Predicate>(shuffle.Origin);

        var select = Assert.Single(GetResultSelects(values));
        Assert.Same(shuffle, select.TrueValue);
        Assert.Same(shuffle.Variable, select.FalseValue);
        var compare = AssertInWarp(
            select.Condition,
            CompareKind.LessThan,
            warpSize);
        Assert.True(compare.IsUnsignedOrUnordered);
        var sourceLane = Assert.IsType<BinaryArithmeticValue>(compare.Left);
        Assert.Equal(BinaryArithmeticKind.Xor, sourceLane.Kind);
    }

    /// <summary>
    /// A generic shuffle with a source lane outside the warp reads the own lane.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.CPU)]
    public void ShuffleLane_SelectsOwnLane(BackendType type)
    {
        var specification = CreateSpecification(type);
        var values = LowerShuffles(
            nameof(RegressionKernels.ShuffleLaneKernel),
            specification);
        var shuffle = Assert.Single(Of<Shuffle>(values));
        Assert.Empty(GetResultSelects(values));

        var origin = Assert.IsType<Predicate>(shuffle.Origin);
        Assert.IsType<SubGroupLaneIndexValue>(origin.FalseValue);
        var compare = AssertInWarp(
            origin.Condition,
            CompareKind.LessThan,
            specification.WarpSize);
        Assert.True(compare.IsUnsignedOrUnordered);
        Assert.Same(origin.TrueValue, compare.Left);
    }

    /// <summary>
    /// A mask or source lane outside the warp, known at compile time, makes the
    /// shuffle return the own value of every lane, without a shuffle.
    /// </summary>
    [Theory]
    [InlineData(nameof(RegressionKernels.ShuffleXorOutOfWarpKernel))]
    [InlineData(nameof(RegressionKernels.ShuffleLaneOutOfWarpKernel))]
    public void ConstantOriginOutOfWarp_ReturnsOwnValueWithoutShuffle(
        string kernelName)
    {
        var values = LowerShuffles(kernelName, CreateSpecification(BackendType.Cuda));
        Assert.Empty(Of<Shuffle>(values));
        Assert.Empty(Of<Predicate>(values));

        // The own value, the former variable of the shuffle (the loaded element of
        // the data view), is stored
        Assert.Single(Of<Store>(values), store => store.Value is Load);
    }

    /// <summary>
    /// A mask in the warp, known at compile time, needs neither a selection nor
    /// a new shuffle.
    /// </summary>
    [Fact]
    public void ConstantOriginInWarp_LeavesShuffleUnchanged()
    {
        var values = LowerShuffles(
            nameof(RegressionKernels.ShuffleXorInWarpKernel),
            CreateSpecification(BackendType.Cuda));
        var shuffle = Assert.Single(Of<Shuffle>(values));
        Assert.IsType<PrimitiveValue>(shuffle.Origin);
        Assert.Empty(Of<Predicate>(values));
    }

    /// <summary>
    /// The fields of a structure are shuffled with one condition.
    /// </summary>
    [Fact]
    public void StructureShuffleDown_SelectsEachFieldWithOneCondition()
    {
        var values = LowerShuffles(
            nameof(RegressionKernels.StructureShuffleDownKernel),
            CreateSpecification(BackendType.OpenCL));
        Assert.Equal(3, Of<Shuffle>(values).Count);
        var selects = GetResultSelects(values);
        Assert.Equal(3, selects.Count);
        Assert.Single(selects.Select(select => select.Condition).Distinct());
    }

    /// <summary>
    /// The fields of a structure are shuffled with one mask.
    /// </summary>
    [Fact]
    public void StructureShuffleXor_ShufflesEachFieldWithOneOrigin()
    {
        var values = LowerShuffles(
            nameof(RegressionKernels.StructureShuffleXorKernel),
            CreateSpecification(BackendType.Cuda));
        var shuffles = Of<Shuffle>(values);
        Assert.Equal(3, shuffles.Count);
        Assert.IsType<Predicate>(shuffles[0].Origin);
        Assert.Single(shuffles.Select(shuffle => shuffle.Origin).Distinct());
    }

    #endregion
}
