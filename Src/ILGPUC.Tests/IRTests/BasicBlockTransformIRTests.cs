// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BasicBlockTransformIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;
using IRModule = ILGPUC.IR.ModuleValues.Module;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Tests for the value chains of blocks whose values a transformation rewrites to
/// pure values. The values that a pure value reads are either in a chain already
/// (those of inlined blocks, phis and values placed before it), and must stay
/// there, or new values of the block that an eager converter created, which must
/// be placed where the rewritten value stood, after the values they read.
/// </summary>
public sealed class BasicBlockTransformIRTests
{
    /// <summary>
    /// Kernels compiled directly via <see cref="CompilationHelper"/>. This
    /// class is intentionally outside the <c>ILGPUC.Tests.Kernels</c>
    /// namespace so <see cref="KernelRegistry"/> does not enroll it in the
    /// backend test matrix.
    /// </summary>
    private static class TransformKernels
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int LoadPlusOne(ArrayView1D<int, Stride1D.Dense> data, int i) =>
            data[i] + 1;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int SelectTimesThree(bool condition, int a, int b)
        {
            int result;
            if (condition)
                result = a;
            else
                result = b;
            return result * 3;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int Twice(int value) => value * 2;

        /// <summary>
        /// The inlined return value reads a load of the inlined block.
        /// </summary>
        public static void InlinedLoadKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = LoadPlusOne(data, index);
        }

