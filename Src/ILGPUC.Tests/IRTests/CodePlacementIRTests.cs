// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CodePlacementIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Util;
using ILGPUC.IR;
using ILGPUC.IR.Analyses;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.PureValues;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Unit-level tests of the placement of faulting divisions by
/// <see cref="CodePlacement"/>: a division that can fault must not be hoisted
/// above the guard that protects it.
/// </summary>
public sealed class CodePlacementIRTests : DisposeBase
{
    private readonly CompilationHelper _helper = new();

    #region Snippets

    private static class Snippets
    {
        public static int DivMinusOne(int a, int b) => b > 0 ? a / -1 : a;

        public static int RemMinusOne(int a, int b) => b > 0 ? a % -1 : a;

        public static long DivMinusOneLong(long a, int b) => b > 0 ? a / -1L : a;

        public static int DivTwo(int a, int b) => b > 0 ? a / 2 : a;

        public static uint DivAllOnesUnsigned(uint a, int b) =>
            b > 0 ? a / uint.MaxValue : a;
    }

    #endregion

    #region Helpers

    private static MethodInfo GetSnippet(string name) =>
        typeof(Snippets).GetMethod(
            name, BindingFlags.Public | BindingFlags.Static).AsNotNull();

    /// <summary>
    /// Compiles the method, applies the basic optimizations (but no
    /// if-conversion, so that the guard stays a branch) and returns the block
    /// the code placement puts the division or remainder into together with
    /// the entry block of the method.
    /// </summary>
    private (BasicBlock Placed, BasicBlock Entry) PlaceDivision(MethodInfo method)
    {
        var props = new CompilationProperties(
            OptimizationLevel: OptimizationLevel.O1)
            .WithMode(CompilationMode.Release);
        var module = _helper.CompileToModule(method, props);

        var builder = Transformer.CreateBuilder();
        builder.AddDebugSetter();
        builder.AddBasicOptimizations();
        var entryPoint = builder
            .ToTransformer()
            .Apply(props, _helper.TypeManager, module)
            .EntryPoint;

        var placement = entryPoint.CreateCodePlacement();
        foreach (var placedBlock in placement)
        {
            foreach (var value in placedBlock)
            {
                if (value is BinaryArithmeticValue arithmetic &&
                    (arithmetic.Kind == BinaryArithmeticKind.Div ||
                    arithmetic.Kind == BinaryArithmeticKind.Rem))
                {
                    return (placedBlock.BasicBlock, entryPoint.EntryBlock);
                }
            }
        }
        Assert.Fail("No division or remainder was placed");
        return default;
    }

    #endregion

    #region Tests

    [Theory]
    [InlineData(nameof(Snippets.DivMinusOne))]
    [InlineData(nameof(Snippets.RemMinusOne))]
    [InlineData(nameof(Snippets.DivMinusOneLong))]
    public void DivisionByMinusOne_StaysBehindItsGuard(string snippet)
    {
        // A signed division by -1 overflows for the minimum value, so it must
        // not be hoisted into the entry block above the guard
        var (placed, entry) = PlaceDivision(GetSnippet(snippet));
        Assert.NotSame(entry, placed);
    }

    [Theory]
    [InlineData(nameof(Snippets.DivTwo))]
    [InlineData(nameof(Snippets.DivAllOnesUnsigned))]
    public void DivisionByNonFaultingConstant_IsHoisted(string snippet)
    {
        // Divisions that cannot fault have no reason to stay behind the guard
        var (placed, entry) = PlaceDivision(GetSnippet(snippet));
        Assert.Same(entry, placed);
    }

    #endregion

    protected override void Dispose(bool disposing)
    {
        _helper.Dispose();
        base.Dispose(disposing);
    }
}
