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
/// Checks that the GPU sources give the conversions of floats to integers that
/// are undefined behavior in the C-family languages the results they have in
/// .NET.
/// </summary>
public sealed class OverflowSemanticsSourceTests
{
    /// <summary>
    /// Generates the source of a registry kernel.
    /// </summary>
    private static string GenerateSource(
        System.Type type,
        string kernelName,
        BackendType backend)
    {
        var kernel = type.GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper(backend);
        return helper.GenerateBackendCode(kernel, backend).SourceCode;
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
}
