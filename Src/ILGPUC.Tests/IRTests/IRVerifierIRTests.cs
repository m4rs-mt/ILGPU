// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: IRVerifierIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR;
using ILGPUC.IR.Analyses;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.BasicBlockValues.Construction;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.ModuleValues.Construction;
using ILGPUC.IR.PureValues;
using Xunit;
using IRModule = ILGPUC.IR.ModuleValues.Module;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Tests that the IR verifier rejects values used where they are not defined,
/// that is, in a block their definition does not dominate, before their
/// definition in the same block, or, for a phi argument, at the end of a source
/// block their definition does not dominate, rejects used values that are in no
/// value chain of a block, follows nested pure values and separate termination
/// values to the values they read, skips the dominance checks of methods with
/// failed block checks or unreachable predecessors, and accepts the values of a
/// loop that phi values carry around its back edge. The methods are built by
/// hand, as no pass is known to produce such uses.
/// </summary>
public sealed class IRVerifierIRTests
{
    /// <summary>
    /// The name of the pass reported by the verifier.
    /// </summary>
    private const string PassName = "Test";

    /// <summary>
    /// Builds a method <c>int Method(bool condition, int* pointer)</c> with an
    /// entry block and further blocks of the given names.
    /// </summary>
    private sealed class MethodSetup
    {
        public MethodSetup(params string[] blockNames)
        {
            Module = new ModuleBuilder(
                new CompilationProperties(),
                new Generation(),
                Location.Unknown,
                new TypeInformationManager());
            IntType = Module.GetPrimitiveType(BasicValueType.Int32);
            Declaration = new MethodDeclaration(
                MethodHandle.Create("Method"),
                IntType,
                MethodFlags.None);
            Method = Module.GetOrCreateMethod(Declaration);
            Condition = Method.CreateParameter(
                Module.GetPrimitiveType(BasicValueType.Int1),
                "condition");
            Pointer = Method.CreateParameter(
                Module.CreatePointerType(IntType, MemoryAddressSpace.Generic),
                "pointer");
            Blocks = new BasicBlockBuilder[blockNames.Length];
            for (int i = 0; i < blockNames.Length; ++i)
                Blocks[i] = Method.CreateBasicBlock(Location.Unknown, blockNames[i]);
        }

        public ModuleBuilder Module { get; }
        public TypeValue IntType { get; }
        public MethodDeclaration Declaration { get; }
        public MethodBuilder Method { get; }
        public Value Condition { get; }
        public Value Pointer { get; }
        public BasicBlockBuilder Entry => Method.EntryBuilder;
        public BasicBlockBuilder[] Blocks { get; }

        /// <summary>
        /// Seals the module and returns the errors the verifier reports.
        /// </summary>
        public string? Verify() => VerifyModule(Module.Seal(Declaration.Handle));
    }

    /// <summary>
    /// Verifies the given module, independent of the build configuration, and
    /// returns the message of the verification exception, if any.
    /// </summary>
    private static string? VerifyModule(IRModule module)
    {
        var context = new VerificationContext(module.Generation, PassName);
        context.VerifyModule(module);
        var exception = Record.Exception(context.ThrowIfErrors);
        if (exception is null)
            return null;
        return Assert.IsType<IRVerificationException>(exception).Message;
    }

    /// <summary>
    /// Returns the error the verifier reports for a use of
    /// <paramref name="value"/> where it is not defined.
    /// </summary>
    private static string NotDefinedError(
        Value user,
        Value value,
        BasicBlockBuilder definition,
        BasicBlockBuilder use) =>
        $"{user.ToReferenceString()} uses {value.ToReferenceString()} of " +
        $"{definition.BasicBlock.ToReferenceString()} in " +
        $"{use.BasicBlock.ToReferenceString()}, where it is not defined";

    /// <summary>
    /// Returns the error the verifier reports for a use of
    /// <paramref name="value"/>, which is in no value chain.
    /// </summary>
    private static string OutsideValueChainsError(Value user, Value value) =>
        $"{user.ToReferenceString()} uses {value.ToReferenceString()}, which is " +
        "in no value chain of a block of the method";

