// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: IfConditionConversionIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
using ILGPU.Util;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System.Collections.Generic;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Unit-level tests of the IfConditionConversion region detection
/// (<c>IfConditionConversion.FindRegions</c>): accepted/rejected regions, exit
/// counts, and the small-budget rejection paths — asserted without running the
/// rewrite itself. Methods are compiled through the frontend and the
/// pre-conditional O1 pipeline prefix (DebugSetter + basic optimizations), i.e.
/// exactly the input the pass sees in the real pipeline.
/// </summary>
public sealed class IfConditionConversionIRTests : DisposeBase
{
    private readonly CompilationHelper _helper = new();

    #region Snippets

    private static class Snippets
    {
        public static int AndChain(int a, int b, int c)
        {
            if (a > 0 && b > 0 && c > 0)
                return 1;
            return 2;
        }

        public static int DivGuard(int a, int b)
        {
            if (b != 0 && a / b > 2)
                return 1;
            return 0;
        }

        public static int DivGuardPhi(int a, int b) => b != 0 ? a / b : 0;

        public static int DivMinusOnePhi(int a, int b) => b > 0 ? a / -1 : a;

        public static int Tautology(int a)
        {
            bool p = a > 0;
            if (p || !p)
                return 1;
            return 2;
        }

        public static int CommutedTautology(int a)
        {
            bool p = a > 0;
            if (!p || p)
                return 1;
            return 2;
        }

        public static int Contradiction(int a)
        {
            bool p = a > 0;
            if (p && !p)
                return 1;
            return 2;
        }

        public static int CommutedContradiction(int a)
        {
            bool p = a > 0;
            if (!p && p)
                return 1;
            return 2;
        }

        public static int NestedLadder(int a, int b)
        {
            if (a > 0 && b > 0 || a <= 0)
                return 1;
            return 2;
        }

        public static int NestedTautology(int a, int b)
        {
            bool x = a > 0;
            bool y = b > 0;
            if ((x & y) | !x | !y)
                return 1;
            return 2;
        }

        public static int NestedContradiction(int a, int b)
        {
            bool x = a > 0;
            bool y = b > 0;
            if ((x | y) & !x & !y)
                return 1;
            return 2;
        }

        public static int InverseTautology(int a, int b)
        {
            if (a < b || a >= b)
                return 1;
            return 2;
        }

        public static int SwappedTautology(int a, int b)
        {
            if (a < b || b <= a)
                return 1;
            return 2;
        }

        public static int FloatTautology(float a, float b)
        {
            bool p = a < b;
            if (p || !p)
                return 1;
            return 2;
        }

        public static int FloatContradiction(float a, float b)
        {
            bool p = a < b;
            if (p && !p)
                return 1;
            return 2;
        }

        public static int FloatEqualTautology(float a, float b)
        {
            if (a == b || a != b)
                return 1;
            return 2;
        }

        // The following float conditions are NOT tautologies or contradictions:
        // ordered comparisons are false for NaN operands, so a < b and a >= b
        // are not complementary and must not be folded.
        public static int FloatInverseOrdered(float a, float b)
        {
            if (a < b || a >= b)
                return 1;
            return 2;
        }

        public static int FloatSwappedOrdered(float a, float b)
        {
            if (a < b || b <= a)
                return 1;
            return 2;
        }

        public static int FloatNegatedSwapped(float a, float b)
        {
            if (a < b || !(b <= a))
                return 1;
            return 2;
        }
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Compiles the method and runs the O1 pipeline prefix that precedes
    /// AddConditionalOptimizations (DebugSetter + basic optimizations in
    /// Release mode), returning the entry-point method of the result.
    /// </summary>
    private Method PrepareMethod(MethodInfo method)
    {
        var props = new CompilationProperties(
            OptimizationLevel: OptimizationLevel.O1)
            .WithMode(CompilationMode.Release);
        var module = _helper.CompileToModule(method, props);

        var builder = Transformer.CreateBuilder();
        builder.AddDebugSetter();
        builder.AddBasicOptimizations();
        var optimized = builder
            .ToTransformer()
            .Apply(props, _helper.TypeManager, module);

        return optimized.EntryPoint;
    }

    /// <summary>
    /// Compiles the method through the full O1 pipeline and returns the
    /// entry-point method of the result.
    /// </summary>
    private Method OptimizeMethod(MethodInfo method)
    {
        var props = new CompilationProperties(
            OptimizationLevel: OptimizationLevel.O1)
            .WithMode(CompilationMode.Release);
        var module = _helper.CompileToModule(method, props);
        return OptimizationLevel.O1.CreateTransformer()
            .Apply(props, _helper.TypeManager, module)
            .EntryPoint;
    }

