// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FloatSimplificationIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
using ILGPUC.IR;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Float simplifications with constants keep IEEE 754 results in the default math
/// mode and are applied in the fast math modes.
/// </summary>
public sealed class FloatSimplificationIRTests(ITestOutputHelper output)
    : CompilationTestBase(output)
{
    private string Dump(string kernel, MathMode mathMode, OptimizationLevel opt) =>
        DumpIRString(
            GetKernel(typeof(FloatArithmeticKernels), kernel),
            IRDumpPoint.AfterGlobalOpt,
            new CompilationProperties(OptimizationLevel: opt, MathMode: mathMode));

    private static int Count(string ir, string op) => ir.Split(op).Length - 1;

    /// <summary>
    /// Operations that are identities for every float value including signed zeros
    /// are removed in every math mode.
    /// </summary>
    [Theory]
    [InlineData(nameof(FloatArithmeticKernels.FloatAddNegativeZeroKernel), MathMode.Default)]
    [InlineData(nameof(FloatArithmeticKernels.FloatAddNegativeZeroKernel), MathMode.Fast)]
    [InlineData(
        nameof(FloatArithmeticKernels.FloatAddNegativeZeroKernel),
        MathMode.Fast32BitOnly)]
    [InlineData(nameof(FloatArithmeticKernels.FloatSubPositiveZeroKernel), MathMode.Default)]
    [InlineData(nameof(FloatArithmeticKernels.FloatSubPositiveZeroKernel), MathMode.Fast)]
    [InlineData(
        nameof(FloatArithmeticKernels.FloatSubPositiveZeroKernel),
        MathMode.Fast32BitOnly)]
    public void IEEEIdentities_AreRemoved(string kernel, MathMode mathMode)
    {
        var ir = Dump(kernel, mathMode, OptimizationLevel.O1);
        Assert.DoesNotContain("fadd", ir);
        Assert.DoesNotContain("fsub", ir);
    }

    /// <summary>
    /// Adding +0.0, subtracting -0.0 and subtracting from +0.0 change the sign of
    /// a zero or negate a value, so they are only simplified in the fast math modes.
    /// </summary>
    [Theory]
    [InlineData(nameof(FloatArithmeticKernels.FloatAddPositiveZeroKernel), "fadd")]
    [InlineData(nameof(FloatArithmeticKernels.FloatSubNegativeZeroKernel), "fsub")]
    [InlineData(nameof(FloatArithmeticKernels.FloatSubPositiveZeroFromKernel), "fsub")]
    public void SignedZeroOperations_AreKeptInDefaultMathMode(string kernel, string op)
    {
        var ir = Dump(kernel, MathMode.Default, OptimizationLevel.O1);
        Assert.Equal(1, Count(ir, op));
    }

    [Theory]
    [InlineData(nameof(FloatArithmeticKernels.FloatAddPositiveZeroKernel), "fadd")]
    [InlineData(nameof(FloatArithmeticKernels.FloatSubNegativeZeroKernel), "fsub")]
    [InlineData(nameof(FloatArithmeticKernels.FloatSubPositiveZeroFromKernel), "fsub")]
    public void SignedZeroOperations_AreRemovedInFastMathMode(string kernel, string op)
    {
        foreach (var mathMode in new[] { MathMode.Fast, MathMode.Fast32BitOnly })
        {
            var ir = Dump(kernel, mathMode, OptimizationLevel.O1);
            Assert.Equal(0, Count(ir, op));
        }
    }

    /// <summary>
    /// 0.0 - x becomes a negation only in the fast math modes, while -0.0 - x is
    /// always -x.
    /// </summary>
    [Theory]
    [InlineData(nameof(FloatArithmeticKernels.FloatSubPositiveZeroFromKernel), MathMode.Fast)]
    [InlineData(nameof(FloatArithmeticKernels.FloatSubPositiveZeroFromKernel), MathMode.Fast32BitOnly)]
    [InlineData(nameof(FloatArithmeticKernels.FloatSubNegativeZeroFromKernel), MathMode.Default)]
    [InlineData(nameof(FloatArithmeticKernels.FloatSubNegativeZeroFromKernel), MathMode.Fast)]
    [InlineData(nameof(FloatArithmeticKernels.FloatSubNegativeZeroFromKernel), MathMode.Fast32BitOnly)]
    public void ZeroMinusValue_BecomesNegation(string kernel, MathMode mathMode)
    {
        var ir = Dump(kernel, mathMode, OptimizationLevel.O1);
        Assert.DoesNotContain("fsub", ir);
        Assert.Equal(1, Count(ir, "fneg"));
    }

    /// <summary>
    /// Nested constants are reassociated only in the fast math modes, because
    /// (x + a) + b and x + (a + b) round differently.
    /// </summary>
    [Theory]
    [InlineData(nameof(FloatArithmeticKernels.FloatNestedAddKernel), "fadd")]
    [InlineData(nameof(FloatArithmeticKernels.FloatNestedSubKernel), "fsub")]
    [InlineData(nameof(FloatArithmeticKernels.FloatNestedMulKernel), "fmul")]
    public void NestedConstants_AreReassociatedOnlyInFastMathMode(string kernel, string op)
    {
        Assert.Equal(2, Count(Dump(kernel, MathMode.Default, OptimizationLevel.O1), op));
        Assert.Equal(1, Count(Dump(kernel, MathMode.Fast, OptimizationLevel.O1), op));
        Assert.Equal(
            1,
            Count(Dump(kernel, MathMode.Fast32BitOnly, OptimizationLevel.O1), op));
    }

    /// <summary>
    /// Nested integer constants are always combined.
    /// </summary>
    [Theory]
    [InlineData(MathMode.Default)]
    [InlineData(MathMode.Fast)]
    [InlineData(MathMode.Fast32BitOnly)]
    public void NestedIntConstants_AreAlwaysCombined(MathMode mathMode)
    {
        var ir = Dump(
            nameof(FloatArithmeticKernels.IntNestedAddKernel),
            mathMode,
            OptimizationLevel.O1);
        Assert.Equal(1, Count(ir, " add "));
    }
}
