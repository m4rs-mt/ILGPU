// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NaNMinMaxSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks the source of float minimum and maximum operations that propagate NaN
/// explicitly. The explicit propagation repeats its operands, so the operands of
/// nested operations must be assigned to variables to keep the source size linear
/// in the depth of the nesting.
/// </summary>
public sealed class NaNMinMaxSourceTests
{
    /// <summary>
    /// Six nested minimum and maximum operations on computed operands.
    /// </summary>
    internal static void NestedMinMaxKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data)
    {
        float x = data[index];
        float y = data[index + 1];
        data[index] = MathF.Min(
            MathF.Max(
                MathF.Min(
                    MathF.Max(
                        MathF.Min(MathF.Max(x * y, x + y), x - y),
                        y * 3.0f),
                    x + 1.0f),
                y - 2.0f),
            x * 5.0f);
    }

    private static readonly MethodInfo Kernel = typeof(NaNMinMaxSourceTests)
        .GetMethod(
            nameof(NestedMinMaxKernel),
            BindingFlags.NonPublic | BindingFlags.Static)!;

    [Theory]
    [InlineData(BackendType.Cuda, OptimizationLevel.O0)]
    [InlineData(BackendType.Cuda, OptimizationLevel.O2)]
    [InlineData(BackendType.ROCm, OptimizationLevel.O2)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O2)]
    [InlineData(BackendType.Metal, OptimizationLevel.O0)]
    [InlineData(BackendType.Metal, OptimizationLevel.O2)]
    public void NestedMinMax_RepeatsNoNestedOperation(
        BackendType backend,
        OptimizationLevel level)
    {
        using var helper = new CompilationHelper(backend);
        var source = helper.GenerateBackendCode(
            Kernel,
            backend,
            new CompilationProperties(OptimizationLevel: level)).SourceCode;

        if (backend == BackendType.Metal)
        {
            // One helper call for each of the six operations, however deep they
            // nest; the helpers check for NaN once in their definitions
            Assert.Equal(6, Regex.Count(source, @"\bilgpu_m(?:in|ax)_nan\((?!T x)"));
            Assert.Equal(2, Regex.Count(source, @"\bisunordered\("));
        }
        else
        {
            // Two isnan checks for each of the six operations, however deep they
            // nest
            Assert.Equal(12, Regex.Count(source, @"\bisnan\("));
        }
    }

    /// <summary>
    /// The tie case that orders the signed zeros repeats the operands as well, so
    /// the nested operations of the kernel stay in variables there too: the source
    /// holds one tie case for each operation and no statement grows with the depth.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Metal, OptimizationLevel.O0)]
    [InlineData(BackendType.Metal, OptimizationLevel.O2)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O2)]
    public void NestedMinMax_TieCasesRepeatNoNestedOperation(
        BackendType backend,
        OptimizationLevel level)
    {
        using var helper = new CompilationHelper(backend);
        var source = helper.GenerateBackendCode(
            Kernel,
            backend,
            new CompilationProperties(OptimizationLevel: level)).SourceCode;

        if (backend == BackendType.Metal)
        {
            // Metal calls the helper functions of its prelude, which hold the
            // tie case once each: one call for each of the six operations
            Assert.Equal(6, Regex.Count(source, @"\bilgpu_m(?:in|ax)_nan\((?!T x)"));
            Assert.Equal(2, Regex.Count(source, @"\? \(metal::signbit\("));
            return;
        }

        Assert.Equal(6, Regex.Count(source, @"\? \(signbit\("));
        // Each statement repeats only variable names, so no line of the six
        // nested operations is longer than one operation with its tie case
        Assert.All(
            source.Split('\n').Where(line => line.Contains("isnan(")),
            line => Assert.True(line.Length < 250, line));
    }

    [Fact]
    public void NestedMinMax_CpuUsesDotNetMinMax()
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        var source = helper.GenerateBackendCode(Kernel, BackendType.CPU).SourceCode;

        Assert.DoesNotContain("isnan", source, StringComparison.OrdinalIgnoreCase);
    }
}
