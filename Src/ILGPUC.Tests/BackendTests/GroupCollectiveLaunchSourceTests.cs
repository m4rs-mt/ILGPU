// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupCollectiveLaunchSourceTests.cs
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
using Regex = System.Text.RegularExpressions.Regex;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that the group collectives of an explicitly grouped kernel, whose
/// threads all reach them, need no initialized per-warp slots and one barrier
/// less than those of an implicitly grouped kernel, whose threads beyond the
/// extent return before the kernel body, except on Metal, which dispatches only
/// the threads of the extent and reads the number of threads of a group.
/// </summary>
public sealed class GroupCollectiveLaunchSourceTests
{
    /// <summary>
    /// Kernels compiled directly via <see cref="CompilationHelper"/>. This class
    /// is intentionally outside the <c>ILGPUC.Tests.Kernels</c> namespace so
    /// <see cref="KernelRegistry"/> does not enroll it in the backend test
    /// matrix.
    /// </summary>
    private static class LaunchKernels
    {
        public static void GroupedAllReduceKernel(
            KernelIndex index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int i = (int)index.GridIndex * Group.Dimension + index.GroupIndex;
            data[i] = Group.AllReduce(data[i], 0, (a, b) => a + b);
        }

        public static void GroupedEarlyReturnAllReduceKernel(
            KernelIndex index,
            ArrayView1D<int, Stride1D.Dense> data,
            int count)
        {
            int i = (int)index.GridIndex * Group.Dimension + index.GroupIndex;
            if (i >= count)
                return;
            data[i] = Group.AllReduce(data[i], 0, (a, b) => a + b);
        }

        public static void ImplicitEarlyReturnAllReduceKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data,
            int count)
        {
            if (index >= count)
                return;
            data[index] = Group.AllReduce(data[index], 0, (a, b) => a + b);
        }

        public static void GroupedLoopAllReduceKernel(
            KernelIndex index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int t = index.GroupIndex;
            int i = (int)index.GridIndex * Group.Dimension + t;
            int x = data[i];
            for (int k = 0; k < 32; ++k)
                x = Group.AllReduce(x, 0, (a, b) => a + b) + t * 7 + k;
            data[i] = x;
        }

