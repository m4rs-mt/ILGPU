// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LocalMemoryPerThreadSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.IRTests;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks the source that every backend generates for local memory per thread of a
/// length that inlining makes a constant, also at O0, which inlines the least.
/// </summary>
public sealed class LocalMemoryPerThreadSourceTests
{
    [Theory]
    [InlineData(BackendType.CPU, OptimizationLevel.O0)]
    [InlineData(BackendType.CPU, OptimizationLevel.O1)]
    [InlineData(BackendType.Metal, OptimizationLevel.O0)]
    [InlineData(BackendType.Metal, OptimizationLevel.O1)]
    [InlineData(BackendType.Cuda, OptimizationLevel.O0)]
    [InlineData(BackendType.Cuda, OptimizationLevel.O1)]
    [InlineData(BackendType.ROCm, OptimizationLevel.O0)]
    [InlineData(BackendType.ROCm, OptimizationLevel.O1)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O0)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O1)]
    public void LocalMemory2D_HasLengthOfExtent(
        BackendType backend,
        OptimizationLevel level)
    {
        var kernel = typeof(LocalMemoryPerThreadIRTests).GetMethod(
            nameof(LocalMemoryPerThreadIRTests.Local2DKernel),
            BindingFlags.NonPublic | BindingFlags.Static)!;
        using var helper = new CompilationHelper(backend);
        var source = helper.GenerateBackendCode(
            kernel,
            backend,
            new CompilationProperties(OptimizationLevel: level)).SourceCode;

        // The extent of 3 x 2 elements. The CUDA, ROCm, Metal and OpenCL storage
        // starts one element into a longer array (see LocalStorageSourceTests).
        if (backend == BackendType.CPU)
            Assert.Matches(@"new CPURuntimeView<int>\(\w+, 6\)", source);
        else
            Assert.Matches(@"int \w+_storage\[7\] = \{0\};", source);
    }
}
