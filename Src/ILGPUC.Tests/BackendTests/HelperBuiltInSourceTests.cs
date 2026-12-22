// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: HelperBuiltInSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Linq;
using System.Runtime.CompilerServices;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that Metal passes a kernel built-in to the helper methods that read it
/// or call a helper that does, and to no other helper method.
/// </summary>
public sealed class HelperBuiltInSourceTests(ITestOutputHelper output)
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int PlainHelper(int value) => value * 3 + 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int LaneHelper() => Warp.LaneIndex;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int CallerHelper(int value) => LaneHelper() + value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int WarpPositionHelper() => Warp.Index * 100 + Warp.Dimension;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int GroupHelper() => Group.Index + Group.Dimension;

    /// <summary>
    /// A kernel calling helpers that read no, one or several built-ins.
    /// </summary>
    internal static void HelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        output[index] = PlainHelper(index) + CallerHelper(index) +
            WarpPositionHelper() + GroupHelper();
    }

    /// <summary>
    /// Returns the parameter list of the declaration of a generated helper.
    /// </summary>
    private static string GetSignature(string source, string helperName)
    {
        var declaration = source
            .Split('\n')
            .First(line => line.StartsWith("int method_" + helperName + "_",
                StringComparison.Ordinal) &&
                line.TrimEnd().EndsWith(");", StringComparison.Ordinal));
        int open = declaration.IndexOf('(', StringComparison.Ordinal);
        return declaration[(open + 1)..declaration.LastIndexOf(')')];
    }

    private string GenerateSource(BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var source = helper.GenerateBackendCode(
            typeof(HelperBuiltInSourceTests).GetMethod(
                nameof(HelperKernel),
                System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Static)!,
            backend).SourceCode;
        output.WriteLine(source);
        return source;
    }

    [Fact]
    public void Metal_HelperWithoutBuiltIns_TakesNone() =>
        Assert.Equal(
            "int param_0_value",
            GetSignature(GenerateSource(BackendType.Metal), nameof(PlainHelper)));

    [Fact]
    public void Metal_HelperReadingOneBuiltIn_TakesOnlyThatBuiltIn()
    {
        var source = GenerateSource(BackendType.Metal);
        Assert.Equal(
            "uint thread_index_in_simdgroup",
            GetSignature(source, nameof(LaneHelper)));
        Assert.Equal(
            "uint simdgroup_index_in_threadgroup",
            GetSignature(source, nameof(WarpPositionHelper)));
    }

    [Fact]
    public void Metal_HelperCallingHelperReadingBuiltIn_PassesItOn()
    {
        var source = GenerateSource(BackendType.Metal);
        Assert.Equal(
            "int param_0_value, uint thread_index_in_simdgroup",
            GetSignature(source, nameof(CallerHelper)));
        Assert.Matches(
            @"method_LaneHelper_\d+\(thread_index_in_simdgroup\)",
            source);
    }

    /// <summary>
    /// The group and grid constants are passed as IR parameters of the helper by
    /// the kernel lowering, so no second built-in parameter is added for them.
    /// </summary>
    [Fact]
    public void Metal_HelperReadingGroupConstants_TakesNoBuiltIns() =>
        Assert.Equal(
            "int param_0_groupIdx, int param_1_groupDim",
            GetSignature(GenerateSource(BackendType.Metal), nameof(GroupHelper)));

    /// <summary>
    /// Backends that have no built-in parameters pass none on.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.OpenCL)]
    public void OtherBackends_HelpersTakeNoBuiltIns(BackendType backend)
    {
        var source = GenerateSource(backend);
        Assert.DoesNotContain("thread_index_in_simdgroup", source);
        Assert.DoesNotContain("simdgroup_index_in_threadgroup", source);
    }

    private static readonly string[] BuiltIns =
        ["thread_position_in_grid", "threads_per_simdgroup"];

    /// <summary>
    /// A built-in expression is matched to the declared built-in it starts with,
    /// whatever member it reads.
    /// </summary>
    [Theory]
    [InlineData("thread_position_in_grid.x", "thread_position_in_grid")]
    [InlineData("threads_per_simdgroup", "threads_per_simdgroup")]
    public void BuiltInExpression_IsMatchedToItsName(string expression, string name) =>
        Assert.Equal(name, GenerationContext.GetBuiltInName(expression, BuiltIns));

    /// <summary>
    /// An emitter that wraps a built-in in a cast, or that returns another name,
    /// is an internal error instead of a helper that silently lacks the built-in
    /// parameter.
    /// </summary>
    [Theory]
    [InlineData("(int)thread_position_in_grid.x")]
    [InlineData("thread_position_in_threadgroup.x")]
    [InlineData("")]
    public void WrappedBuiltInExpression_IsAnInternalError(string expression) =>
        Assert.Throws<InvalidOperationException>(
            () => GenerationContext.GetBuiltInName(expression, BuiltIns));
}
