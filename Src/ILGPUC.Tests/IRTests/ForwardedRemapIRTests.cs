// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ForwardedRemapIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Tests.Framework;
using System;
using System.Collections.Generic;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Kernels for <see cref="ForwardedRemapIRTests"/>. Declared outside the
/// <c>ILGPUC.Tests.Kernels</c> namespace so that <see cref="KernelRegistry"/> does
/// not add them to the shared backend corpus.
/// </summary>
static class ForwardedRemapKernels
{
    public static void ForwardedSignKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> floats,
        ArrayView1D<double, Stride1D.Dense> doubles,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        output[index] = MathF.Sign(floats[index]) + double.Sign(doubles[index]);
    }

    public static void ForwardedTruncateCbrtKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> floats,
        ArrayView1D<double, Stride1D.Dense> doubles)
    {
        floats[index] = float.Truncate(floats[index]) + float.Cbrt(floats[index]);
        doubles[index] = double.Truncate(doubles[index]) + double.Cbrt(doubles[index]);
    }
}

/// <summary>
/// Library methods are not walked before code generation, so a call in a library
/// method reaches a remapped method only while the frontend generates code (for
/// example MathF.Sign and double.Sign call Math.Sign, which maps to
/// <see cref="XMath.Sign(float)"/>). Such a method must be compiled from its
/// remapping instead of its library body, which throws for NaN (Math.Sign) or
/// calls a method without a body (Math.Truncate calls Math.ModF, and Math.Cbrt is
/// an internal call).
/// </summary>
public sealed class ForwardedRemapIRTests
{
    /// <summary>
    /// Compiles the given kernel and returns the external methods that it calls
    /// (directly or through other methods), which have no body in kernels, and the
    /// number of methods that each compiled method of the given type and name
    /// calls.
    /// </summary>
    private static (List<MethodBase?> Externals, List<int> CallCounts)
        CompileCallees(string kernelName, Type type, string name)
    {
        var kernel = typeof(ForwardedRemapKernels).GetMethod(kernelName)!;

        using var recorder = AssertionRecorder.Start();
        using var helper = new CompilationHelper();
        var module = helper.CompileToModule(
            kernel,
            new CompilationProperties(),
            backendType: null,
            frontendCache: null,
            out var failedMethods);
        Assert.Empty(recorder.Failures);
        Assert.Empty(failedMethods);

        // External methods are not module methods, only callees
        var externals = new List<MethodBase?>();
        var callCounts = new List<int>();
        foreach (var method in module.Methods)
        {
            int count = 0;
            foreach (var called in method.CalledMethods)
            {
                ++count;
                if (called.IsExternal)
                    externals.Add(called.Source);
            }
            if (method.Source is { } source &&
                source.DeclaringType == type &&
                source.Name == name)
            {
                callCounts.Add(count);
            }
        }
        return (externals, callCounts);
    }

    /// <summary>
    /// MathF.Sign and double.Sign call Math.Sign, whose library body throws for NaN
    /// on the host (the remapping XMath.Sign returns 0 for NaN): the compiled
    /// Math.Sign methods must be the select of the remapping, which calls no
    /// method, instead of the library body that calls the throw helper.
    /// </summary>
    [Fact]
    public void ForwardedSign_CompilesRemapping()
    {
        var (externals, callCounts) = CompileCallees(
            nameof(ForwardedRemapKernels.ForwardedSignKernel),
            typeof(Math),
            nameof(Math.Sign));

        Assert.Empty(externals);
        Assert.Equal(2, callCounts.Count);
        Assert.All(callCounts, count => Assert.Equal(0, count));
    }

    [Fact]
    public void ForwardedTruncateCbrt_CompilesRemapping() =>
        Assert.Empty(CompileCallees(
            nameof(ForwardedRemapKernels.ForwardedTruncateCbrtKernel),
            typeof(Math),
            nameof(Math.Cbrt)).Externals);
}
