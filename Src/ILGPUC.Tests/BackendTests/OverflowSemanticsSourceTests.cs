// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OverflowSemanticsSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that the GPU sources give the conversions of floats to integers and
/// the signed divisions that are undefined behavior in the C-family languages
/// the results they have in .NET (conversions) or defined results (divisions
/// of the minimum values by -1 with <see cref="SignedOverflowMode.Wrap"/>).
/// </summary>
public sealed class OverflowSemanticsSourceTests
{
    /// <summary>
    /// Generates the source of a registry kernel.
    /// </summary>
    private static string GenerateSource(
        System.Type type,
        string kernelName,
        BackendType backend,
        CompilationProperties? properties = null)
    {
        var kernel = type.GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper(backend);
        return helper.GenerateBackendCode(kernel, backend, properties).SourceCode;
    }

    /// <summary>
    /// Floats and halves convert to the 32- and 64-bit types through helper
    /// functions that check for NaN and the range, and to the 8- and 16-bit
    /// types through the conversion to int.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    public void FloatConversions_CallSaturatingHelpers(BackendType backend)
    {
        foreach (var (kernelName, operand) in new[]
        {
            (nameof(ConvertFloatKernels.SaturatingFloatToIntKernel), "tmp_"),
            (nameof(ConvertFloatKernels.SaturatingHalfToIntKernel), "(float)tmp_"),
        })
        {
            var source = GenerateSource(
                typeof(ConvertFloatKernels), kernelName, backend);
            foreach (var target in new[] { "i32", "u32", "i64", "u64" })
                Assert.Contains($"ilgpu_f32_to_{target}({operand}", source);
            Assert.Contains(
                "return isnan(x) ? 0 : x >= 2147483648.0f ? 2147483647 : " +
                "x <= -2147483648.0f ? (-2147483647 - 1) : (int)x;",
                source);
            Assert.Contains($"(short)ilgpu_f32_to_i32({operand}", source);
        }
    }

    /// <summary>
    /// Doubles convert through helper functions with double bounds.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    public void DoubleConversions_CallSaturatingHelpers(BackendType backend)
    {
        var source = GenerateSource(
            typeof(ConvertFloatKernels),
            nameof(ConvertFloatKernels.SaturatingDoubleToIntKernel),
            backend);
        foreach (var target in new[] { "i32", "u32", "i64", "u64" })
            Assert.Contains($"ilgpu_f64_to_{target}(", source);
        Assert.Contains(
            "isnan(x) || x <= 0 ? 0 : x >= 18446744073709551616.0 " +
            "? 18446744073709551615UL : (unsigned long long)x;",
            source);
    }

    /// <summary>
    /// OpenCL C has saturating conversions that round towards zero and convert
    /// NaN to zero.
    /// </summary>
    [Theory]
    [InlineData(nameof(ConvertFloatKernels.SaturatingFloatToIntKernel))]
    [InlineData(nameof(ConvertFloatKernels.SaturatingDoubleToIntKernel))]
    [InlineData(nameof(ConvertFloatKernels.SaturatingHalfToIntKernel))]
    public void OpenCLConversions_UseSaturatingBuiltIns(string kernelName)
    {
        var source = GenerateSource(
            typeof(ConvertFloatKernels), kernelName, BackendType.OpenCL);
        foreach (var target in new[] { "int", "uint", "long", "ulong" })
            Assert.Contains($"convert_{target}_sat_rtz(", source);
        Assert.Contains("(short)convert_int_sat_rtz(", source);
        Assert.DoesNotContain("ilgpu_f", source);
    }

    /// <summary>
    /// With <see cref="SignedOverflowMode.Wrap"/>, signed divisions and
    /// remainders by divisors that may be -1 call helper functions that give the
    /// minimum value and zero for the divisor -1. By default they are emitted as
    /// they are, as the native compilers may assume that they never overflow.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Metal, "int", "uint", "long", "ulong", "inline")]
    [InlineData(BackendType.OpenCL, "int", "uint", "long", "ulong", "static inline")]
    [InlineData(BackendType.Cuda,
        "int", "unsigned int", "long long", "unsigned long long", "__device__ inline")]
    [InlineData(BackendType.ROCm,
        "int", "unsigned int", "long long", "unsigned long long", "__device__ inline")]
    public void SignedDivisions_CallOverflowHelpers(
        BackendType backend,
        string int32,
        string uint32,
        string int64,
        string uint64,
        string qualifiers)
    {
        var fast = GenerateSource(
            typeof(BinaryIntOpKernels),
            nameof(BinaryIntOpKernels.DivRemOverflowKernel),
            backend);
        foreach (var helper in new[] { "div_i32", "rem_i32", "div_i64", "rem_i64" })
            Assert.DoesNotContain($"ilgpu_{helper}(", fast);

        var source = GenerateSource(
            typeof(BinaryIntOpKernels),
            nameof(BinaryIntOpKernels.DivRemOverflowKernel),
            backend,
            new CompilationProperties(SignedOverflowMode: SignedOverflowMode.Wrap));
        foreach (var (signed, unsigned, suffix) in new[]
        {
            (int32, uint32, "i32"),
            (int64, uint64, "i64"),
        })
        {
            Assert.Contains(
                $"{qualifiers} {signed} ilgpu_div_{suffix}({signed} x, {signed} y) {{",
                source);
            Assert.Contains(
                $"return y == -1 ? ({signed})-({unsigned})x : x / y;",
                source);
            Assert.Contains(
                $"{qualifiers} {signed} ilgpu_rem_{suffix}({signed} x, {signed} y) {{",
                source);
            Assert.Contains($"ilgpu_div_{suffix}(", source);
            Assert.Contains($"ilgpu_rem_{suffix}(", source);
        }
        Assert.Contains("return y == -1 ? 0 : x % y;", source);
        Assert.DoesNotContain(" / tmp_", source);
        Assert.DoesNotContain(" % tmp_", source);
    }
}
