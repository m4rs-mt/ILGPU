// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MakeAtomicInliningBackendTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Custom atomics whose capturing operation is not inlined by the compilation:
/// the lowering of the atomic inlines the operation itself and infers the address
/// spaces of the closure it reads, which backends without generic pointers need
/// to compile the kernel.
/// </summary>
public sealed class MakeAtomicInliningBackendTests
{
    private static class Kernels
    {
        private static int CompareExchange(ref int target, int compare, int value) =>
            Atomic.CompareExchange(ref target, compare, value);

        public static void CapturingOperationKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data,
            int scale)
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            int Operation(int current, int value) => current + value * scale;

            Atomic.MakeAtomic(ref data[index], 2, Operation, CompareExchange);
        }
    }

    public static TheoryData<OptimizationLevel, InliningMode> Cases()
    {
        var data = new TheoryData<OptimizationLevel, InliningMode>();
        foreach (var level in new[] { OptimizationLevel.O0, OptimizationLevel.O2 })
        {
            data.Add(level, InliningMode.Conservative);
            data.Add(level, InliningMode.Aggressive);
        }
        return data;
    }

    /// <summary>
    /// The kernel compiles for every backend, and natively where the compiler of
    /// the backend is available (Metal on a Mac). Traits apply to methods and not
    /// to theory rows, so every GPU backend has a method of its own, which runs in
    /// the CI job of its backend.
    /// </summary>
    private async Task CapturingOperation_CompilesWithoutInlining(
        BackendType backend,
        OptimizationLevel level,
        InliningMode inliningMode)
    {
        var kernel = typeof(Kernels).GetMethod(
            nameof(Kernels.CapturingOperationKernel))!;
        var properties = new CompilationProperties
        {
            OptimizationLevel = level,
            InliningMode = inliningMode,
        };
        using var helper = new CompilationHelper(backend);
        var code = helper.GenerateBackendCode(kernel, backend, properties);
        Assert.False(string.IsNullOrWhiteSpace(code.SourceCode));

        if (backend == BackendType.CPU ||
            !await Availability.IsCompilerAvailableAsync(backend))
        {
            return;
        }
        var result = await helper.CompileToNativeAsync(kernel, backend, properties);
        Assert.NotNull(result);
        Assert.True(
            result!.Success,
            $"Native compilation failed: {result.StdErr}");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public Task CPU_CapturingOperation_CompilesWithoutInlining(
        OptimizationLevel level,
        InliningMode inliningMode) =>
        CapturingOperation_CompilesWithoutInlining(
            BackendType.CPU,
            level,
            inliningMode);

    [Theory]
    [MemberData(nameof(Cases))]
    [Trait("Backend", "Cuda")]
    public Task Cuda_CapturingOperation_CompilesWithoutInlining(
        OptimizationLevel level,
        InliningMode inliningMode) =>
        CapturingOperation_CompilesWithoutInlining(
            BackendType.Cuda,
            level,
            inliningMode);

    [Theory]
    [MemberData(nameof(Cases))]
    [Trait("Backend", "Metal")]
    public Task Metal_CapturingOperation_CompilesWithoutInlining(
        OptimizationLevel level,
        InliningMode inliningMode) =>
        CapturingOperation_CompilesWithoutInlining(
            BackendType.Metal,
            level,
            inliningMode);

    [Theory]
    [MemberData(nameof(Cases))]
    [Trait("Backend", "OpenCL")]
    public Task OpenCL_CapturingOperation_CompilesWithoutInlining(
        OptimizationLevel level,
        InliningMode inliningMode) =>
        CapturingOperation_CompilesWithoutInlining(
            BackendType.OpenCL,
            level,
            inliningMode);

    [Theory]
    [MemberData(nameof(Cases))]
    [Trait("Backend", "ROCm")]
    public Task ROCm_CapturingOperation_CompilesWithoutInlining(
        OptimizationLevel level,
        InliningMode inliningMode) =>
        CapturingOperation_CompilesWithoutInlining(
            BackendType.ROCm,
            level,
            inliningMode);
}
