// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: HostLayoutVerificationTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System;
using System.Text.RegularExpressions;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that the launchers of every backend verify once, before the first
/// launch, that the runtime lays out the value tuples of the parameters and of
/// the elements of the views in the parameters at the layout the kernel was compiled for:
/// the compiler measures the layout of value tuples on its own runtime.
/// </summary>
public sealed class HostLayoutVerificationTests
{
    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.Metal)]
    public void TupleParameters_AreVerified(BackendType backend)
    {
        var kernel = typeof(ValueTupleKernels)
            .GetMethod(nameof(ValueTupleKernels.HostTupleKernel))!;
        using var helper = new CompilationHelper();
        var (_, wrapper) = helper.GenerateLauncher(
            kernel,
            backend,
            launchParamTypeNames:
            [
                "ArrayView<ValueTuple<int, ValueTuple<int, int>>>",
                "int",
                "ValueTuple<int, ValueTuple<int, int>>",
                "ArrayView<ValueTuple<float, float, float>>",
            ]);

        Assert.Contains("VerifyHostLayouts();", wrapper, StringComparison.Ordinal);

        // The checks hold the size, the alignment and the offsets of the fields of
        // the types and of their nested types
        AssertCheck(
            wrapper,
            "VerifyViewElement",
            "typeof(ArrayView<ValueTuple<int, ValueTuple<int, int>>>), null",
            "16, 8, 2, 0, 8, 8, 8, 2, 0, 4");
        AssertCheck(
            wrapper,
            "Verify",
            "typeof(ValueTuple<int, ValueTuple<int, int>>)",
            "16, 8, 2, 0, 8, 8, 8, 2, 0, 4");
        AssertCheck(
            wrapper,
            "VerifyViewElement",
            "typeof(ArrayView<ValueTuple<float, float, float>>), null",
            "16, 8, 3, 0, 4, 8");
        Assert.DoesNotContain("typeof(int)", wrapper, StringComparison.Ordinal);
    }

    /// <summary>
    /// The views in structures holding views are marshaled field by field, but the
    /// kernel reads their elements at the layout of the compiler as well.
    /// </summary>
    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.Metal)]
    public void ViewsInStructuresHoldingViews_AreVerified(BackendType backend)
    {
        var kernel = typeof(ValueTupleKernels)
            .GetMethod(nameof(ValueTupleKernels.TupleElementViewKernel))!;
        using var helper = new CompilationHelper();
        var (_, wrapper) = helper.GenerateLauncher(
            kernel,
            backend,
            launchParamFieldAccessors: [["A", "V"]],
            launchParamTypeNames: ["TupleElementViewHolder"]);

        Assert.Contains("VerifyHostLayouts();", wrapper, StringComparison.Ordinal);
        AssertCheck(
            wrapper,
            "VerifyViewElement",
            "typeof(TupleElementViewHolder), \"V\"",
            "16, 8, 2, 0, 8, 8, 8, 2, 0, 4");
    }

    /// <summary>
    /// Asserts that the wrapper verifies the layout of the given type of the kernel.
    /// </summary>
    private static void AssertCheck(
        string wrapper,
        string method,
        string typeArguments,
        string layout) =>
        Assert.Matches(
            $@"HostLayoutVerifier\.{method}\(""[\w.]+"", " +
            Regex.Escape(typeArguments) +
            @", new\[\] \{ " +
            Regex.Escape(layout) +
            @" \}\);",
            wrapper);

    /// <summary>
    /// Kernels without value tuples in their parameters verify nothing.
    /// </summary>
    [Fact]
    public void ParametersWithoutTuples_AreNotVerified()
    {
        var kernel = typeof(ValueTupleKernels)
            .GetMethod(nameof(ValueTupleKernels.TupleCreateKernel))!;
        using var helper = new CompilationHelper();
        var (_, wrapper) = helper.GenerateLauncher(
            kernel,
            BackendType.CPU,
            launchParamTypeNames:
            [
                "ArrayView1D<int, Stride1D.Dense>",
                "ArrayView1D<float, Stride1D.Dense>",
            ]);
        Assert.DoesNotContain("VerifyHostLayout", wrapper, StringComparison.Ordinal);
    }
}
