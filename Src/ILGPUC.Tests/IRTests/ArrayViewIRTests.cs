// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ArrayViewIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.IRTests;

public sealed class ArrayViewIRTests : CompilationTestBase
{
    public ArrayViewIRTests(ITestOutputHelper output) : base(output) { }

    // --- AfterFrontend ---

    [Fact]
    public void Length_AfterFrontend() =>
        VerifyAfterFrontend(GetKernel(
            typeof(ArrayViewKernels), nameof(ArrayViewKernels.LengthKernel)));

    [Fact]
    public void IsValid_AfterFrontend() =>
        VerifyAfterFrontend(GetKernel(
            typeof(ArrayViewKernels), nameof(ArrayViewKernels.IsValidKernel)));

    [Fact]
    public void LoadStore_AfterFrontend() =>
        VerifyAfterFrontend(GetKernel(
            typeof(ArrayViewKernels), nameof(ArrayViewKernels.LoadStoreKernel)));

    [Fact]
    public void SubView_AfterFrontend() =>
        VerifyAfterFrontend(GetKernel(
            typeof(ArrayViewKernels), nameof(ArrayViewKernels.SubViewKernel)));

    [Fact]
    public void AlignTo_AfterFrontend() =>
        VerifyAfterFrontend(GetKernel(
            typeof(ArrayViewKernels), nameof(ArrayViewKernels.AlignToKernel)));

    // --- AfterGlobalOpt ---

