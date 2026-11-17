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
/// Checks that kernels can read <see cref="XMath.FastMath"/> and
/// <see cref="XMath.FlushToZero"/>, and that the latter is true exactly if the
/// kernel flushes denormals to zero: if flushing to zero is enabled, or in the
/// fast math modes of backends whose fast math flushes denormals to zero.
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
    /// Stores whether the kernel flushes denormals to zero and whether it is
    /// compiled in a fast math mode.
    /// </summary>
    internal static void FlushToZeroKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        data[index] = XMath.FlushToZero ? Flushed : Kept;
        data[index + 1] = XMath.FastMath ? Fast : Precise;
    }

    private static readonly MethodInfo FlushToZero = typeof(FlushToZeroPropertyTests)
        .GetMethod(
            nameof(FlushToZeroKernel),
            BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// The backends whose fast math modes flush denormals to zero.
    /// </summary>
    private static bool FastMathFlushesToZero(BackendType backendType) =>
        backendType == BackendType.Cuda;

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
    /// zero is true if it is enabled or a fast math mode of a backend whose
    /// fast math flushes denormals to zero is requested, and fast math is true
    /// in the fast math modes.
    /// </summary>
    [Theory]
    [MemberData(nameof(Combinations))]
    public void FlushToZero_ReportsFlushing(
        BackendType backendType,
        MathMode mathMode,
        bool flushToZero)
    {
        bool expected = flushToZero ||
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
    }
}