    /// <summary>
    /// Creates a load of the given pointer that the given block does not link
    /// into its value chain.
    /// </summary>
    private static Value CreateUnlinkedLoad(BasicBlockBuilder block, Value pointer)
    {
        using var scope = block.PushLastValue(null);
        return block.CreateLoad(Location.Unknown, pointer);
    }

    /// <summary>
    /// Creates a store of a load of the given block, and moves the load behind
    /// the store in the value chain of the block, which makes the store use the
    /// load before it is defined.
    /// </summary>
    private static (Value Store, Value Load) CreateStoreBeforeLoad(
        BasicBlockBuilder block,
        Value pointer)
    {
        var load = block.CreateLoad(Location.Unknown, pointer);
        var store = block.CreateStore(Location.Unknown, pointer, load)!;
        var (loadValue, storeValue) = (
            Assert.IsAssignableFrom<BasicBlockValue>(load),
            Assert.IsAssignableFrom<BasicBlockValue>(store));
        storeValue.Previous = null;
        loadValue.Previous = storeValue;
        _ = block.PushLastValue(loadValue);
        return (store, load);
    }

    /// <summary>
    /// A call that passes fewer arguments than its target has parameters, which
    /// passes and backends would map to the parameters by position, is rejected.
    /// </summary>
    [Fact]
    public void CallWithMissingArgument_IsRejected()
    {
        var setup = new MethodSetup();
        var location = Location.Unknown;
        var callee = setup.Module.GetOrCreateMethod(new MethodDeclaration(
            MethodHandle.Create("Callee"),
            setup.IntType,
            MethodFlags.None));
        callee.CreateParameter(setup.IntType, "first");
        callee.CreateParameter(setup.IntType, "second");
        callee.EntryBuilder.CreateReturnTermination(
            callee.EntryBuilder.CreatePrimitiveValue(location, 0));

        var builder = setup.Entry.CreateCall(location, callee.Method);
        builder.Add(setup.Entry.CreatePrimitiveValue(location, 1));
        var call = builder.Seal();
        setup.Entry.CreateReturnTermination(call);

        var message = setup.Verify();
        Assert.NotNull(message);
        Assert.Contains(
            $"Call {call.ToReferenceString()} in " +
            $"{setup.Entry.BasicBlock.ToReferenceString()} passes 1 arguments to " +
            $"{callee.Method.ToReferenceString()}, which has 2 parameters",
            message);
    }

    /// <summary>
    /// A call that passes as many arguments as its target has parameters is
    /// accepted.
    /// </summary>
    [Fact]
    public void CallWithAllArguments_IsAccepted()
    {
        var setup = new MethodSetup();
        var location = Location.Unknown;
        var callee = setup.Module.GetOrCreateMethod(new MethodDeclaration(
            MethodHandle.Create("Callee"),
            setup.IntType,
            MethodFlags.None));
        callee.CreateParameter(setup.IntType, "value");
        callee.EntryBuilder.CreateReturnTermination(
            callee.EntryBuilder.CreatePrimitiveValue(location, 0));

        var builder = setup.Entry.CreateCall(location, callee.Method);
        builder.Add(setup.Entry.CreatePrimitiveValue(location, 1));
        setup.Entry.CreateReturnTermination(builder.Seal());

        Assert.Null(setup.Verify());
    }

    /// <summary>
    /// A store in the join block of a conditional block stores a value
    /// computed from a load in the conditional block, which does not dominate
    /// the join block.
    /// </summary>
    [Fact]
    public void OperandOutsideDominatingBlock_IsRejected()
    {
        var setup = new MethodSetup("Then", "Join");
        var (then, join) = (setup.Blocks[0], setup.Blocks[1]);
        var location = Location.Unknown;

        setup.Entry.CreateConditionalTermination(
            setup.Condition,
            then.BasicBlock,
            join.BasicBlock);
        var load = then.CreateLoad(location, setup.Pointer);
        then.CreateUnconditionalTermination(join.BasicBlock);
        var sum = join.CreateArithmetic(
            location,
            load,
            join.CreatePrimitiveValue(location, 1),
            BinaryArithmeticKind.Add);
        var store = join.CreateStore(location, setup.Pointer, sum)!;
        join.CreateReturnTermination(join.CreatePrimitiveValue(location, 0));

        var message = setup.Verify();
        Assert.NotNull(message);
        Assert.StartsWith(
            $"[IRVerifier after {PassName}] 1 verification error(s):",
            message);
        Assert.Contains(NotDefinedError(store, load, then, join), message);
    }

