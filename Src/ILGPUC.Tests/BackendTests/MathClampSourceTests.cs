// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MathClampSourceTests.cs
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
/// Checks that Math.Clamp(float) and Math.Clamp(double) compare the value with the
/// bounds, as .NET does, instead of using min and max, which propagate NaN bounds
/// and order signed zeros like float.Clamp.
/// </summary>
public sealed class MathClampSourceTests
{
    private static string GenerateSource(BackendType backend, string kernelName)
    {
        var kernel = typeof(FloatArithmeticKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(backend);
        return helper.GenerateBackendCode(kernel, backend).SourceCode;
    }

    /// <summary>
    /// The C-like sources select min if min &gt; max or value &lt; min, else max if
    /// value &gt; max, else the value, without fmin, fmax or NaN checks.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda, nameof(FloatArithmeticKernels.MathClampFloatKernel))]
    [InlineData(BackendType.Cuda, nameof(FloatArithmeticKernels.MathClampDoubleKernel))]
    [InlineData(BackendType.OpenCL, nameof(FloatArithmeticKernels.MathClampFloatKernel))]
    [InlineData(BackendType.OpenCL, nameof(FloatArithmeticKernels.MathClampDoubleKernel))]
    [InlineData(BackendType.ROCm, nameof(FloatArithmeticKernels.MathClampFloatKernel))]
    [InlineData(BackendType.ROCm, nameof(FloatArithmeticKernels.MathClampDoubleKernel))]
    [InlineData(BackendType.Metal, nameof(FloatArithmeticKernels.MathClampFloatKernel))]
    public void Source_ComparesWithBounds(BackendType backend, string kernelName)
    {
        var source = GenerateSource(backend, kernelName);
        Assert.Matches(
            new Regex(
                @"(?<min>tmp_\d+) > (?<max>tmp_\d+) \| (?<value>tmp_\d+) < \k<min> " +
                @"\? \k<min> : \(\k<value> > \k<max> \? \k<max> : \k<value>\)"),
            source);
        Assert.DoesNotMatch(@"\bfmin|\bfmax|\bisnan", source);
    }

    /// <summary>
    /// The CPU kernels compare and select, without Min and Max.
    /// </summary>
    [Theory]
    [InlineData(nameof(FloatArithmeticKernels.MathClampFloatKernel), "float")]
    [InlineData(nameof(FloatArithmeticKernels.MathClampDoubleKernel), "double")]
    public void CpuSource_ComparesWithBounds(string kernelName, string type)
    {
        var source = GenerateSource(BackendType.CPU, kernelName);
        Assert.Contains($"CPUMathIntrinsics.GreaterThan<{type}>(", source);
        Assert.Contains($"CPUMathIntrinsics.LessThan<{type}>(", source);
        Assert.Contains($"CPUVectorIntrinsics.Select<{type}>(", source);
        Assert.DoesNotMatch(@"CPUMathIntrinsics\.(Min|Max)<", source);
    }
}
