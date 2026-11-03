// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LogBaseSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that the C-family backends return NaN for the logarithm to a base of
/// 1, and to a base of 0 or +infinity unless the value is 1, like .NET does,
/// instead of dividing the logarithms of the value and the base.
/// </summary>
public sealed class LogBaseSourceTests
{
    private const string Float = nameof(FloatArithmeticKernels.FloatLogBaseKernel);
    private const string Double = nameof(FloatArithmeticKernels.DoubleLogBaseKernel);
    private const string Half = nameof(FloatArithmeticKernels.HalfLogBaseKernel);

    /// <summary>
    /// Returns the pattern of the selection for the given operand atoms (a value
    /// and a base, each possibly widened). The atoms are captured once and
    /// matched again by name, so the test does not depend on how often or where
    /// the emitter repeats an operand.
    /// </summary>
    private static string SelectionPattern(string widening)
    {
        var atom = Regex.Escape(widening) + @"tmp_\d+";
        return $@"\((?<base>{atom}) == 1\.0f \|\| \((?<value>{atom}) != 1\.0f && " +
            @"\(\k<base> == 0\.0f \|\| \k<base> == INFINITY\)\) \? NAN : " +
            @"log\(\k<value>\) / log\(\k<base>\)\)";
    }

    /// <summary>
    /// The quotient of the logarithms is selected only if the base is neither
    /// 1 nor, for a value other than 1, 0 or +infinity.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda, Float, "")]
    [InlineData(BackendType.Cuda, Double, "")]
    [InlineData(BackendType.Cuda, Half, "(float)")]
    [InlineData(BackendType.ROCm, Float, "")]
    [InlineData(BackendType.ROCm, Double, "")]
    [InlineData(BackendType.ROCm, Half, "(float)")]
    [InlineData(BackendType.OpenCL, Float, "")]
    [InlineData(BackendType.OpenCL, Double, "")]
    [InlineData(BackendType.OpenCL, Half, "(float)")]
    [InlineData(BackendType.Metal, Float, "")]
    [InlineData(BackendType.Metal, Half, "(float)")]
    public void LogBase_SelectsNaNForDegenerateBases(
        BackendType backend,
        string kernelName,
        string widening)
    {
        var kernel = typeof(FloatArithmeticKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper(backend);

        var source = helper.GenerateBackendCode(kernel, backend).SourceCode;
        Assert.Matches(SelectionPattern(widening), source);
    }
}
