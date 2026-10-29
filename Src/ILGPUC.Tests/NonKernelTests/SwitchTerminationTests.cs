// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SwitchTerminationTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues.Construction;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.ModuleValues.Construction;
using ILGPUC.IR.PureValues;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests the construction of switch terminations at the IR level.
/// </summary>
public sealed class SwitchTerminationTests
{
    /// <summary>
    /// Terminates the given blocks with returns and seals the method.
    /// </summary>
    private static void Seal(MethodBuilder method, params BasicBlockBuilder[] exits)
    {
        foreach (var exit in exits)
        {
            exit.CreateReturnTermination(
                exit.CreatePrimitiveValue(Location.Unknown, 0));
        }
        method.Seal();
    }

    private static MethodBuilder CreateMethod(out Parameter value)
    {
        var module = new ModuleBuilder(
            new CompilationProperties(),
            new Generation(),
            Location.Unknown,
            new TypeInformationManager());
        var intType = module.GetPrimitiveType(BasicValueType.Int32);
        var method = module.GetOrCreateMethod(new MethodDeclaration(
            MethodHandle.Create("Switch"),
            intType,
            MethodFlags.None));
        value = method.CreateParameter(intType, "value");
        return method;
    }

    /// <summary>
    /// A switch with a single case and a default target is folded to a
    /// conditional branch on <c>value == 0</c>, whose true target is the case
    /// and whose false target is the default. A swapped order sends the value 0
    /// to the default target and every other value to the case.
    /// </summary>
    [Fact]
    public void SingleCaseSwitch_BranchesToCaseOnZero()
    {
        var method = CreateMethod(out var value);
        var caseBuilder = method.CreateBasicBlock(Location.Unknown, "Case");
        var defaultBuilder = method.CreateBasicBlock(Location.Unknown, "Default");

        method.EntryBuilder.CreateSwitchTermination(
            value,
            defaultBuilder.BasicBlock,
            [caseBuilder.BasicBlock]);
        Seal(method, caseBuilder, defaultBuilder);

        var entry = method.EntryBuilder.BasicBlock;
        Assert.Equal(BlockTerminationKind.Conditional, entry.TerminationKind);
        var condition = Assert.IsType<CompareValue>(entry.TerminationCondition);
        Assert.Equal(CompareKind.Equal, condition.Kind);
        Assert.Same(value, condition.Left);
        var zero = Assert.IsType<PrimitiveValue>(condition.Right);
        Assert.Equal(0, zero.Int32Value);
        Assert.Equal(
            [caseBuilder.BasicBlock, defaultBuilder.BasicBlock],
            entry.Successors.ToArray());
    }

    /// <summary>
    /// A switch with two or more cases keeps its switch termination with the
    /// default target first.
    /// </summary>
    [Fact]
    public void MultiCaseSwitch_KeepsSwitchTermination()
    {
        var method = CreateMethod(out var value);
        var case0 = method.CreateBasicBlock(Location.Unknown, "Case0");
        var case1 = method.CreateBasicBlock(Location.Unknown, "Case1");
        var defaultBuilder = method.CreateBasicBlock(Location.Unknown, "Default");

        method.EntryBuilder.CreateSwitchTermination(
            value,
            defaultBuilder.BasicBlock,
            [case0.BasicBlock, case1.BasicBlock]);
        Seal(method, case0, case1, defaultBuilder);

        var entry = method.EntryBuilder.BasicBlock;
        Assert.Equal(BlockTerminationKind.Switch, entry.TerminationKind);
        Assert.Equal(
            [defaultBuilder.BasicBlock, case0.BasicBlock, case1.BasicBlock],
            entry.Successors.ToArray());
    }

    /// <summary>
    /// The inversion of an inversion is the value itself, for a logical operation
    /// and for a comparison, without creating further values.
    /// </summary>
    [Fact]
    public void InversionOfAnInversion_IsTheValue()
    {
        var method = CreateMethod(out var value);
        var block = method.EntryBuilder;
        var zero = block.CreatePrimitiveValue(Location.Unknown, 0);
        var one = block.CreatePrimitiveValue(Location.Unknown, 1);

        var first = block.CreateCompare(
            Location.Unknown, value, zero, CompareKind.LessThan);
        var second = block.CreateCompare(
            Location.Unknown, value, one, CompareKind.GreaterThan);
        var both = block.CreateArithmetic(
            Location.Unknown, first, second, BinaryArithmeticKind.And);

        var inverted = block.CreateArithmetic(
            Location.Unknown, both, UnaryArithmeticKind.Not);
        var restored = block.CreateArithmetic(
            Location.Unknown, inverted, UnaryArithmeticKind.Not);
        Assert.Same(both, restored);

        var invertedCompare = block.CreateArithmetic(
            Location.Unknown, first, UnaryArithmeticKind.Not);
        var restoredCompare = block.CreateArithmetic(
            Location.Unknown, invertedCompare, UnaryArithmeticKind.Not);
        Assert.Same(first, restoredCompare);
        block.CreateReturnTermination(zero);
        method.Seal();
    }
}