    /// <summary>
    /// Returns the constant the given method returns on every path.
    /// </summary>
    private static int GetConstantReturnValue(Method method)
    {
        int? result = null;
        foreach (var block in method.Blocks)
        {
            Assert.NotEqual(BlockTerminationKind.Conditional, block.TerminationKind);
            if (!ReturnView.TryCreate(block, out var returnView))
                continue;
            var constant = Assert.IsType<PrimitiveValue>(returnView.ReturnValue);
            Assert.True(result is null || result == constant.Int32Value);
            result = constant.Int32Value;
        }
        Assert.NotNull(result);
        return result.Value;
    }

    /// <summary>
    /// Returns true if both boolean values are the same value or the same
    /// comparison.
    /// </summary>
    private static bool AreEquivalent(Value first, Value second) =>
        first == second ||
        first is CompareValue firstCompare &&
        second is CompareValue secondCompare &&
        firstCompare.Kind == secondCompare.Kind &&
        firstCompare.Flags == secondCompare.Flags &&
        AreSameOperand(firstCompare.Left, secondCompare.Left) &&
        AreSameOperand(firstCompare.Right, secondCompare.Right);

    /// <summary>
    /// Returns true if both values are the same value or equal constants.
    /// </summary>
    private static bool AreSameOperand(Value first, Value second) =>
        first == second ||
        first is PrimitiveValue firstConstant &&
        second is PrimitiveValue secondConstant &&
        firstConstant.BasicValueType == secondConstant.BasicValueType &&
        firstConstant.RawValue == secondConstant.RawValue;

    /// <summary>
    /// Returns true if one boolean value is the negation of the other (for
    /// integer comparisons, the inverse comparison of the same operands).
    /// </summary>
    private static bool AreComplementary(Value first, Value second)
    {
        if (second is UnaryArithmeticValue { Kind: UnaryArithmeticKind.Not } not)
            return AreEquivalent(first, not.Value);
        if (first is not CompareValue firstCompare ||
            second is not CompareValue secondCompare ||
            !AreSameOperand(firstCompare.Left, secondCompare.Left) ||
            !AreSameOperand(firstCompare.Right, secondCompare.Right) ||
            firstCompare.Flags != secondCompare.Flags)
        {
            return false;
        }
        return (firstCompare.Kind, secondCompare.Kind) switch
        {
            (CompareKind.Equal, CompareKind.NotEqual) or
            (CompareKind.NotEqual, CompareKind.Equal) or
            (CompareKind.LessThan, CompareKind.GreaterEqual) or
            (CompareKind.GreaterEqual, CompareKind.LessThan) or
            (CompareKind.LessEqual, CompareKind.GreaterThan) or
            (CompareKind.GreaterThan, CompareKind.LessEqual) => true,
            _ => false,
        };
    }

    /// <summary>
    /// Asserts that no logical and/or in the method combines equivalent or
    /// complementary operands (directly or one level deep).
    /// </summary>
    private static void AssertNoTrivialLogic(Method method)
    {
        var visited = new HashSet<Value>();

        bool IsTrivial(Value left, Value right) =>
            AreEquivalent(left, right) ||
            AreComplementary(left, right) ||
            AreComplementary(right, left);

        void Check(Value? value)
        {
            if (value is not PureValue pureValue || !visited.Add(pureValue))
                return;
            foreach (var operand in pureValue.Values)
                Check(operand);
            if (pureValue is not BinaryArithmeticValue binary ||
                binary.BasicValueType != BasicValueType.Int1 ||
                binary.Kind is not BinaryArithmeticKind.And and
                    not BinaryArithmeticKind.Or)
            {
                return;
            }
            Assert.False(
                IsTrivial(binary.Left, binary.Right),
                $"Trivial logical operation: {binary}");
            foreach (var (nested, other) in new[]
            {
                (binary.Left, binary.Right),
                (binary.Right, binary.Left),
            })
            {
                if (nested is BinaryArithmeticValue
                    {
                        Kind: BinaryArithmeticKind.And or BinaryArithmeticKind.Or
                    } inner)
                {
                    Assert.False(
                        IsTrivial(inner.Left, other) || IsTrivial(inner.Right, other),
                        $"Trivial nested logical operation: {binary}");
                }
            }
        }

        foreach (var block in method.Blocks)
        {
            foreach (var (value, _) in block.BasicBlockValues)
            {
                foreach (var operand in value.Values)
                    Check(operand);
            }
            Check(block.TerminationValue);
        }
    }

    /// <summary>
    /// Returns true if the given method returns the same constant on every path
    /// without any remaining conditional branch.
    /// </summary>
    private static bool IsConstantReturn(Method method)
    {
        int? result = null;
        foreach (var block in method.Blocks)
        {
            if (block.TerminationKind == BlockTerminationKind.Conditional)
                return false;
            if (!ReturnView.TryCreate(block, out var returnView))
                continue;
            if (returnView.ReturnValue is not PrimitiveValue constant ||
                result is not null && result != constant.Int32Value)
            {
                return false;
            }
            result = constant.Int32Value;
        }
        return result.HasValue;
    }