        public static void ImplicitAllReduceKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Group.AllReduce(data[index], 0, (a, b) => a + b);
        }

        public static void GroupedRadixSortKernel(
            KernelIndex index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int i = (int)index.GridIndex * Group.Dimension + index.GroupIndex;
            data[i] = Group.RadixSort<int, ILGPU.RadixSort.AscendingInt32>(data[i]);
        }

        public static void ImplicitRadixSortKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Group.RadixSort<int, ILGPU.RadixSort.AscendingInt32>(
                data[index]);
        }
    }

    private const string MetalBarrier =
        "threadgroup_barrier(mem_flags::mem_threadgroup)";

    /// <summary>
    /// The group barrier of each GPU backend that lowers these collectives in
    /// both launches (explicitly grouped OpenCL kernels use the native
    /// work-group reductions, scans and radix sort ranks), and whether its
    /// implicitly grouped launches leave out the init of the slots too.
    /// </summary>
    public static TheoryData<BackendType, string, bool> Barriers => new()
    {
        { BackendType.Cuda, "__syncthreads()", false },
        { BackendType.ROCm, "__syncthreads()", false },
        { BackendType.Metal, MetalBarrier, true },
    };

    /// <summary>
    /// The group barrier of each GPU backend that lowers these collectives.
    /// </summary>
    public static TheoryData<BackendType, string> GroupBarriers => new()
    {
        { BackendType.Cuda, "__syncthreads()" },
        { BackendType.ROCm, "__syncthreads()" },
        { BackendType.Metal, MetalBarrier },
    };

    /// <summary>
    /// A group all-reduce of an explicitly grouped kernel has 2 group barriers,
    /// one of an implicitly grouped kernel 3 (with the init of the slots), or 2
    /// on Metal.
    /// </summary>
    [Theory]
    [MemberData(nameof(Barriers))]
    public void GroupAllReduce_GroupedLaunch_LeavesOutTheInitBarrier(
        BackendType backend,
        string barrier,
        bool implicitInitFree)
    {
        int Count(string kernelName) =>
            CountBarriers(backend, kernelName, barrier);
        Assert.Equal(2, Count(nameof(LaunchKernels.GroupedAllReduceKernel)));
        Assert.Equal(
            implicitInitFree ? 2 : 3,
            Count(nameof(LaunchKernels.ImplicitAllReduceKernel)));
    }

    /// <summary>
    /// A group all-reduce of an explicitly grouped kernel keeps the init of its
    /// slots and its barrier if the threads beyond a count return before it,
    /// whose warps store no slot, and leaves them out in a loop whose trip count
    /// is the same for all threads.
    /// </summary>
    [Theory]
    [MemberData(nameof(GroupBarriers))]
    public void GroupAllReduce_GroupedLaunch_KeepsTheInitAfterAnEarlyReturn(
        BackendType backend,
        string barrier)
    {
        int Count(string kernelName) =>
            CountBarriers(backend, kernelName, barrier);
        Assert.Equal(3, Count(nameof(LaunchKernels.GroupedEarlyReturnAllReduceKernel)));
        Assert.Equal(2, Count(nameof(LaunchKernels.GroupedLoopAllReduceKernel)));
    }

    /// <summary>
    /// A group all-reduce of an implicitly grouped kernel keeps the init of its
    /// slots and its barrier if the threads beyond a count return before it,
    /// also on Metal, whose dispatch otherwise runs only the threads of the
    /// extent and needs no init.
    /// </summary>
    [Theory]
    [MemberData(nameof(GroupBarriers))]
    public void GroupAllReduce_ImplicitLaunch_KeepsTheInitAfterAnEarlyReturn(
        BackendType backend,
        string barrier)
    {
        Assert.Equal(
            3,
            CountBarriers(
                backend,
                nameof(LaunchKernels.ImplicitEarlyReturnAllReduceKernel),
                barrier));
    }

    /// <summary>
    /// A group radix sort of 32 bits of an explicitly grouped kernel has 3 group
    /// barriers per 2-bit digit, one of an implicitly grouped kernel one more,
    /// except on Metal.
    /// </summary>
    [Theory]
    [MemberData(nameof(Barriers))]
    public void GroupRadixSort_GroupedLaunch_LeavesOutTheInitBarrier(
        BackendType backend,
        string barrier,
        bool implicitInitFree)
    {
        int Count(string kernelName) =>
            CountBarriers(backend, kernelName, barrier);
        Assert.Equal(48, Count(nameof(LaunchKernels.GroupedRadixSortKernel)));
        Assert.Equal(
            implicitInitFree ? 48 : 49,
            Count(nameof(LaunchKernels.ImplicitRadixSortKernel)));
    }

    /// <summary>
    /// The collectives of a Metal kernel bound the warps of a group by
    /// <c>[[threads_per_threadgroup]]</c>, the actual size of the threadgroup,
    /// which is smaller than <c>[[dispatch_threads_per_threadgroup]]</c>, the
    /// group dimension, in the last threadgroup of an implicitly grouped launch.
    /// The kernel declares the built-in only if it reads it.
    /// </summary>
    [Theory]
    [InlineData(nameof(LaunchKernels.ImplicitAllReduceKernel))]
    [InlineData(nameof(LaunchKernels.GroupedAllReduceKernel))]
    [InlineData(nameof(LaunchKernels.ImplicitRadixSortKernel))]
    public void GroupCollective_Metal_ReadsThreadsPerThreadgroup(string kernelName)
    {
        var source = GenerateSource(BackendType.Metal, kernelName);
        Assert.Contains(
            "uint3 threads_per_threadgroup [[threads_per_threadgroup]]",
            source,
            StringComparison.Ordinal);
        Assert.Matches(@"[^_]threads_per_threadgroup\.x", source);
    }

    /// <summary>
    /// The CUDA and ROCm kernels are unchanged: the threads beyond the extent of
    /// an implicitly grouped launch return before the collectives, so the init
    /// of the slots stays, and the group dimension bounds the warps of an
    /// explicitly grouped launch.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    public void GroupCollective_CudaROCm_ReadBlockDim(BackendType backend)
    {
        var source = GenerateSource(
            backend,
            nameof(LaunchKernels.GroupedAllReduceKernel));
        Assert.DoesNotContain("threads_per_threadgroup", source);
    }

    /// <summary>
    /// Counts the calls of the barrier in the source of the given kernel, outside
    /// of macro definitions.
    /// </summary>
    private static int CountBarriers(
        BackendType backend,
        string kernelName,
        string barrier)
    {
        var source = GenerateSource(backend, kernelName);
        var pattern = new Regex(@"(?<![\w_])" + Regex.Escape(barrier));
        return source
            .Split('\n')
            .Where(line => !line.TrimStart().StartsWith('#'))
            .Sum(line => pattern.Matches(line).Count);
    }

    /// <summary>
    /// Generates the source of the given kernel for the given backend.
    /// </summary>
    private static string GenerateSource(BackendType backend, string kernelName)
    {
        var kernel = typeof(LaunchKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(backend);
        return helper.GenerateBackendCode(kernel, backend).SourceCode;
    }
}