    /// <summary>
    /// The join block of a conditional block returns a load of the
    /// conditional block, which does not dominate the join block.
    /// </summary>
    [Fact]
    public void ReturnValueOutsideDominatingBlock_IsRejected()
    {
        var setup = new MethodSetup("Then", "Join");
        var (then, join) = (setup.Blocks[0], setup.Blocks[1]);

        setup.Entry.CreateConditionalTermination(
            setup.Condition,
            then.BasicBlock,
            join.BasicBlock);
        var load = then.CreateLoad(Location.Unknown, setup.Pointer);
        then.CreateUnconditionalTermination(join.BasicBlock);
        join.CreateReturnTermination(load);

        var message = setup.Verify();
        Assert.NotNull(message);
        Assert.Contains(NotDefinedError(join.BasicBlock, load, then, join), message);
    }

    /// <summary>
    /// A phi value of a join block takes a load of one branch as its argument
    /// for the other branch, at the end of which the load is not defined.
    /// </summary>
    [Fact]
    public void PhiArgumentOutsideDominatingBlock_IsRejected()
    {
        var setup = new MethodSetup("Then", "Else", "Join");
        var (then, other, join) = (setup.Blocks[0], setup.Blocks[1], setup.Blocks[2]);

        setup.Entry.CreateConditionalTermination(
            setup.Condition,
            then.BasicBlock,
            other.BasicBlock);
        var load = then.CreateLoad(Location.Unknown, setup.Pointer);
        then.CreateUnconditionalTermination(join.BasicBlock);
        other.CreateUnconditionalTermination(join.BasicBlock);
        var phiBuilder = join.CreatePhi(Location.Unknown, setup.IntType);
        phiBuilder.AddArgument(then.BasicBlock, load);
        phiBuilder.AddArgument(other.BasicBlock, load);
        var phi = phiBuilder.Seal();
        join.CreateReturnTermination(phi);

        var message = setup.Verify();
        Assert.NotNull(message);
        Assert.StartsWith(
            $"[IRVerifier after {PassName}] 1 verification error(s):",
            message);
        Assert.Contains(NotDefinedError(phi, load, then, other), message);
    }

    /// <summary>
    /// A store stores a load that is in no value chain of its block.
    /// </summary>
    [Fact]
    public void OperandOutsideValueChains_IsRejected()
    {
        var setup = new MethodSetup();
        var entry = setup.Entry;

        var load = CreateUnlinkedLoad(entry, setup.Pointer);
        var store = entry.CreateStore(Location.Unknown, setup.Pointer, load)!;
        entry.CreateReturnTermination(entry.CreatePrimitiveValue(Location.Unknown, 0));

        var message = setup.Verify();
        Assert.NotNull(message);
        Assert.StartsWith(
            $"[IRVerifier after {PassName}] 1 verification error(s):",
            message);
        Assert.Contains(OutsideValueChainsError(store, load), message);
    }

    /// <summary>
    /// A block returns a value computed from a load that is in no value chain
    /// of its block.
    /// </summary>
    [Fact]
    public void ReturnValueOutsideValueChains_IsRejected()
    {
        var setup = new MethodSetup("Exit");
        var exit = setup.Blocks[0];
        var location = Location.Unknown;

        setup.Entry.CreateUnconditionalTermination(exit.BasicBlock);
        var load = CreateUnlinkedLoad(exit, setup.Pointer);
        exit.CreateReturnTermination(exit.CreateArithmetic(
            location,
            load,
            exit.CreatePrimitiveValue(location, 1),
            BinaryArithmeticKind.Add));

        var message = setup.Verify();
        Assert.NotNull(message);
        Assert.StartsWith(
            $"[IRVerifier after {PassName}] 1 verification error(s):",
            message);
        Assert.Contains(OutsideValueChainsError(exit.BasicBlock, load), message);
    }