    private static MethodInfo GetSnippet(string name) =>
        typeof(Snippets).GetMethod(
            name, BindingFlags.Public | BindingFlags.Static).AsNotNull();

    /// <summary>
    /// Asserts that no accepted region would speculate an integer division:
    /// walks exactly the DAGs the pass makes unconditional — non-entry branch
    /// conditions, inner-phi arguments, and exit-phi region arguments.
    /// </summary>
    private static void AssertNoSpeculatedDivision(
        List<IfConditionConversion.RegionInfo> regions)
    {
        var visited = new HashSet<Value>();

        static bool ContainsDivision(Value? value, HashSet<Value> visited)
        {
            if (value is not PureValue pureValue || !visited.Add(pureValue))
                return false;
            if (pureValue is BinaryArithmeticValue binary &&
                (binary.Kind == BinaryArithmeticKind.Div ||
                 binary.Kind == BinaryArithmeticKind.Rem))
            {
                return true;
            }
            foreach (var operand in pureValue.Values)
            {
                if (ContainsDivision(operand, visited))
                    return true;
            }
            return false;
        }

        foreach (var region in regions)
        {
            foreach (var block in region.Blocks)
            {
                if (block == region.Entry)
                    continue;
                Assert.False(
                    ContainsDivision(block.TerminationCondition, visited),
                    "Region speculates a division via a branch condition");
                foreach (PhiValue phi in block.PhiValues)
                {
                    foreach (var argument in phi.Arguments)
                    {
                        Assert.False(
                            ContainsDivision(argument, visited),
                            "Region speculates a division via an inner phi");
                    }
                }
            }
            foreach (var exit in region.Exits)
            {
                foreach (PhiValue phi in exit.PhiValues)
                {
                    for (int i = 0; i < phi.NumArguments; ++i)
                    {
                        if (!region.Blocks.Contains(phi.Sources[i]))
                            continue;
                        Assert.False(
                            ContainsDivision(phi.Arguments[i], visited),
                            "Region speculates a division via an exit phi");
                    }
                }
            }
            visited.Clear();
        }
    }

    #endregion

    #region Tests

    [Fact]
    public void AndChain_IsDetectedAsSingleRegion()
    {
        var method = PrepareMethod(GetSnippet(nameof(Snippets.AndChain)));
        var regions = IfConditionConversion.FindRegions(method, 64, 256);

        var region = Assert.Single(regions);
        // All paths converge on the unified exit block — the branch chain
        // collapses to a single-exit region (the branch disappears entirely).
        Assert.Single(region.Exits);
        // The region contains at least the three conditional chain blocks.
        Assert.True(region.Blocks.Count >= 3);
    }

    [Fact]
    public void DivGuard_NeverSpeculatesTheDivision()
    {
        // Speculating a / b above its b != 0 guard would fault — the hard
        // legality rule must reject the guarded region (branch-condition or
        // stack-merge phi DAG form, depending on the test build's IL shape).
        // Downstream regions without the division may legitimately fold.
        var method = PrepareMethod(GetSnippet(nameof(Snippets.DivGuard)));
        var regions = IfConditionConversion.FindRegions(method, 64, 256);
        AssertNoSpeculatedDivision(regions);
    }

    [Fact]
    public void DivGuardPhi_NeverSpeculatesTheDivision()
    {
        // Same legality rule, but the division occurs as a phi ARGUMENT of the
        // guarded merge — exercises the phi-argument speculation check.
        var method = PrepareMethod(GetSnippet(nameof(Snippets.DivGuardPhi)));
        var regions = IfConditionConversion.FindRegions(method, 64, 256);
        AssertNoSpeculatedDivision(regions);
        Assert.Empty(regions);
    }

    [Fact]
    public void DivMinusOnePhi_NeverSpeculatesTheDivision()
    {
        // A signed division by -1 overflows for the minimum value, so it must
        // stay behind its guard like a division by zero.
        var method = PrepareMethod(GetSnippet(nameof(Snippets.DivMinusOnePhi)));
        var regions = IfConditionConversion.FindRegions(method, 64, 256);
        AssertNoSpeculatedDivision(regions);
        Assert.Empty(regions);
    }

    [Fact]
    public void AndChain_TinyBlockBudget_RejectsTheChainRegion()
    {
        var method = PrepareMethod(GetSnippet(nameof(Snippets.AndChain)));
        var full = Assert.Single(
            IfConditionConversion.FindRegions(method, 64, 256));
        var restricted = IfConditionConversion.FindRegions(
            method, maxInnerBlocks: 1, maxSpeculatedValues: 256);
        // The full chain region must be gone; at most tiny sub-regions
        // (entry + one inner block) may survive the budget.
        Assert.All(
            restricted,
            region => Assert.True(region.Blocks.Count <= 2));
        Assert.All(
            restricted,
            region => Assert.True(region.Blocks.Count < full.Blocks.Count));
    }

