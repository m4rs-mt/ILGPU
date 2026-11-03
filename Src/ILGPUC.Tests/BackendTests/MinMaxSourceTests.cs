// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MinMaxSourceTests.cs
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
/// Checks that float min and max order -0 below +0 on the backends whose native
/// min and max functions do not.
/// </summary>
public sealed class MinMaxSourceTests
{
    /// <summary>
    /// Metal's min and max and OpenCL's fmin and fmax may return either zero
    /// if the operands compare equal, so the signed zeros are ordered around
    /// them. PTX min and max and LLVM's minnum and maxnum, to which CUDA and
    /// ROCm compile, order -0 below +0 themselves.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Metal, "FloatMinMaxKernel", true)]
    [InlineData(BackendType.OpenCL, "FloatMinMaxKernel", true)]
    [InlineData(BackendType.OpenCL, "DoubleMinMaxKernel", true)]
    [InlineData(BackendType.Cuda, "FloatMinMaxKernel", false)]
    [InlineData(BackendType.Cuda, "DoubleMinMaxKernel", false)]
    [InlineData(BackendType.ROCm, "FloatMinMaxKernel", false)]
    [InlineData(BackendType.ROCm, "DoubleMinMaxKernel", false)]
    public void SignedZeros_AreOrderedWhereNeeded(
        BackendType backend,
        string kernelName,
        bool ordered)
    {
        var kernel = typeof(FloatArithmeticKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(backend);
        var source = helper.GenerateBackendCode(kernel, backend).SourceCode;

        if (backend == BackendType.Metal)
        {
            // Metal calls the helper functions of its prelude, which hold the
            // tie case: one call for max and one for min
            Assert.Equal(
                2,
                source.Split(" ? (metal::signbit(x) ? ", StringSplitOptions.None)
                    .Length - 1);
            Assert.Equal(
                ordered ? 2 : 0,
                Regex.Count(source, @"\bilgpu_m(?:in|ax)_nan\((?!T x)"));
            return;
        }

        // One tie case for max and one for min
        Assert.Equal(
            ordered ? 2 : 0,
            source.Split(" ? (signbit(", StringSplitOptions.None).Length - 1);
    }
}
