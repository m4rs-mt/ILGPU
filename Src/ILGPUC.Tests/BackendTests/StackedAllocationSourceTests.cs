// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StackedAllocationSourceTests.cs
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
/// Checks that the kernels of every GPU backend keep the capacity check of
/// <see cref="StackedAllocationHelper.Allocate{T}(long)"/> in Release mode, which
/// drops kernel assertions. The CPU and Metal backends also execute it in
/// <c>ArrayViewExecutionTests.StackedAllocationOverflow_*</c>.
/// </summary>
public sealed class StackedAllocationSourceTests
{
    /// <summary>
    /// Kernels of these tests, outside the kernel registry.
    /// </summary>
    internal static class SourceKernels
    {
        public static void AllocateLongKernel(
            Index1D index,
            ArrayView<byte> region,
            ArrayView<long> output)
        {
            var helper = new StackedAllocationHelper(region);
            output[index] = helper.Allocate<long>(1).Length;
        }
    }

    /// <summary>
    /// The length of the allocated view depends on whether the 8 bytes of the long
    /// fit behind the padding to its aligned address: the kernel compares the bytes
    /// that remain behind the padding with 8, by dividing them by 8 instead of
    /// multiplying the length by 8, which could overflow.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    public void Release_ChecksRemainingBytes(BackendType backend)
    {
        var kernel = typeof(SourceKernels)
            .GetMethod(nameof(SourceKernels.AllocateLongKernel))!;
        using var helper = new CompilationHelper(backend);
        var source = helper.GenerateBackendCode(
            kernel,
            backend,
            new CompilationProperties().WithMode(CompilationMode.Release)).SourceCode;

        Assert.Matches(@"\([\w.]+ - \w+\) / 8L >= 1L \?", source);
    }
}