    [Fact]
    public void AndChain_TinySpeculationBudget_RejectsTheChainRegion()
    {
        var method = PrepareMethod(GetSnippet(nameof(Snippets.AndChain)));
        var full = Assert.Single(
            IfConditionConversion.FindRegions(method, 64, 256));
        var restricted = IfConditionConversion.FindRegions(
            method, maxInnerBlocks: 64, maxSpeculatedValues: 0);
        // The chain region speculates its non-entry compares and must be gone;
        // only regions speculating nothing (constant merges) may survive.
        Assert.All(
            restricted,
            region => Assert.True(region.Blocks.Count < full.Blocks.Count));
    }

    [Fact]
    public void ThreeWayChain_IsDetectedWithThreeExits()
    {
        var method = PrepareMethod(CompilationTestBaseAccessor.GetKernel(
            typeof(ShortCircuitKernels),
            nameof(ShortCircuitKernels.ThreeWayChainKernel)));
        var regions = IfConditionConversion.FindRegions(method, 64, 256);

        var region = Assert.Single(regions);
        Assert.Equal(3, region.Exits.Count);
    }

    [Fact]
    public void NestedIf_MinimalLadder_IsNotChurned()
    {
        // NestedIfKernel is already the minimal 2-branch/3-exit ladder — the
        // profitability guard must leave it alone.
        var method = PrepareMethod(CompilationTestBaseAccessor.GetKernel(
            typeof(BasicIfKernels),
            nameof(BasicIfKernels.NestedIfKernel)));
        var regions = IfConditionConversion.FindRegions(method, 64, 256);
        Assert.Empty(regions);
    }

    [Theory]
    [InlineData(nameof(Snippets.Tautology), 1)]
    [InlineData(nameof(Snippets.CommutedTautology), 1)]
    [InlineData(nameof(Snippets.Contradiction), 2)]
    [InlineData(nameof(Snippets.CommutedContradiction), 2)]
    [InlineData(nameof(Snippets.NestedTautology), 1)]
    [InlineData(nameof(Snippets.NestedContradiction), 2)]
    [InlineData(nameof(Snippets.InverseTautology), 1)]
    [InlineData(nameof(Snippets.SwappedTautology), 1)]
    [InlineData(nameof(Snippets.FloatTautology), 1)]
    [InlineData(nameof(Snippets.FloatContradiction), 2)]
    [InlineData(nameof(Snippets.FloatEqualTautology), 1)]
    public void ConstantCondition_FoldsTheBranch(string snippet, int expected)
    {
        // p || !p and p && !p fold to constant conditions, the branch vanishes
        // (also for float comparisons, whose negation is the unordered inverse)
        var method = OptimizeMethod(GetSnippet(snippet));
        Assert.Equal(expected, GetConstantReturnValue(method));
    }

    [Theory]
    [InlineData(nameof(Snippets.FloatInverseOrdered))]
    [InlineData(nameof(Snippets.FloatSwappedOrdered))]
    [InlineData(nameof(Snippets.FloatNegatedSwapped))]
    public void UnorderedFloatCondition_KeepsTheBranch(string snippet)
    {
        // With NaN operands both ordered comparisons are false, so these
        // disjunctions are false for NaN and may not fold to constant true.
        // The matching conjunction a < b && a >= b is a contradiction for all
        // inputs, its semantics are covered by the execution truth table
        var method = OptimizeMethod(GetSnippet(snippet));
        Assert.False(IsConstantReturn(method));
    }

    [Theory]
    [InlineData(typeof(Snippets), nameof(Snippets.NestedLadder))]
    [InlineData(typeof(BasicIfKernels), nameof(BasicIfKernels.IfAndOrKernel))]
    public void FoldedConditions_ContainNoTrivialLogic(System.Type type, string name)
    {
        // The residual conditions of branch ladders combine edge predicates with
        // their complements, e.g. (a <= 0) & (a > 0) for the else-if exit of
        // IfAndOrKernel
        var method = OptimizeMethod(
            CompilationTestBaseAccessor.GetKernel(type, name));
        AssertNoTrivialLogic(method);
    }

    #endregion

    protected override void Dispose(bool disposing)
    {
        _helper.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>
/// Small helper mirroring <see cref="CompilationTestBase.GetKernel"/> for
/// non-derived test classes.
/// </summary>
file static class CompilationTestBaseAccessor
{
    public static MethodInfo GetKernel(System.Type kernelClass, string name) =>
        kernelClass.GetMethod(
            name,
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
        .AsNotNull();
}
