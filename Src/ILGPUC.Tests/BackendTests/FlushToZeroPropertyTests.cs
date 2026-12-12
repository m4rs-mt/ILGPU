// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FlushToZeroPropertyTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that kernels can read <see cref="XMath.FastMath"/>,
/// <see cref="XMath.FlushToZero"/> and <see cref="XMath.OptimizePerformance"/>, and
/// that the second is true exactly if the
/// kernel flushes denormals to zero: if flushing to zero is enabled, in the
/// fast math modes of backends whose fast math flushes denormals to zero, and
/// always on Metal.
/// </summary>
public sealed class FlushToZeroPropertyTests
{
    /// <summary>
    /// The value stored if <see cref="XMath.FlushToZero"/> is true.
    /// </summary>
    private const int Flushed = 24301;

    /// <summary>
    /// The value stored if <see cref="XMath.FlushToZero"/> is false.
    /// </summary>
    private const int Kept = 48879;

    /// <summary>
    /// The value stored if <see cref="XMath.FastMath"/> is true.
    /// </summary>
    private const int Fast = 31415;

    /// <summary>
    /// The value stored if <see cref="XMath.FastMath"/> is false.
    /// </summary>
    private const int Precise = 27182;

    /// <summary>
    /// The value stored if <see cref="XMath.OptimizePerformance"/> is true.
    /// </summary>
    private const int Optimized = 16180;

    /// <summary>
    /// The value stored if <see cref="XMath.OptimizePerformance"/> is false.
    /// </summary>
    private const int Plain = 14142;

    /// <summary>
    /// Stores whether the kernel flushes denormals to zero, whether it is
    /// compiled in a fast math mode and whether it optimizes performance in
    /// either way.
    /// </summary>
    internal static void FlushToZeroKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        data[index] = XMath.FlushToZero ? Flushed : Kept;
        data[index + 1] = XMath.FastMath ? Fast : Precise;
        data[index + 2] = XMath.OptimizePerformance ? Optimized : Plain;
    }

    private static readonly MethodInfo FlushToZero = typeof(FlushToZeroPropertyTests)
        .GetMethod(
            nameof(FlushToZeroKernel),
            BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// The backends whose fast math modes flush denormals to zero.
    /// </summary>
    private static bool FastMathFlushesToZero(BackendType backendType) =>
        backendType is BackendType.Cuda or BackendType.ROCm;

    /// <summary>
    /// The backends that flush denormals to zero in every math mode.
    /// </summary>
    private static bool AlwaysFlushesToZero(BackendType backendType) =>
        backendType is BackendType.Metal;

    /// <summary>
    /// Returns every backend with every math mode, with and without flushing
    /// to zero.
    /// </summary>
    public static IEnumerable<object[]> Combinations()
    {
        foreach (var backendType in new[]
        {
            BackendType.CPU,
            BackendType.Cuda,
            BackendType.OpenCL,
            BackendType.ROCm,
            BackendType.Metal,
        })
        {
            foreach (var mathMode in Enum.GetValues<MathMode>())
            {
                yield return [backendType, mathMode, false];
                yield return [backendType, mathMode, true];
            }
        }
    }

    /// <summary>
    /// Both properties are constants of the generated source. Flushing to
    /// zero is true if it is enabled, a fast math mode of a backend whose fast
    /// math flushes denormals to zero is requested or the backend always
    /// flushes them, and fast math is true in the fast math modes.
    /// </summary>
    [Theory]
    [MemberData(nameof(Combinations))]
    public void FlushToZero_ReportsFlushing(
        BackendType backendType,
        MathMode mathMode,
        bool flushToZero)
    {
        bool expected = flushToZero ||
            AlwaysFlushesToZero(backendType) ||
            (mathMode != MathMode.Default && FastMathFlushesToZero(backendType));

        using var helper = new CompilationHelper(backendType);
        var source = helper.GenerateBackendCode(
            FlushToZero,
            backendType,
            new(MathMode: mathMode, EnableMathFlushToZero: flushToZero)).SourceCode;

        Assert.Equal(expected, Regex.IsMatch(source, $@"\b{Flushed}\b"));
        Assert.Equal(!expected, Regex.IsMatch(source, $@"\b{Kept}\b"));

        bool fast = mathMode != MathMode.Default;
        Assert.Equal(fast, Regex.IsMatch(source, $@"\b{Fast}\b"));
        Assert.Equal(!fast, Regex.IsMatch(source, $@"\b{Precise}\b"));

        // OptimizePerformance is true if either of the two is
        bool optimized = fast || expected;
        Assert.Equal(optimized, Regex.IsMatch(source, $@"\b{Optimized}\b"));
        Assert.Equal(!optimized, Regex.IsMatch(source, $@"\b{Plain}\b"));
    }
}
