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

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System;
using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Half kernel for <see cref="MinMaxSourceTests"/>. Declared outside the
/// <c>ILGPUC.Tests.Kernels</c> namespace so that <see cref="KernelRegistry"/> does
/// not add it to the shared backend corpus.
/// </summary>
static class HalfMinMaxKernels
{
    public static void HalfMinMaxKernel(
        Index1D index,
        ArrayView1D<Half, Stride1D.Dense> a,
        ArrayView1D<Half, Stride1D.Dense> b,
        ArrayView1D<Half, Stride1D.Dense> result)
    {
        result[index] = XMath.Max(a[index], b[index]) - XMath.Min(a[index], b[index]);
    }
}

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
    // XMath.Max and XMath.Min of Half values compile to the float minimum and
    // maximum of the widened operands, which get the tie case where float does
    [InlineData(BackendType.Metal, "HalfMinMaxKernel", true)]
    [InlineData(BackendType.OpenCL, "HalfMinMaxKernel", true)]
    [InlineData(BackendType.Cuda, "HalfMinMaxKernel", false)]
    [InlineData(BackendType.ROCm, "HalfMinMaxKernel", false)]
    public void SignedZeros_AreOrderedWhereNeeded(
        BackendType backend,
        string kernelName,
        bool ordered)
    {
        var kernel = (typeof(FloatArithmeticKernels).GetMethod(kernelName) ??
            typeof(HalfMinMaxKernels).GetMethod(kernelName))!;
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

        // One tie case for max and one for min: equal operands, of which the
        // sign of the first selects an operand (all widened to float for Half)
        const string Operand = @"(\(float\))?tmp_\d+";
        var tie = new Regex(
            $@"(?<a>{Operand}) == (?<b>{Operand}) \? " +
            @"\(signbit\(\k<a>\) \? (\k<a>|\k<b>) : (\k<a>|\k<b>)\)");
        Assert.Equal(ordered ? 2 : 0, tie.Matches(source).Count);
    }
}
