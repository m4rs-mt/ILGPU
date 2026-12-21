// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NegationSourceTests.cs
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
/// Checks that a negation of a negation is not emitted as two adjacent minus
/// signs, which the native compilers read as the decrement operator: on a
/// variable it compiles and decrements the variable instead of negating it
/// twice, and on any other operand it fails to compile.
/// </summary>
public sealed class NegationSourceTests
{
    private static readonly BackendType[] Backends =
    [
        BackendType.CPU,
        BackendType.Metal,
        BackendType.Cuda,
        BackendType.OpenCL,
        BackendType.ROCm,
    ];

    private static readonly string[] DoubleNegationKernels =
    [
        nameof(NegationKernels.NegNegIntKernel),
        nameof(NegationKernels.NegNegLongKernel),
        nameof(NegationKernels.NegNegUIntKernel),
        nameof(NegationKernels.NegNegFloatKernel),
        nameof(NegationKernels.NegNegHalfKernel),
        nameof(NegationKernels.NegNegCastKernel),
        nameof(NegationKernels.NegNegScalarKernel),
        nameof(NegationKernels.NegNegGroupIndexKernel),
    ];

    private static readonly Regex Comments =
        new(@"//[^\n]*|/\*.*?\*/", RegexOptions.Compiled | RegexOptions.Singleline);

    public static TheoryData<BackendType, string> DoubleNegationCases
    {
        get
        {
            var data = new TheoryData<BackendType, string>();
            foreach (var backend in Backends)
            {
                foreach (var kernel in DoubleNegationKernels)
                    data.Add(backend, kernel);
            }
            return data;
        }
    }

    /// <summary>
    /// The inner negation is parenthesized on the backends that emit it inline;
    /// the CPU backend assigns it to a variable of its own.
    /// </summary>
    [Theory]
    [MemberData(nameof(DoubleNegationCases))]
    public void DoubleNegation_IsNotEmittedAsDecrement(
        BackendType backend,
        string kernelName)
    {
        var code = GenerateCode(backend, kernelName);

        Assert.DoesNotContain("--", code);
        Assert.DoesNotContain("++", code);
        if (backend != BackendType.CPU)
            Assert.Contains("-(-", code);
    }

    /// <summary>
    /// Prefix operators that do not form a different token with the preceding
    /// operator keep their compact form.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.ROCm)]
    public void NegatedOperands_AreNotParenthesized(BackendType backend)
    {
        var code = GenerateCode(backend, nameof(NegationKernels.NegatedOperandsKernel));

        Assert.DoesNotContain("--", code);
        Assert.Matches(@"\w - -\w", code);
        Assert.Matches(@"\w \+ -\w", code);
        Assert.Matches(@"\w - -1;", code);
        Assert.Matches(@"= -~\w", code);
        Assert.Matches(@"= ~-\w", code);
    }

    /// <summary>
    /// Generates the source of a <see cref="NegationKernels"/> kernel without
    /// its comments.
    /// </summary>
    private static string GenerateCode(BackendType backend, string kernelName)
    {
        var kernel = typeof(NegationKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(backend);
        var source = AssertionRecorder.Run(
            () => helper.GenerateBackendCode(kernel, backend)).SourceCode;
        Assert.False(string.IsNullOrWhiteSpace(source));
        return Comments.Replace(source, string.Empty);
    }
}
