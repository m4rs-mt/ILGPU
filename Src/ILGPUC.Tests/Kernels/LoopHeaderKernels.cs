// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LoopHeaderKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using System.Runtime.CompilerServices;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Kernel definitions for loops whose header has side effects, computes values that
/// are used after the loop, or reads values that were computed before the loop.
/// </summary>
/// <remarks>
/// The execution tests use copies of the same kernels in
/// <c>TestPrograms/BasicLoop/LoopHeader*.cs</c>, under names without the
/// <c>Kernel</c> suffix. Nothing checks that the copies match these kernels, so a
/// change of a kernel has to be made in both places.
/// </remarks>
static class LoopHeaderKernels
{
    /// <summary>
    /// Increments the counter and returns its new value.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Bump(ref int counter)
    {
        counter += 1;
        return counter;
    }

    /// <summary>
    /// Maps a value to one of 16 buckets.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Hash(int value) => (value * 7 + 3) & 15;

    /// <summary>
    /// Counts the iterations of a loop whose condition is an atomic increment.
    /// </summary>
    public static void AtomicConditionKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> counters,
        ArrayView1D<int, Stride1D.Dense> data,
        int limit)
    {
        int n = 0;
        while (Atomic.Add(ref counters[index], 1) < limit)
            n++;
        data[index] = n;
    }

    /// <summary>
    /// Counts the iterations of a loop whose condition increments a counter in memory.
    /// </summary>
    public static void StoreConditionKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> counters,
        ArrayView1D<int, Stride1D.Dense> data,
        int limit)
    {
        int n = 0;
        while (++counters[index] < limit)
            n++;
        data[index] = n;
    }

    /// <summary>
    /// Counts the iterations of a loop whose condition calls a helper with a side
    /// effect.
    /// </summary>
    public static void CallConditionKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> counters,
        ArrayView1D<int, Stride1D.Dense> data,
        int limit)
    {
        int n = 0;
        while (Bump(ref counters[index]) <= limit)
            n++;
        data[index] = n;
    }

    /// <summary>
    /// Halves the values of a group until their sum is zero.
    /// </summary>
    public static void GroupReduceConditionKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int v = data[index];
        int n = 0;
        while (Group.AllReduce(v, 0, (a, b) => a + b) > 0)
        {
            v >>= 1;
            n++;
        }
        data[index] = n;
    }

    /// <summary>
    /// Halves the values of a warp until their sum is zero.
    /// </summary>
    public static void WarpReduceConditionKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int v = data[index];
        int n = 0;
        while (Warp.AllReduce(v, (a, b) => a + b) > 0)
        {
            v >>= 1;
            n++;
        }
        data[index] = n;
    }

    /// <summary>
    /// Follows a chain through a table and uses the last value it loaded.
    /// </summary>
    public static void HeaderLoadAfterLoopKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> table)
    {
        int k = data[index];
        int n = 0;
        int t;
        while ((t = table[k & 15]) > 8)
        {
            k = t & 7;
            n++;
        }
        data[index] = t * 100 + n;
    }

    /// <summary>
    /// Follows a chain through a table and branches on the last value it loaded.
    /// </summary>
    public static void HeaderBranchAfterLoopKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> table)
    {
        int k = data[index];
        int t;
        while ((t = table[k & 15]) > 8)
            k = t & 7;
        if (t > 3)
            data[index] = 1;
        else
            data[index] = 2;
    }

    /// <summary>
    /// Searches for a small hash and uses the last value the condition computed.
    /// </summary>
    public static void HeaderCallAfterLoopKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int v = data[index];
        int q;
        while ((q = Hash(v) * 2) > 12)
            v += 5;
        data[index] = q * 100 + v;
    }

    /// <summary>
    /// Runs a loop as often as an atomic exchange before the loop returned.
    /// </summary>
    public static void AtomicBeforeLoopKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> counters,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int m = Atomic.Exchange(ref counters[index], 0);
        int s = 0;
        for (int i = 0; i < m; i++)
            s += 3;
        data[index] = s;
    }

    /// <summary>
    /// Runs a loop as often as a value loaded before the loop, which the loop
    /// overwrites.
    /// </summary>
    public static void LoadBeforeLoopKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int n = data[index];
        int s = 0;
        for (int i = 0; i < n; i++)
        {
            data[index] = 0;
            s += 2;
        }
        data[index] = s * 100 + n;
    }

    /// <summary>
    /// Sums the indices from the start index up to the first table entry that is at
    /// most 2. The header only loads and tests, so the load stays in the loop
    /// condition.
    /// </summary>
    public static void CountedLoadLoopKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> table)
    {
        int s = 0;
        for (int i = data[index]; table[i & 15] > 2; i++)
            s += i;
        data[index] = s;
    }
}
