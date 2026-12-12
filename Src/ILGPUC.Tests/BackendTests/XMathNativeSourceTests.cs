// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: XMathNativeSourceTests.cs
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
using System.Text.RegularExpressions;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Kernels for the pairing of sine and cosine in <see cref="XMathNativeSourceTests"/>.
/// Declared outside the <c>ILGPUC.Tests.Kernels</c> namespace so that
/// <see cref="KernelRegistry"/> does not add them to the shared backend corpus.
/// </summary>
static class SinCosPairKernels
{
    public static void CosBeforeSinKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        ArrayView1D<float, Stride1D.Dense> output)
    {
        float x = data[index];
        float cos = MathF.Cos(x);
        float sin = MathF.Sin(x);
        output[index * 2] = cos;
        output[index * 2 + 1] = sin;
    }

    public static void SinCosInBranchesKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        ArrayView1D<float, Stride1D.Dense> output)
    {
        float x = data[index];
        if (x > 0.0f)
            output[index * 2] = MathF.Sin(x);
        else
            output[index * 2 + 1] = MathF.Cos(x);
    }

    public static void SinCosOfDifferentValuesKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        ArrayView1D<float, Stride1D.Dense> output)
    {
        float x = data[index];
        output[index * 2] = MathF.Sin(x);
        output[index * 2 + 1] = MathF.Cos(x + 1.0f);
    }
}

/// <summary>
/// Checks that cube roots, truncation, rounding and the sine and cosine of
/// the same value use the native functions of each language instead of their
/// software implementations: pow-based cube roots, select-based truncation
/// and bit manipulation for rounding.
/// </summary>
public sealed class XMathNativeSourceTests
{
    private static string Generate(BackendType backend, string kernelName) =>
        Generate(typeof(XMathNativeKernels), backend, kernelName);

    private static string Generate(Type type, BackendType backend, string kernelName)
    {
        var kernel = type.GetMethod(kernelName)!;
        using var helper = new CompilationHelper(backend);
        return AssertionRecorder.Run(
            () => helper.GenerateBackendCode(kernel, backend)).SourceCode;
    }

    private static void AssertCalls(string source, params string[] functions)
    {
        foreach (var function in functions)
            Assert.Matches($@"(?<![\w:]){Regex.Escape(function)}\(", source);
    }

    private static void AssertNoCalls(string source, params string[] functions)
    {
        foreach (var function in functions)
            Assert.DoesNotMatch($@"(?<![\w:]){Regex.Escape(function)}\(", source);
    }

    /// <summary>
    /// Float functions call the native single-precision functions; the sine and
    /// cosine of the same value are computed by one sincos call.
    /// </summary>
    [Theory]
    [InlineData(
        BackendType.Cuda,
        "cbrtf,truncf,rintf,roundf,sincosf",
        "powf,sinf,cosf,floorf,ceilf,copysign")]
    [InlineData(
        BackendType.ROCm,
        "cbrtf,truncf,rintf,roundf,sincosf",
        "powf,sinf,cosf,floorf,ceilf,copysign")]
    [InlineData(
        BackendType.OpenCL,
        "cbrt,trunc,rint,round,sincos",
        "pow,sin,cos,floor,ceil")]
    [InlineData(
        BackendType.Metal,
        "ilgpu_cbrt,metal::trunc,metal::rint,metal::round,metal::sincos",
        "metal::sin,metal::cos,metal::floor,metal::ceil")]
    [InlineData(
        BackendType.CPU,
        "CPUMathIntrinsics.Cbrt<float>,CPUMathIntrinsics.Truncate<float>," +
        "CPUMathIntrinsics.Round<float>,CPUMathIntrinsics.RoundAwayFromZero<float>",
        "CPUMathIntrinsics.Pow<float>,CPUMathIntrinsics.Floor<float>," +
        "CPUMathIntrinsics.Ceiling<float>")]
    public void FloatFunctions_AreNative(
        BackendType backend,
        string functions,
        string softwareFunctions)
    {
        var source = Generate(backend, nameof(XMathNativeKernels.FloatNativeMathKernel));
        AssertCalls(source, functions.Split(','));
        AssertNoCalls(source, softwareFunctions.Split(','));
    }

    /// <summary>
    /// Metal's round and Apple's OpenCL round return +0 for negative values that
    /// round to zero, so the sign of the value is copied to the result.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Metal, "metal::copysign(metal::round(tmp_")]
    [InlineData(BackendType.OpenCL, "copysign(round(tmp_")]
    public void RoundAwayFromZero_KeepsTheSignOfZero(BackendType backend, string call)
    {
        var source = Generate(backend, nameof(XMathNativeKernels.FloatNativeMathKernel));
        Assert.Contains(call, source);
    }

    /// <summary>
    /// Double functions call the native double-precision functions.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda, "cbrt,trunc,rint,round,sincos", "pow,sin,cos,floor")]
    [InlineData(BackendType.ROCm, "cbrt,trunc,rint,round,sincos", "pow,sin,cos,floor")]
    [InlineData(BackendType.OpenCL, "cbrt,trunc,rint,round,sincos", "pow,sin,cos,floor")]
    [InlineData(
        BackendType.CPU,
        "CPUMathIntrinsics.Cbrt<double>,CPUMathIntrinsics.Truncate<double>," +
        "CPUMathIntrinsics.Round<double>,CPUMathIntrinsics.RoundAwayFromZero<double>",
        "CPUMathIntrinsics.Pow<double>,CPUMathIntrinsics.Floor<double>")]
    public void DoubleFunctions_AreNative(
        BackendType backend,
        string functions,
        string softwareFunctions)
    {
        var source = Generate(backend, nameof(XMathNativeKernels.DoubleNativeMathKernel));
        AssertCalls(source, functions.Split(','));
        AssertNoCalls(source, softwareFunctions.Split(','));
    }