        /// <summary>
        /// The inlined return values read a phi of the block of the call and a
        /// phi of the merge block of the helper.
        /// </summary>
        public static void InlinedPhiKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data,
            int value)
        {
            int selected = index > value ? index : value;
            int twice = Twice(selected);
            data[index] = twice + SelectTimesThree(index > 3, selected, value);
        }

        /// <summary>
        /// The inlined return value reads a shuffle that the kernel placed before
        /// the call.
        /// </summary>
        public static void InlinedArgumentKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data,
            int value)
        {
            int shuffled = Warp.Shuffle(value, 1);
            data[index] = Twice(shuffled);
        }

        /// <summary>
        /// Two inlined return values in one block.
        /// </summary>
        public static void TwoInlinedCallsKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = LoadPlusOne(data, index) + LoadPlusOne(data, index + 1);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static unsafe int ReadOrDefault(int* p, int fallback) =>
            p == null ? fallback : *p;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static unsafe int ReadOrDefaultInlined(int* p, int fallback)
        {
            if (p != null)
                return *p;
            return fallback;
        }

        /// <summary>
        /// Takes the address of a local on one path only, so that the loads of
        /// the local become phis and fields of phis of their blocks.
        /// </summary>
        public static unsafe void LocalAddressKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int value = data[index];
            int* local = value > 15 ? &value : null;
            int* element = (int*)Unsafe.AsPointer(ref data[index]);
            int result = ReadOrDefault(local, -1) + ReadOrDefault(null, 1000) +
                ReadOrDefaultInlined(local, -2) + ReadOrDefaultInlined(element, 0);
            data[index] = result;
        }

        /// <summary>
        /// A custom atomic on a double, which is lowered to a loop on the bits of
        /// the double, from which it returns the double of the last bits.
        /// </summary>
        public static void CustomAtomicDoubleKernel(
            Index1D index,
            ArrayView1D<double, Stride1D.Dense> data,
            double value)
        {
            data[index] = Atomic.MakeAtomic(
                ref data[0],
                value,
                (current, val) => current + val,
                (ref double target, double compare, double val) =>
                    Atomic.CompareExchange(ref target, compare, val));
        }

        public static void WarpExclusiveScanKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Warp.ExclusiveScan(data[index], 0, (x, y) => x + y);
        }

        public static void GroupReduceKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Group.Reduce(data[index], 0, (x, y) => x + y);
        }

        public static void GroupInclusiveScanKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Group.InclusiveScan(data[index], 0, (x, y) => x + y);
        }
    }

    #region Eager converters

    /// <summary>
    /// The identity of each field of the structure collectives built by
    /// <see cref="EagerStructureCollectives"/>.
    /// </summary>
    private static readonly long[] FieldIdentities = [3, 5, -7];

    /// <summary>
    /// Turns every <see cref="WarpScan"/>, <see cref="GroupReduce"/> and
    /// <see cref="GroupScan"/> with an identity into an <c>Add</c> collective of
    /// the same kind over a structure <c>{ int, long, short }</c> of its value,
    /// and returns the sum of the fields of the result. Its mapping is eager, so
    /// only the pure sum takes the place of the collective.
    /// </summary>
    private sealed class EagerStructureCollectives(TransformationArgs args) :
        Transformation(args)
    {
        protected override void OnMap(ModuleTransform transform)
        {
            base.OnMap(transform);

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
    /// Turns every <see cref="GroupReduce"/> of a value into a reduction of the
    /// reduction of the value, and returns the second one plus one. Its mapping is
    /// eager, so only the pure sum takes the place of the reduction, and it reads
    /// the first reduction only through the second one.
    /// </summary>
    private sealed class EagerChainedReductions(TransformationArgs args) :
        Transformation(args)
    {
        protected override void OnMap(ModuleTransform transform)
        {
            base.OnMap(transform);

            MapBasicBlockValue<GroupReduce>(static (transform, value) =>
            {
                var location = value.Location;
                var first = transform.CreateGroupReduce(
                    location,
                    transform.Rewrite(value.Variable),
                    BinaryArithmeticKind.Add,
                    ArithmeticFlags.None,
                    value.Kind,
                    transform.Rewrite(value.Identity));
                var second = transform.CreateGroupReduce(
                    location,
                    first,
                    BinaryArithmeticKind.Add,
                    ArithmeticFlags.None,
                    value.Kind,
                    transform.Rewrite(value.Identity));
                return transform.CreateArithmetic(
                    location,
                    second,
                    transform.CreatePrimitiveValue(location, 1),
                    BinaryArithmeticKind.Add);
            });
        }
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Compiles the kernel of the given name.
    /// </summary>
    private static IRModule Compile(
        CompilationHelper helper,
        string kernelName,
        CompilationProperties properties) =>
        helper.CompileToModule(
            typeof(TransformKernels).GetMethod(
                kernelName,
                BindingFlags.Public | BindingFlags.Static)!,
            properties);

    /// <summary>
    /// Compiles the kernel of the given name, applies the given transformations
    /// and returns the kernel method of the result. The chains of the module
    /// must be well formed before and after the transformations.
    /// </summary>
    private static Method Apply(
        string kernelName,
        params TransformationProvider[] transformations) =>
        Apply(kernelName, Transformer.Create(ImmutableArray.Create(transformations)));

    /// <summary>
    /// Compiles the kernel of the given name, applies the given transformer and
    /// returns the kernel method of the result. The chains of the module must be
    /// well formed before and after the transformations.
    /// </summary>
    private static Method Apply(string kernelName, Transformer transformer)
    {
        using var helper = new CompilationHelper();
        var properties = new CompilationProperties();
        var module = Compile(helper, kernelName, properties);
        AssertChainsWellFormed(module);

        var transformed = transformer.Apply(properties, helper.TypeManager, module);
        AssertChainsWellFormed(transformed);
        return GetKernel(transformed, kernelName);
    }

    /// <summary>
    /// Applies the passes of the given transformer one after the other and
    /// asserts that the chains are well formed after each of them.
    /// </summary>
    private static IRModule ApplyEachPass(
        Transformer transformer,
        CompilationProperties properties,
        TypeInformationManager typeManager,
        IRModule module)
    {
        foreach (var transformation in transformer.Transformations)
        {
            module = Transformer.Create(transformation)
                .Apply(properties, typeManager, module);
            AssertChainsWellFormed(module);
        }
        return module;
    }

    /// <summary>
    /// Returns the method of the kernel of the given name.
    /// </summary>
    private static Method GetKernel(IRModule module, string kernelName)
    {
        foreach (var method in module.Methods)
        {
            if (method.HasImplementation && method.Source?.Name == kernelName)
                return method;
        }
        throw new KeyNotFoundException(kernelName);
    }

    /// <summary>
    /// Returns the values of the value chain of the given block, in order.
    /// </summary>
    private static List<BasicBlockValue> GetChain(BasicBlock block)
    {
        var chain = new List<BasicBlockValue>();
        for (var value = block.FirstValue; value is not null; value = value.Next)
        {
            chain.Add(value);
            Assert.True(
                chain.Count <= block.NumValues + block.NumPhiValues + 1,
                $"The value chain of {block.ToReferenceString()} does not end");
        }
        return chain;
    }

    /// <summary>
    /// Returns the values of this method that the given value reads, directly or
    /// through pure values.
    /// </summary>
    private static List<BasicBlockValue> GetBlockOperands(Value value)
    {
        var operands = new List<BasicBlockValue>();
        var visited = new HashSet<Value>();
        var worklist = new Stack<Value>();
        foreach (var operand in value.Values)
            worklist.Push(operand);
        while (worklist.TryPop(out var operand))
        {
            if (!visited.Add(operand))
                continue;
            if (operand is BasicBlockValue blockValue)
            {
                operands.Add(blockValue);
            }
            else if (operand is not MethodValue && operand is not ModuleValue)
            {
                foreach (var child in operand.Values)
                    worklist.Push(child);
            }
        }
        return operands;
    }

    /// <summary>
    /// Asserts that the value chains of every method of the given module are
    /// well formed: every value that a value, phi or termination of the method
    /// reads, directly or through pure values, is in the phi list or in the
    /// value chain of exactly one block, the one it belongs to; no phi is in a
    /// value chain; and every value comes after the values of its block that it
    /// reads.
    /// </summary>
    private static void AssertChainsWellFormed(IRModule module)
    {
        foreach (var method in module.Methods)
        {
            if (method.HasImplementation)
                AssertChainsWellFormed(method);
        }
    }

    /// <summary>
    /// Asserts that the value chains of the given method are well formed (see
    /// <see cref="AssertChainsWellFormed(IRModule)"/>).
    /// </summary>
    private static void AssertChainsWellFormed(Method method)
    {
        var placement = new Dictionary<BasicBlockValue, (BasicBlock, int)>();
        var roots = new List<Value>();
        foreach (var block in method.Blocks)
        {
            foreach (var phi in block.PhiValues)
            {
                Assert.True(
                    placement.TryAdd(phi, (block, -1)),
                    $"{phi} is in two phi lists");
                Assert.Same(block, phi.BasicBlock);
                roots.Add(phi);
            }

            var chain = GetChain(block);
            for (int i = 0; i < chain.Count; ++i)
            {
                var value = chain[i];
                Assert.False(
                    value is PhiValue,
                    $"{value} is in the value chain of {block.ToReferenceString()}");
                Assert.True(
                    placement.TryAdd(value, (block, i)),
                    $"{value} is in the value chain of " +
                    $"{block.ToReferenceString()} and in another chain");
                Assert.True(
                    value.BasicBlock == block,
                    $"{value} in the value chain of {block.ToReferenceString()} " +
                    $"belongs to {value.BasicBlock.ToReferenceString()}");
                roots.Add(value);
            }
            if (block.TerminationValue is { } termination)
                roots.Add(termination);
        }

        foreach (var root in roots)
        {
            int index = root is BasicBlockValue rootValue
                && placement.TryGetValue(rootValue, out var rootPlacement)
                ? rootPlacement.Item2
                : int.MaxValue;
            foreach (var operand in GetBlockOperands(root))
            {
                Assert.True(
                    placement.TryGetValue(operand, out var operandPlacement),
                    $"{root} reads {operand}, which is in no chain of " +
                    $"{method.ToReferenceString()}");
                if (root is PhiValue
                    || operand is PhiValue
                    || index == int.MaxValue
                    || operandPlacement.Item1 != ((BasicBlockValue)root).BasicBlock)
                {
                    continue;
                }
                Assert.True(
                    operandPlacement.Item2 < index,
                    $"{root} comes before {operand}, which it reads");
            }
        }
    }

    /// <summary>
    /// Returns the values of type <typeparamref name="T"/> in the value chains
    /// of the given method.
    /// </summary>
    private static List<(T Value, BasicBlock Block, int Index)> FindValues<T>(
        Method method)
        where T : BasicBlockValue
    {
        var values = new List<(T, BasicBlock, int)>();
        foreach (var block in method.Blocks)
        {
            var chain = GetChain(block);
            for (int i = 0; i < chain.Count; ++i)
            {
                if (chain[i] is T value)
                    values.Add((value, block, i));
            }
        }
        return values;
    }

    /// <summary>
    /// Returns the store of the given method that stores a value reading the
    /// given value, directly or through pure values.
    /// </summary>
    private static (Store Store, BasicBlock Block, int Index) FindStoreOf(
        Method method,
        BasicBlockValue value) =>
        Assert.Single(
            FindValues<Store>(method),
            entry => entry.Value.Value == value
                || GetBlockOperands(entry.Value.Value).Contains(value));

    /// <summary>
    /// Returns the values that the value the kernel stores at the end reads,
    /// directly or through pure values.
    /// </summary>
    private static List<BasicBlockValue> GetResultOperands(Method method)
    {
        Store? result = null;
        foreach (var (store, block, _) in FindValues<Store>(method))
        {
            if (block.Successors.Length == 0)
                result = store;
        }
        Assert.NotNull(result);
        return GetBlockOperands(result.Value is BasicBlockValue
            ? result
            : result.Value);
    }

    /// <summary>
    /// Asserts that the given value is in a block whose name starts with the
    /// given prefix.
    /// </summary>
    private static void AssertInBlockOf(BasicBlockValue value, string prefix) =>
        Assert.True(
            value.BasicBlock.Name.StartsWith(prefix, StringComparison.Ordinal),
            $"{value} is in {value.BasicBlock.ToReferenceString()}, " +
            $"not in a block of {prefix}");

    #endregion

    #region Values already in a chain

    [Fact]
    public void InlinedReturnValue_KeepsCalleeValuesInCalleeBlocks()
    {
        var kernel = Apply(
            nameof(TransformKernels.InlinedLoadKernel),
            static args => new Inliner(args));

        // The return value of the helper reads the load of the inlined helper,
        // which stays in its block
        var load = Assert.Single(GetResultOperands(kernel));
        Assert.IsType<Load>(load);
        AssertInBlockOf(load, "LoadPlusOne");
    }

    [Fact]
    public void InlinedReturnValue_KeepsPhisInPhiLists()
    {
        var kernel = Apply(
            nameof(TransformKernels.InlinedPhiKernel),
            static args => new Inliner(args));

        // The return values read the phi of the block of the first call and the
        // phi of the merge block of the second helper, which stay in the phi
        // lists of their blocks
        var phis = GetResultOperands(kernel);
        Assert.Equal(2, phis.Count);
        Assert.All(phis, phi => Assert.IsType<PhiValue>(phi));
        Assert.Single(
            phis,
            phi => phi.BasicBlock.Name.StartsWith(
                "SelectTimesThree",
                StringComparison.Ordinal));
    }

    [Fact]
    public void InlinedReturnValue_KeepsCallerArgumentsInPlace()
    {
        using var helper = new CompilationHelper();
        var properties = new CompilationProperties();
        string kernelName = nameof(TransformKernels.InlinedArgumentKernel);
        var module = Compile(helper, kernelName, properties);
        var (_, block, index) = Assert.Single(
            FindValues<Shuffle>(GetKernel(module, kernelName)));

        var transformed = Transformer.Create(static args => new Inliner(args))
            .Apply(properties, helper.TypeManager, module);
        AssertChainsWellFormed(transformed);

        // The return value of the helper reads the shuffle of the kernel, which
        // keeps its place
        var kernel = GetKernel(transformed, kernelName);
        var shuffle = Assert.Single(GetResultOperands(kernel));
        Assert.IsType<Shuffle>(shuffle);
        var (_, newBlock, newIndex) = Assert.Single(FindValues<Shuffle>(kernel));
        Assert.Equal(block.Name, newBlock.Name);
        Assert.Equal(index, newIndex);
    }

    [Fact]
    public void InlinedReturnValues_InOneBlock_KeepCalleeValuesInCalleeBlocks()
    {
        var kernel = Apply(
            nameof(TransformKernels.TwoInlinedCallsKernel),
            static args => new Inliner(args));

        // The sum reads the loads of both inlined helpers, each in its own block
        var loads = GetResultOperands(kernel);
        Assert.Equal(2, loads.Count);
        Assert.NotSame(loads[0].BasicBlock, loads[1].BasicBlock);
        foreach (var load in loads)
        {
            Assert.IsType<Load>(load);
            AssertInBlockOf(load, "LoadPlusOne");
        }
    }

    [Fact]
    public void SsaLoad_KeepsPhiOfItsBlockOutOfTheChain()
    {
        using var helper = new CompilationHelper();
        var properties = new CompilationProperties(
            OptimizationLevel: OptimizationLevel.O0);
        string kernelName = nameof(TransformKernels.LocalAddressKernel);
        var module = Compile(helper, kernelName, properties);
        AssertChainsWellFormed(module);

        // The global optimizations of O0 inline the smallest methods only. The
        // backend inlines the others and lowers the views before it constructs
        // SSA again, which turns loads into fields of phis of their own blocks. A
        // later pass may repair a broken chain, so the chains are checked after
        // every pass.
        var optimized = ApplyEachPass(
            properties.OptimizationLevel.CreateTransformer(),
            properties,
            helper.TypeManager,
            module);
        ApplyEachPass(
            CompilationHelper.CreateBackend(BackendType.CPU)
                .CreateBackendTransformer(properties),
            properties,
            helper.TypeManager,
            optimized);
    }

    [Fact]
    public void CustomAtomicDouble_KeepsCompareExchangeInItsLoop()
    {
        var specification = new ArchitectureSpecification(
            CPUAcceleratorCapabilities.Default,
            WarpSize: 32,
            new AcceleratorArchitecture(0, 0),
            SupportsViews: false,
            MaxNumThreadsPerGroup: 1024);
        var kernel = Apply(
            nameof(TransformKernels.CustomAtomicDoubleKernel),
            static args => new Inliner(args),
            args => new LowerCustomAtomic(args, specification));

        // The loop compares and exchanges the bits of the double, and the
        // kernel stores the double of the bits of the last exchange
        var (exchange, block, _) = Assert.Single(FindValues<AtomicCAS>(kernel));
        Assert.Equal("customAtomicLoop", block.Name);
        Assert.Equal(BasicValueType.Int64, exchange.BasicValueType);
        var (store, _, _) = Assert.Single(
            FindValues<Store>(kernel),
            entry => entry.Value.Value is IntAsFloatCast);
        var cast = (IntAsFloatCast)store.Value;
        Assert.Same(exchange, cast.Source);
        Assert.Equal(BasicValueType.Float64, cast.BasicValueType);
    }

    #endregion

    #region New values of the block

    [Theory]
    [InlineData(nameof(TransformKernels.WarpExclusiveScanKernel))]
    [InlineData(nameof(TransformKernels.GroupReduceKernel))]
    [InlineData(nameof(TransformKernels.GroupInclusiveScanKernel))]
    public void EagerPureResult_PlacesNewValues(string kernelName)
    {
        var kernel = Apply(
            kernelName,
            static args => new EagerStructureCollectives(args));

        // The structure collective takes the place of the old collective, before
        // the store of the sum of its fields
        var (collective, block, index) = Assert.Single(FindValues<ThreadValue>(kernel));
        Assert.IsType<StructureType>(collective.Type);
        var (store, storeBlock, storeIndex) = FindStoreOf(kernel, collective);
        Assert.Same(block, storeBlock);
        Assert.True(index < storeIndex, $"{collective} comes after {store}");
    }

    [Fact]
    public void EagerPureResult_PlacesDependenciesFirst()
    {
        var kernel = Apply(
            nameof(TransformKernels.GroupReduceKernel),
            static args => new EagerChainedReductions(args));

        // The sum reads the second reduction only, which reads the first one
        var reductions = FindValues<GroupReduce>(kernel);
        Assert.Equal(2, reductions.Count);
        var (first, block, firstIndex) = reductions[0];
        var (second, secondBlock, secondIndex) = reductions[1];
        Assert.Same(first, second.Variable);
        Assert.Same(block, secondBlock);
        var (_, storeBlock, storeIndex) = FindStoreOf(kernel, second);
        Assert.Same(block, storeBlock);
        Assert.True(firstIndex < secondIndex && secondIndex < storeIndex);
    }

    #endregion
}
