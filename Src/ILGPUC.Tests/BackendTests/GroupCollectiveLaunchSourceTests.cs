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
using System.Linq;
using Regex = System.Text.RegularExpressions.Regex;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that the group collectives of an explicitly grouped kernel, whose
/// threads all reach them, need no initialized per-warp slots and one barrier
/// less than those of an implicitly grouped kernel, whose threads beyond the
/// extent return before the kernel body.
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

    /// <summary>
    /// The group barrier of each GPU backend that lowers these collectives
    /// (OpenCL has native work-group reductions, scans and radix sort ranks).
    /// </summary>
    public static TheoryData<BackendType, string> Barriers => new()
    {
        { BackendType.Cuda, "__syncthreads()" },
        { BackendType.ROCm, "__syncthreads()" },
        { BackendType.Metal, "threadgroup_barrier(mem_flags::mem_threadgroup)" },
    };

    /// <summary>
    /// A group all-reduce of an explicitly grouped kernel has 2 group barriers,
    /// one of an implicitly grouped kernel 3 (with the init of the slots).
    /// </summary>
    [Theory]
    [MemberData(nameof(Barriers))]
    public void GroupAllReduce_GroupedLaunch_LeavesOutTheInitBarrier(
        BackendType backend,
        string barrier)
    {
        int Count(string kernelName) =>
            CountBarriers(backend, kernelName, barrier);
        Assert.Equal(2, Count(nameof(LaunchKernels.GroupedAllReduceKernel)));
        Assert.Equal(3, Count(nameof(LaunchKernels.ImplicitAllReduceKernel)));
    }

    /// <summary>
    /// A group all-reduce of an explicitly grouped kernel keeps the init of its
    /// slots and its barrier if the threads beyond a count return before it,
    /// whose warps store no slot, and leaves them out in a loop whose trip count
    /// is the same for all threads.
    /// </summary>
    [Theory]
    [MemberData(nameof(Barriers))]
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
    /// A group radix sort of 32 bits of an explicitly grouped kernel has 3 group
    /// barriers per 2-bit digit, one of an implicitly grouped kernel one more.
    /// </summary>
    [Theory]
    [MemberData(nameof(Barriers))]
    public void GroupRadixSort_GroupedLaunch_LeavesOutTheInitBarrier(
        BackendType backend,
        string barrier)
    {
        int Count(string kernelName) =>
            CountBarriers(backend, kernelName, barrier);
        Assert.Equal(48, Count(nameof(LaunchKernels.GroupedRadixSortKernel)));
        Assert.Equal(49, Count(nameof(LaunchKernels.ImplicitRadixSortKernel)));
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
        var kernel = typeof(LaunchKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(backend);
        var source = helper.GenerateBackendCode(kernel, backend).SourceCode;
        var pattern = new Regex(@"(?<![\w_])" + Regex.Escape(barrier));
        return source
            .Split('\n')
            .Where(line => !line.TrimStart().StartsWith('#'))
            .Sum(line => pattern.Matches(line).Count);
    }
}