    /// <summary>
    /// A phi value of a join block takes a load that is in no value chain of
    /// its source block as its argument.
    /// </summary>
    [Fact]
    public void PhiArgumentOutsideValueChains_IsRejected()
    {
        var setup = new MethodSetup("Then", "Join");
        var (then, join) = (setup.Blocks[0], setup.Blocks[1]);
        var location = Location.Unknown;

        setup.Entry.CreateConditionalTermination(
            setup.Condition,
            then.BasicBlock,
            join.BasicBlock);
        var load = CreateUnlinkedLoad(then, setup.Pointer);
        then.CreateUnconditionalTermination(join.BasicBlock);
        var phiBuilder = join.CreatePhi(location, setup.IntType);
        phiBuilder.AddArgument(then.BasicBlock, load);
        phiBuilder.AddArgument(
            setup.Entry.BasicBlock,
            setup.Entry.CreatePrimitiveValue(location, 0));
        var phi = phiBuilder.Seal();
        join.CreateReturnTermination(phi);

        var message = setup.Verify();
        Assert.NotNull(message);
        Assert.StartsWith(
            $"[IRVerifier after {PassName}] 1 verification error(s):",
            message);
        Assert.Contains(OutsideValueChainsError(phi, load), message);
    }

    /// <summary>
    /// A store of the only block of a method stores a load that follows the
    /// store in the value chain of the block.
    /// </summary>
    [Fact]
    public void OperandDefinedLaterInSingleBlock_IsRejected()
    {
        var setup = new MethodSetup();
        var entry = setup.Entry;

        var (store, load) = CreateStoreBeforeLoad(entry, setup.Pointer);
        entry.CreateReturnTermination(entry.CreatePrimitiveValue(Location.Unknown, 0));

        var message = setup.Verify();
        Assert.NotNull(message);
        Assert.StartsWith(
            $"[IRVerifier after {PassName}] 1 verification error(s):",
            message);
        Assert.Contains(NotDefinedError(store, load, entry, entry), message);
    }

    /// <summary>
    /// A store of a block of a method with several blocks stores a load that
    /// follows the store in the value chain of the block.
    /// </summary>
    [Fact]
    public void OperandDefinedLaterInSameBlock_IsRejected()
    {
        var setup = new MethodSetup("Then", "Join");
        var (then, join) = (setup.Blocks[0], setup.Blocks[1]);

        setup.Entry.CreateConditionalTermination(
            setup.Condition,
            then.BasicBlock,
            join.BasicBlock);
        var (store, load) = CreateStoreBeforeLoad(then, setup.Pointer);
        then.CreateUnconditionalTermination(join.BasicBlock);
        join.CreateReturnTermination(join.CreatePrimitiveValue(Location.Unknown, 0));

        var message = setup.Verify();
        Assert.NotNull(message);
        Assert.StartsWith(
            $"[IRVerifier after {PassName}] 1 verification error(s):",
            message);
        Assert.Contains(NotDefinedError(store, load, then, then), message);
    }