    [Theory]
    [MemberData(nameof(TestTypes.OptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void Length_AfterGlobalOpt(OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterGlobalOpt(GetKernel(
            typeof(ArrayViewKernels), nameof(ArrayViewKernels.LengthKernel)), opt, mode);

    [Theory]
    [MemberData(nameof(TestTypes.OptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void IsValid_AfterGlobalOpt(OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterGlobalOpt(GetKernel(
            typeof(ArrayViewKernels), nameof(ArrayViewKernels.IsValidKernel)), opt, mode);

    [Theory]
    [MemberData(nameof(TestTypes.OptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void LoadStore_AfterGlobalOpt(OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterGlobalOpt(GetKernel(
            typeof(ArrayViewKernels), nameof(ArrayViewKernels.LoadStoreKernel)), opt, mode);

    [Theory]
    [MemberData(nameof(TestTypes.OptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void SubView_AfterGlobalOpt(OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterGlobalOpt(GetKernel(
            typeof(ArrayViewKernels), nameof(ArrayViewKernels.SubViewKernel)), opt, mode);

    // --- AfterBackendTransforms ---

    [Theory]
    [MemberData(nameof(TestTypes.BackendTypesAndOptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void Length_AfterBackendTransforms(BackendType backend, OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterBackendTransforms(GetKernel(
            typeof(ArrayViewKernels), nameof(ArrayViewKernels.LengthKernel)),
            backend, opt, mode);

    [Theory]
    [MemberData(nameof(TestTypes.BackendTypesAndOptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void AlignTo_AfterBackendTransforms(BackendType backend, OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterBackendTransforms(GetKernel(
            typeof(ArrayViewKernels), nameof(ArrayViewKernels.AlignToKernel)),
            backend, opt, mode);

    /// <summary>
    /// AsAligned keeps the alignment check of <c>ArrayView.AsAlignedInternal</c>
    /// as a debug assertion on the device address of the view, which disabled
    /// assertions remove. Kernels do not evaluate assertions, so the condition is
    /// evaluated here for views at several addresses and of several lengths: it
    /// holds if no element of the view lies in front of its first aligned
    /// address.
    /// </summary>
    [Theory]
    [InlineData(nameof(ArrayViewKernels.AsAligned16Kernel), true)]
    [InlineData(nameof(ArrayViewKernels.AsAligned16Kernel), false)]
    [InlineData(nameof(ArrayViewKernels.AsAlignedKernel), true)]
    [InlineData(nameof(ArrayViewKernels.AsAlignedKernel), false)]
    public void AsAligned_AssertsAlignment(string kernelName, bool enableAssertions)
    {
        var kernel = GetKernel(typeof(ArrayViewKernels), kernelName);
        var properties = new CompilationProperties
        {
            EnableAssertions = enableAssertions,
        };
        using var helper = new CompilationHelper();
        var module = helper.CompileToModule(
            kernel,
            properties,
            null,
            null,
            out var failedMethods);
        Assert.Empty(failedMethods);
        module = OptimizationLevel.O1.CreateTransformer().Apply(
            properties, helper.TypeManager, module);

        // AsAligned verifies alignments that are not constant with another
        // assertion, which does not read the address of the view
        int numAssertions = 0;
        var alignmentChecks = new List<DebugAssertOperation>();
        foreach (var method in module.Methods)
        {
            if (!method.HasImplementation)
                continue;
            foreach (var block in method.Blocks)
            {
                foreach (var value in block.Values)
                {
                    if (value is not DebugAssertOperation assertion)
                        continue;
                    ++numAssertions;
                    if (ReadsAddress(assertion.Condition))
                        alignmentChecks.Add(assertion);
                }
            }
        }
        if (!enableAssertions)
        {
            Assert.Equal(0, numAssertions);
            return;
        }
        var alignmentCheck = Assert.Single(alignmentChecks);

        // The check is one of the ILGPU library, which is not reported as an
        // unchecked assertion of the kernel
        Assert.All(
            alignmentChecks,
            assertion => Assert.True(assertion.IsLibraryCheck));
        var condition = alignmentCheck.Condition;

        // AsAligned16Kernel views integers, AsAlignedKernel views longs and
        // takes the alignment as a parameter
        bool isConstant = kernelName == nameof(ArrayViewKernels.AsAligned16Kernel);
        long elementSize = isConstant ? sizeof(int) : sizeof(long);
        foreach (long alignment in isConstant ? [16L] : new[] { 8L, 16L, 32L })
        {
            for (long address = 0; address < 3 * alignment; address += elementSize)
            {
                foreach (long length in new[] { 0L, 1L, 8L })
                {
                    long elementsToSkip = Math.Min(
                        (alignment - address % alignment) % alignment / elementSize,
                        length);
                    Assert.True(
                        elementsToSkip == 0 ==
                            (Evaluate(condition, address, length, alignment) != 0),
                        $"address {address}, length {length}, alignment {alignment}");
                }
            }
        }
    }

    /// <summary>
    /// Returns true if the given value reads the address of a view.
    /// </summary>
    private static bool ReadsAddress(Value value) =>
        value is PointerAsIntCast ||
        value is not Method && value.Values.ToArray().Any(ReadsAddress);

    /// <summary>
    /// Evaluates the condition of an alignment assertion for a view at the given
    /// address and of the given length, and the given alignment parameter.
    /// </summary>
    private static long Evaluate(
        Value value,
        long address,
        long length,
        long alignment)
    {
        long Eval(Value operand) => Evaluate(operand, address, length, alignment);
        return value switch
        {
            PrimitiveValue constant => constant.Int64Value,
            PointerAsIntCast => address,
            GetViewLength => length,
            Parameter { Name: "alignment" } => alignment,
            ConvertValue convert => Eval(convert.Value),
            Predicate predicate => Eval(predicate.Condition) != 0
                ? Eval(predicate.TrueValue)
                : Eval(predicate.FalseValue),
            CompareValue compare => compare.Kind switch
            {
                CompareKind.Equal => Eval(compare.Left) == Eval(compare.Right),
                CompareKind.NotEqual => Eval(compare.Left) != Eval(compare.Right),
                CompareKind.LessThan => Eval(compare.Left) < Eval(compare.Right),
                CompareKind.LessEqual => Eval(compare.Left) <= Eval(compare.Right),
                CompareKind.GreaterThan => Eval(compare.Left) > Eval(compare.Right),
                _ => Eval(compare.Left) >= Eval(compare.Right),
            } ? 1 : 0,
            BinaryArithmeticValue arithmetic => Apply(
                arithmetic.Kind,
                Eval(arithmetic.Left),
                Eval(arithmetic.Right)),
            _ => throw new NotSupportedException(value.ToString()),
        };
    }

    /// <summary>
    /// Applies the given binary arithmetic operation.
    /// </summary>
    private static long Apply(BinaryArithmeticKind kind, long left, long right) =>
        kind switch
        {
            BinaryArithmeticKind.Add => left + right,
            BinaryArithmeticKind.Sub => left - right,
            BinaryArithmeticKind.Mul => left * right,
            BinaryArithmeticKind.Div => left / right,
            BinaryArithmeticKind.And => left & right,
            BinaryArithmeticKind.Or => left | right,
            BinaryArithmeticKind.Min => Math.Min(left, right),
            _ => throw new NotSupportedException(kind.ToString()),
        };
}
