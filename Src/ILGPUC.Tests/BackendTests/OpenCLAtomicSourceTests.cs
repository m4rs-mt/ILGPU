// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OpenCLAtomicSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Kernels of the OpenCL atomic source tests, which are not part of the kernel
/// registry.
/// </summary>
static class OpenCLAtomicProbes
{
    /// <summary>
    /// A float maximum, which OpenCL lowers to a compare-and-swap loop, on the
    /// element of a view.
    /// </summary>
    public static void FloatMaxKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data)
    {
        Atomic.Max(ref data[index], 5.0f);
    }
}

/// <summary>
/// Checks the address spaces of the OpenCL atomics.
/// </summary>
public sealed class OpenCLAtomicSourceTests
{
    /// <summary>
    /// Without optimizations, the target of the compare-and-swap loop is a generic
    /// pointer, which the backend declares as a global pointer: the atomics on it
    /// use the global address space, as at the other optimization levels.
    /// </summary>
    [Theory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public void FloatMaxOnAViewElement_UsesGlobalAtomics(OptimizationLevel level)
    {
        var kernel = typeof(OpenCLAtomicProbes)
            .GetMethod(nameof(OpenCLAtomicProbes.FloatMaxKernel))!;
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var source = helper.GenerateBackendCode(
            kernel,
            BackendType.OpenCL,
            new CompilationProperties { OptimizationLevel = level }).SourceCode;

        Assert.Contains("atomic_cmpxchg((volatile global int*)", source);
        Assert.DoesNotContain("(volatile local", source);
    }
}