    /// <summary>
    /// A store stores a value computed in several steps from a load of a block
    /// that does not dominate the block of the store: the verifier follows
    /// nested pure values to the values they read.
    /// </summary>
    [Fact]
    public void NestedPureReadOutsideDominatingBlock_IsRejected()
    {
        var setup = new MethodSetup("Then", "Join");
        var (then, join) = (setup.Blocks[0], setup.Blocks[1]);
        var location = Location.Unknown;

        setup.Entry.CreateConditionalTermination(
            setup.Condition,
            then.BasicBlock,
            join.BasicBlock);
        var load = then.CreateLoad(location, setup.Pointer);
        then.CreateUnconditionalTermination(join.BasicBlock);
        var inner = join.CreateArithmetic(
            location,
            load,
            join.CreatePrimitiveValue(location, 1),
            BinaryArithmeticKind.Add);
        var outer = join.CreateArithmetic(
            location,
            inner,
            join.CreatePrimitiveValue(location, 2),
            BinaryArithmeticKind.Mul);
        Assert.IsAssignableFrom<PureValue>(outer);
        var store = join.CreateStore(location, setup.Pointer, outer)!;
        join.CreateReturnTermination(join.CreatePrimitiveValue(location, 0));

        var message = setup.Verify();
        Assert.NotNull(message);
        Assert.StartsWith(
            $"[IRVerifier after {PassName}] 1 verification error(s):",
            message);
        Assert.Contains(NotDefinedError(store, load, then, join), message);
    }

    /// <summary>
    /// The join block of a conditional block branches on a comparison of a
    /// load of the conditional block: the condition is a termination value
    /// outside the value chain of the join block, whose reads the verifier
    /// checks at the end of the block.
    /// </summary>
    [Fact]
    public void ConditionOutsideDominatingBlock_IsRejected()
    {
        var setup = new MethodSetup("Then", "Join", "Left", "Right");
        var (then, join, left, right) = (
            setup.Blocks[0],
            setup.Blocks[1],
            setup.Blocks[2],
            setup.Blocks[3]);
        var location = Location.Unknown;

        setup.Entry.CreateConditionalTermination(
            setup.Condition,
            then.BasicBlock,
            join.BasicBlock);
        var load = then.CreateLoad(location, setup.Pointer);
        then.CreateUnconditionalTermination(join.BasicBlock);
        join.CreateConditionalTermination(
            join.CreateCompare(
                location,
                load,
                join.CreatePrimitiveValue(location, 0),
                CompareKind.Equal),
            left.BasicBlock,
            right.BasicBlock);
        left.CreateReturnTermination(left.CreatePrimitiveValue(location, 0));
        right.CreateReturnTermination(right.CreatePrimitiveValue(location, 1));

        var message = setup.Verify();
        Assert.NotNull(message);
        Assert.StartsWith(
            $"[IRVerifier after {PassName}] 1 verification error(s):",
            message);
        Assert.Contains(NotDefinedError(join.BasicBlock, load, then, join), message);
    }

    /// <summary>
    /// A block returns a value computed from the last load of the block: the
    /// termination value reads the value at the end of the block, where every
    /// value of the block is defined.
    /// </summary>
    [Fact]
    public void ReturnValueReadingOwnBlock_IsAccepted()
    {
        var setup = new MethodSetup();
        var entry = setup.Entry;
        var location = Location.Unknown;

        var load = entry.CreateLoad(location, setup.Pointer);
        entry.CreateReturnTermination(entry.CreateArithmetic(
            location,
            load,
            entry.CreatePrimitiveValue(location, 1),
            BinaryArithmeticKind.Add));

        Assert.Null(setup.Verify());
    }

    /// <summary>
    /// A block check that fails, here a value that does not link back to its
    /// predecessor, suppresses the dominance checks: only the block error is
    /// reported, although a store uses a load of a block that does not dominate
    /// it.
    /// </summary>
    [Fact]
    public void FailedBlockChecks_SkipDominanceChecks()
    {
        var setup = new MethodSetup("Then", "Join");
        var (then, join) = (setup.Blocks[0], setup.Blocks[1]);
        var location = Location.Unknown;

        setup.Entry.CreateConditionalTermination(
            setup.Condition,
            then.BasicBlock,
            join.BasicBlock);
        var first = then.CreateLoad(location, setup.Pointer);
        var load = then.CreateLoad(location, setup.Pointer);
        then.CreateUnconditionalTermination(join.BasicBlock);
        join.CreateStore(location, setup.Pointer, load);
        join.CreateReturnTermination(join.CreatePrimitiveValue(location, 0));

        var module = setup.Module.Seal(setup.Declaration.Handle);
        Assert.Contains("where it is not defined", VerifyModule(module));
        Assert.IsAssignableFrom<BasicBlockValue>(load).Previous = null;

        var message = VerifyModule(module);
        Assert.NotNull(message);
        Assert.StartsWith(
            $"[IRVerifier after {PassName}] 1 verification error(s):",
            message);
        Assert.Contains(
            $"Value {load.ToReferenceString()} in " +
            $"{then.BasicBlock.ToReferenceString()} has Previous=null " +
            $"(expected {first.ToReferenceString()})",
            message);
    }

