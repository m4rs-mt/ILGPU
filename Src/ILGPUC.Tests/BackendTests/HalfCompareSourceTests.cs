// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: HalfCompareSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Backends.ROCm;
using ILGPUC.IR.PureValues;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that System.Half comparisons use the HIP comparison functions on ROCm,
/// whose <c>__half</c> operators <c>&lt;=</c> and <c>&gt;=</c> negate
/// <c>&lt;</c> and <c>&gt;</c> and are therefore true for NaN operands, and the
/// operators on the half operands themselves on CUDA, whose <c>__half</c>
/// operators are ordered.
/// </summary>
public sealed partial class HalfCompareSourceTests
{
    /// <summary>
    /// Matches a comparison between two temporaries, for example
    /// <c>tmp_2 &lt;= tmp_5</c> or <c>__hle(tmp_2, tmp_5)</c>.
    /// </summary>
    [GeneratedRegex(@"__h[a-z]+\(tmp_\d+, tmp_\d+\)|tmp_\d+ (<|<=|>|>=|==|!=) tmp_\d+")]
    private static partial Regex CompareRegex();

    private static MatchCollection GetCompares(
        BackendType backend,
        string kernelName = nameof(HalfPrecisionKernels.HalfCompareKernel))
    {
        var kernel = typeof(HalfPrecisionKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(backend);
        var source = helper.GenerateBackendCode(kernel, backend).SourceCode;
        return CompareRegex().Matches(source);
    }

    /// <summary>
    /// Checks all six comparisons in both their ordered and their unordered form
    /// (ordered: false for NaN operands; unordered: true for NaN operands).
    /// </summary>
    [Theory]
    [InlineData("Equal", false, "__heq(a, b)")]
    [InlineData("Equal", true, "__hequ(a, b)")]
    [InlineData("NotEqual", false, "(!__hequ(a, b))")]
    [InlineData("NotEqual", true, "__hneu(a, b)")]
    [InlineData("LessThan", false, "__hlt(a, b)")]
    [InlineData("LessThan", true, "__hltu(a, b)")]
    [InlineData("LessEqual", false, "__hle(a, b)")]
    [InlineData("LessEqual", true, "__hleu(a, b)")]
    [InlineData("GreaterThan", false, "__hgt(a, b)")]
    [InlineData("GreaterThan", true, "__hgtu(a, b)")]
    [InlineData("GreaterEqual", false, "__hge(a, b)")]
    [InlineData("GreaterEqual", true, "__hgeu(a, b)")]
    public void ROCm_EmitsHalfCompareFunctions(
        string kind,
        bool unordered,
        string expected) =>
        Assert.Equal(
            expected,
            new ROCmIntrinsicEmitter().EmitHalfCompare(
                Enum.Parse<CompareKind>(kind),
                unordered,
                "a",
                "b"));

    /// <summary>
    /// The comparisons of the kernel use the ordered functions, and the
    /// unordered one for <c>!=</c>, so that no <c>&lt;=</c> or <c>&gt;=</c>
    /// remains between <c>__half</c> temporaries.
    /// </summary>
    [Fact]
    public void ROCm_ComparesHalvesWithFunctions()
    {
        var compares = GetCompares(BackendType.ROCm);
        Assert.Equal(
            ["__hlt", "__hle", "__hgt", "__hge", "__heq", "__hneu"],
            compares.Select(
                compare => Regex.Match(compare.Value, @"^__h[a-z]+").Value));
    }

    /// <summary>
    /// The negated comparisons and <c>!=</c> of the unordered kernel use the
    /// unordered functions.
    /// </summary>
    [Fact]
    public void ROCm_ComparesUnorderedHalvesWithFunctions()
    {
        var compares = GetCompares(
            BackendType.ROCm,
            nameof(HalfPrecisionKernels.HalfCompareUnorderedKernel));
        Assert.Equal(
            ["__hgeu", "__hgtu", "__hleu", "__hltu", "__hneu"],
            compares
                .Select(compare => Regex.Match(compare.Value, @"^__h[a-z]+").Value)
                .Distinct()
                .Order());
    }

    /// <summary>
    /// CUDA's <c>__half</c> operators are ordered, so its comparisons keep
    /// their operators.
    /// </summary>
    [Fact]
    public void Cuda_ComparesHalvesNatively()
    {
        var compares = GetCompares(BackendType.Cuda);
        Assert.Equal(6, compares.Count);
        Assert.All(compares, compare => Assert.True(compare.Groups[1].Success));
    }
}