    /// <summary>
    /// Half functions are computed by the native single-precision functions.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda, "cbrtf,truncf,rintf,roundf", "powf,floorf,ceilf")]
    [InlineData(BackendType.ROCm, "cbrtf,truncf,rintf,roundf", "powf,floorf,ceilf")]
    [InlineData(BackendType.OpenCL, "cbrt,trunc,rint,round", "pow,floor,ceil")]
    [InlineData(
        BackendType.Metal,
        "ilgpu_cbrt,metal::trunc,metal::rint,metal::round",
        "metal::floor,metal::ceil")]
    public void HalfFunctions_AreNative(
        BackendType backend,
        string functions,
        string softwareFunctions)
    {
        var source = Generate(backend, nameof(XMathNativeKernels.HalfNativeMathKernel));
        AssertCalls(source, functions.Split(','));
        AssertNoCalls(source, softwareFunctions.Split(','));
    }

    /// <summary>
    /// Sine and cosine of the same value are computed by one sincos call, whether
    /// the cosine comes first or the two are used in different branches (the
    /// pure values are placed together before the branch); they stay apart if they
    /// compute different values.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda, "sincosf", "sinf,cosf")]
    [InlineData(BackendType.ROCm, "sincosf", "sinf,cosf")]
    [InlineData(BackendType.OpenCL, "sincos", "sin,cos")]
    [InlineData(BackendType.Metal, "metal::sincos", "metal::sin,metal::cos")]
    public void SinCosPairs_AreFusedForTheSameValueOnly(
        BackendType backend,
        string pair,
        string separate)
    {
        foreach (var name in new[]
        {
            nameof(SinCosPairKernels.CosBeforeSinKernel),
            nameof(SinCosPairKernels.SinCosInBranchesKernel),
        })
        {
            var fused = Generate(typeof(SinCosPairKernels), backend, name);
            AssertCalls(fused, pair);
            AssertNoCalls(fused, separate.Split(','));
        }

        var apart = Generate(
            typeof(SinCosPairKernels),
            backend,
            nameof(SinCosPairKernels.SinCosOfDifferentValuesKernel));
        AssertCalls(apart, separate.Split(','));
        AssertNoCalls(apart, pair);
    }

    /// <summary>
    /// Rounding with digits towards negative and positive infinity uses the native
    /// floor and ceiling functions, which keep the sign of zero results.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda, "Float", "floorf,ceilf")]
    [InlineData(BackendType.ROCm, "Float", "floorf,ceilf")]
    [InlineData(BackendType.OpenCL, "Float", "floor,ceil")]
    [InlineData(BackendType.Metal, "Float", "metal::floor,metal::ceil")]
    [InlineData(
        BackendType.CPU,
        "Float",
        "CPUMathIntrinsics.Floor<float>,CPUMathIntrinsics.Ceiling<float>")]
    [InlineData(BackendType.Cuda, "Double", "floor,ceil")]
    [InlineData(BackendType.ROCm, "Double", "floor,ceil")]
    [InlineData(BackendType.OpenCL, "Double", "floor,ceil")]
    [InlineData(
        BackendType.CPU,
        "Double",
        "CPUMathIntrinsics.Floor<double>,CPUMathIntrinsics.Ceiling<double>")]
    public void RoundDigitsInfinityModes_AreFloorAndCeiling(
        BackendType backend,
        string type,
        string functions)
    {
        var source = Generate(backend, $"{type}RoundDigitsInfinityKernel");
        AssertCalls(source, functions.Split(','));
    }

    /// <summary>
    /// Rounding with digits scales values below the largest rounded magnitude of
    /// .NET: 1e8 for float and 1e16 for double. The GPU backends compare the
    /// absolute value with the limit, the CPU backend broadcasts it.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda, "Float", @"[\w:]*abs\w*\(tmp_\d+\) < 100000000\.0f\)")]
    [InlineData(BackendType.ROCm, "Float", @"[\w:]*abs\w*\(tmp_\d+\) < 100000000\.0f\)")]
    [InlineData(
        BackendType.OpenCL,
        "Float",
        @"[\w:]*abs\w*\(tmp_\d+\) < 100000000\.0f\)")]
    [InlineData(BackendType.Metal, "Float", @"[\w:]*abs\w*\(tmp_\d+\) < 100000000\.0f\)")]
    [InlineData(
        BackendType.CPU,
        "Float",
        @"Broadcast<float>\(pool\.pool_float_\d+, 100000000f\);")]
    [InlineData(
        BackendType.Cuda,
        "Double",
        @"[\w:]*abs\w*\(tmp_\d+\) < 10000000000000000\.0\)")]
    [InlineData(
        BackendType.ROCm,
        "Double",
        @"[\w:]*abs\w*\(tmp_\d+\) < 10000000000000000\.0\)")]
    [InlineData(
        BackendType.OpenCL,
        "Double",
        @"[\w:]*abs\w*\(tmp_\d+\) < 10000000000000000\.0\)")]
    [InlineData(
        BackendType.CPU,
        "Double",
        @"Broadcast<double>\(pool\.pool_double_\d+, 10000000000000000\.0\);")]
    public void RoundDigitsLimit_IsTheLimitOfDotNet(
        BackendType backend,
        string type,
        string limitPattern)
    {
        var source = Generate(backend, $"{type}RoundDigitsInfinityKernel");
        Assert.Matches(limitPattern, source);
    }
}