    /// <summary>
    /// A block that no block reaches branches to the join block of a
    /// conditional block, whose store stores a load of the conditional block:
    /// the verifier skips the dominance checks of a method with such a block,
    /// as the dominator analysis does not support it. The builder drops such
    /// blocks when it seals the method, so the test links the block afterwards.
    /// </summary>
    [Fact]
    public void UnreachablePredecessor_SkipsDominanceChecks()
    {
        var setup = new MethodSetup("Then", "Join", "Dead");
        var (then, join, dead) = (setup.Blocks[0], setup.Blocks[1], setup.Blocks[2]);
        var location = Location.Unknown;

        setup.Entry.CreateConditionalTermination(
            setup.Condition,
            then.BasicBlock,
            join.BasicBlock);
        var load = then.CreateLoad(location, setup.Pointer);
        then.CreateUnconditionalTermination(join.BasicBlock);
        dead.CreateUnconditionalTermination(join.BasicBlock);
        join.CreateStore(location, setup.Pointer, load);
        join.CreateReturnTermination(join.CreatePrimitiveValue(location, 0));

        var module = setup.Module.Seal(setup.Declaration.Handle);
        dead.Seal();
        Assert.Contains(dead.BasicBlock, join.BasicBlock.Predecessors.ToArray());
        Assert.Null(VerifyModule(module));
    }

    /// <summary>
    /// A loop whose header phi values take a load of the loop body around the
    /// back edge and a value computed from another phi value, whose body uses
    /// the phi values of the header, and whose exit returns a header phi value:
    /// every value is defined where it is used.
    /// </summary>
    [Fact]
    public void LoopCarriedPhiValues_AreAccepted()
    {
        var setup = new MethodSetup("Header", "Body", "Exit");
        var (header, body, exit) = (setup.Blocks[0], setup.Blocks[1], setup.Blocks[2]);
        var location = Location.Unknown;

        setup.Entry.CreateUnconditionalTermination(header.BasicBlock);

        var counterBuilder = header.CreatePhi(location, setup.IntType);
        var valueBuilder = header.CreatePhi(location, setup.IntType);
        var counter = counterBuilder.PhiValue;
        var value = valueBuilder.PhiValue;
        header.CreateConditionalTermination(
            header.CreateCompare(
                location,
                counter,
                header.CreatePrimitiveValue(location, 8),
                CompareKind.LessThan),
            body.BasicBlock,
            exit.BasicBlock);

        var load = body.CreateLoad(location, setup.Pointer);
        body.CreateStore(
            location,
            setup.Pointer,
            body.CreateArithmetic(location, load, value, BinaryArithmeticKind.Add));
        var next = body.CreateArithmetic(
            location,
            counter,
            body.CreatePrimitiveValue(location, 1),
            BinaryArithmeticKind.Add)!;
        body.CreateUnconditionalTermination(header.BasicBlock);

        counterBuilder.AddArgument(
            setup.Entry.BasicBlock,
            setup.Entry.CreatePrimitiveValue(location, 0));
        counterBuilder.AddArgument(body.BasicBlock, next);
        counterBuilder.Seal();
        valueBuilder.AddArgument(
            setup.Entry.BasicBlock,
            setup.Entry.CreatePrimitiveValue(location, 0));
        valueBuilder.AddArgument(body.BasicBlock, load);
        valueBuilder.Seal();
        exit.CreateReturnTermination(value);

        Assert.Null(setup.Verify());
    }
}
