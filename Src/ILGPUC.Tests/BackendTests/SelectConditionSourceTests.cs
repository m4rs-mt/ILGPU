// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SelectConditionSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System.Text.RegularExpressions;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that a conditional used as the condition of another conditional is
/// parenthesized. Without the parentheses, c ? a : b ? x : y reads as
/// c ? a : (b ? x : y): the native compilers return a or b instead of x or y,
/// and the C# compiler of the CPU backend rejects the mixed types.
/// </summary>
public sealed class SelectConditionSourceTests
{
    private static readonly BackendType[] Backends =
    [
        BackendType.CPU,
        BackendType.Metal,
        BackendType.Cuda,
        BackendType.OpenCL,
        BackendType.ROCm,
    ];

    private static readonly string[] ConditionKernels =
    [
        nameof(SelectConditionKernels.SelectOfSelectConditionKernel),
        nameof(SelectConditionKernels.NotSelectConditionKernel),
        nameof(SelectConditionKernels.NotSelectBoolStoreKernel),
        nameof(SelectConditionKernels.SharedSelectConditionKernel),
    ];

    private static readonly Regex Comments =
        new(@"//[^\n]*|/\*.*?\*/", RegexOptions.Compiled | RegexOptions.Singleline);

    /// <summary>
    /// A conditional in the false arm of another conditional that is not
    /// parenthesized: c ? a : b ? x : y.
    /// </summary>
    private static readonly Regex UnparenthesizedFalseArm =
        new(@"\?[^;()?:]*:[^;()?:]*\?", RegexOptions.Compiled);

    /// <summary>
    /// A parenthesized conditional in the false arm of another conditional:
    /// c ? a : (d ? x : y).
    /// </summary>
    private static readonly Regex ParenthesizedFalseArm =
        new(
            @"\? [^;()?:]+ : \([^;()?:]+ \? [^;()?:]+ : [^;()?:]+\)",
            RegexOptions.Compiled);

    /// <summary>
    /// A parenthesized conditional followed by the question mark of its parent.
    /// </summary>
    private static readonly Regex ParenthesizedCondition =
        new(@"\([^;()?:]*\?[^;()?:]*:[^;()?:]*\) \?", RegexOptions.Compiled);

    public static TheoryData<BackendType, string> ConditionCases
    {
        get
        {
            var data = new TheoryData<BackendType, string>();
            foreach (var backend in Backends)
            {
                foreach (var kernel in ConditionKernels)
                    data.Add(backend, kernel);
            }
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(ConditionCases))]
    public void ConditionalCondition_IsParenthesized(
        BackendType backend,
        string kernelName)
    {
        var code = GenerateCode(backend, kernelName);

        Assert.DoesNotMatch(UnparenthesizedFalseArm, code);
        Assert.Matches(ParenthesizedCondition, code);
    }

    /// <summary>
    /// A comparison as the condition keeps its compact form: it is not wrapped
    /// in parentheses, since it binds tighter than the conditional operator.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.ROCm)]
    public void ComparisonCondition_IsNotParenthesized(BackendType backend)
    {
        var code = GenerateCode(
            backend,
            nameof(SelectConditionKernels.ComparisonConditionKernel));

        Assert.Matches(@"\w+ > \w+ \? \w+ : \w+", code);
        Assert.DoesNotMatch(@"\([^;()?:]*[<>=][^;()?:]*\) \?", code);
    }

    /// <summary>
    /// A conditional in the false arm of another conditional stays correctly
    /// associated: it is parenthesized there, as in c ? a : (d ? x : y). The
    /// kernel has a bool parameter as the outer condition, which the optimizer
    /// does not invert, so that the source has a conditional in a false arm.
    /// The test fails if the emitter leaves that conditional unparenthesized.
    /// </summary>
    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.ROCm)]
    public void ConditionalInFalseArm_IsParenthesized(BackendType backend)
    {
        var code = GenerateCode(
            backend,
            nameof(SelectConditionKernels.SelectInFalseArmOfValuesKernel));

        Assert.Matches(ParenthesizedFalseArm, code);
        Assert.DoesNotMatch(UnparenthesizedFalseArm, code);
    }

    /// <summary>
    /// Generates the source of a <see cref="SelectConditionKernels"/> kernel
    /// without its comments.
    /// </summary>
    private static string GenerateCode(BackendType backend, string kernelName)
    {
        var kernel = typeof(SelectConditionKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(backend);
        var source = AssertionRecorder.Run(
            () => helper.GenerateBackendCode(kernel, backend)).SourceCode;
        Assert.False(string.IsNullOrWhiteSpace(source));
        return Comments.Replace(source, string.Empty);
    }
}
