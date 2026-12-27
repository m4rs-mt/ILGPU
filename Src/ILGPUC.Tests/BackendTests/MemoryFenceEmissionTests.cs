// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MemoryFenceEmissionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Kernel holder for the memory fence tests. Kept out of the test class so the xUnit
/// analyzer does not treat the kernel as a test method.
/// </summary>
static class MemoryFenceKernels
{
    /// <summary>
    /// Issues one barrier of each kind the frontend recognizes.
    /// </summary>
    public static void AllScopes()
    {
        Group.MemoryFence();
        Grid.MemoryFence();
        Grid.SystemMemoryFence();
    }
}

/// <summary>
/// Verifies that the <see cref="Group.MemoryFence"/> and
/// <see cref="Grid.MemoryFence"/> barrier kinds reach the generated source as
/// distinct, scope-appropriate fences instead of collapsing onto one spelling.
/// </summary>
public sealed class MemoryFenceEmissionTests
{
    private static string Generate(BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var method = typeof(MemoryFenceKernels).GetMethod(
            nameof(MemoryFenceKernels.AllScopes),
            BindingFlags.Public | BindingFlags.Static);

        return helper.GenerateBackendCode(method!, backend).SourceCode;
    }

    private static int CountOccurrences(string haystack, string needle) =>
        haystack.Split([needle], StringSplitOptions.None).Length - 1;

    [Fact]
    public void CudaUsesBlockScopedFenceForGroupLevel()
    {
        var source = Generate(BackendType.Cuda);

        Assert.Contains("__threadfence_block();", source);
        Assert.Equal(2, CountOccurrences(source, "__threadfence();"));
    }

    [Fact]
    public void RocmUsesBlockScopedFenceForGroupLevel()
    {
        var source = Generate(BackendType.ROCm);

        Assert.Contains("__threadfence_block();", source);
        Assert.Equal(2, CountOccurrences(source, "__threadfence();"));
    }

    [Fact]
    public void OpenClSelectsTheMemoryWindowPerScope()
    {
        var source = Generate(BackendType.OpenCL);

        // GroupLevel keeps the historical dual window; narrowing it to local
        // memory alone would weaken kernels that relied on the blanket fence.
        Assert.Equal(
            2,
            CountOccurrences(
                source, "mem_fence(CLK_LOCAL_MEM_FENCE | CLK_GLOBAL_MEM_FENCE);"));
        Assert.Contains("mem_fence(CLK_GLOBAL_MEM_FENCE);", source);
        Assert.DoesNotContain("mem_fence(CLK_LOCAL_MEM_FENCE);", source);
    }

    [Fact]
    public void MetalPrefersANonParticipatingFenceUnderVersionGuard()
    {
        var source = Generate(BackendType.Metal);

        Assert.Contains("#if __METAL_VERSION__ >= 320", source);
        Assert.Contains(
            "atomic_thread_fence(mem_flags::mem_threadgroup,",
            source);
        Assert.Contains(
            "atomic_thread_fence(mem_flags::mem_device,",
            source);

        // The collective fallback survives for toolchains predating MSL 3.2.
        Assert.Contains("threadgroup_barrier(mem_flags::mem_threadgroup);", source);
        Assert.Contains("threadgroup_barrier(mem_flags::mem_device);", source);
    }

    [Fact]
    public void CpuCollapsesEveryKindOntoAFullProcessorFence()
    {
        var source = Generate(BackendType.CPU);

        Assert.Equal(
            3,
            CountOccurrences(source, "System.Threading.Thread.MemoryBarrier();"));
    }
}
