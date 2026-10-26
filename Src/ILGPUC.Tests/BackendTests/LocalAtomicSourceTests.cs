// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LocalAtomicSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that atomics on thread-local memory are lowered to plain loads and
/// stores for every backend: Metal has no atomics in the thread address space, and
/// no other thread can access the memory of a thread.
/// </summary>
public sealed class LocalAtomicSourceTests
{
    private static MethodInfo GetKernel(string name) =>
        typeof(AtomicKernels).GetMethod(name)!;

    private static int CountAtomics(
        CompilationHelper helper,
        string kernel,
        BackendType backend,
        CompilationProperties properties)
    {
        var source = helper.GenerateBackendCode(GetKernel(kernel), backend, properties)
            .SourceCode;
        return Regex.Count(source, "atomic|Interlocked", RegexOptions.IgnoreCase);
    }

    [Theory]
    [InlineData(BackendType.CPU, OptimizationLevel.O0)]
    [InlineData(BackendType.CPU, OptimizationLevel.O2)]
    [InlineData(BackendType.Cuda, OptimizationLevel.O0)]
    [InlineData(BackendType.Cuda, OptimizationLevel.O2)]
    [InlineData(BackendType.ROCm, OptimizationLevel.O2)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O2)]
    [InlineData(BackendType.Metal, OptimizationLevel.O0)]
    [InlineData(BackendType.Metal, OptimizationLevel.O1)]
    [InlineData(BackendType.Metal, OptimizationLevel.O2)]
    public void LocalAtomics_AreLoweredToPlainAccesses(
        BackendType backend,
        OptimizationLevel level)
    {
        using var helper = new CompilationHelper(backend);
        var properties = new CompilationProperties(OptimizationLevel: level);
        var ir = helper.GetNormalizedIR(
            GetKernel(nameof(AtomicKernels.AtomicLocalKernel)),
            IRDumpPoint.AfterBackendTransforms,
            properties,
            backend);

        Assert.DoesNotContain("atomic", ir);

        // The source holds no atomic function besides the fixed helpers of the
        // backend, which every source has
        Assert.Equal(
            CountAtomics(
                helper,
                nameof(AtomicKernels.NoAtomicKernel),
                backend,
                properties),
            CountAtomics(
                helper,
                nameof(AtomicKernels.AtomicLocalKernel),
                backend,
                properties));
    }

    [Theory]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.OpenCL)]
    public void LocalAtomics_KeepAtomicsOnGlobalMemory(BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var ir = helper.GetNormalizedIR(
            GetKernel(nameof(AtomicKernels.AtomicLocalAndGlobalKernel)),
            IRDumpPoint.AfterBackendTransforms,
            backend: backend);

        // Only the atomic on the view of the kernel remains
        Assert.Equal(1, Regex.Count(ir, "atomicrmw"));
    }
}
