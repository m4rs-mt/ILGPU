// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: PredicateBarrierKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Tests.Framework;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Kernel definitions for Group and Warp BarrierPopCount, BarrierAnd and
/// BarrierOr.
/// </summary>
static class PredicateBarrierKernels
{
    /// <summary>
    /// Stores Group.BarrierPopCount(data[index] != 0) into data[index].
    /// </summary>
    [RequiresCapability(BackendCapability.PredicateBarriers)]
    public static void GroupBarrierPopCountKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        data[index] = Group.BarrierPopCount(data[index] != 0);
    }

    /// <summary>
    /// Stores Group.BarrierAnd(data[index] != 0) into data[index].
    /// </summary>
    [RequiresCapability(BackendCapability.PredicateBarriers)]
    public static void GroupBarrierAndKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        data[index] = Group.BarrierAnd(data[index] != 0) ? 1 : 0;
    }

    /// <summary>
    /// Stores Group.BarrierOr(data[index] != 0) into data[index].
    /// </summary>
    [RequiresCapability(BackendCapability.PredicateBarriers)]
    public static void GroupBarrierOrKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        data[index] = Group.BarrierOr(data[index] != 0) ? 1 : 0;
    }

    /// <summary>
    /// Stores Warp.BarrierPopCount(data[index] != 0) into data[index].
    /// </summary>
    [RequiresCapability(BackendCapability.PredicateBarriers)]
    public static void WarpBarrierPopCountKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        data[index] = Warp.BarrierPopCount(data[index] != 0);
    }

    /// <summary>
    /// Stores Warp.BarrierAnd(data[index] != 0) into data[index].
    /// </summary>
    [RequiresCapability(BackendCapability.PredicateBarriers)]
    public static void WarpBarrierAndKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        data[index] = Warp.BarrierAnd(data[index] != 0) ? 1 : 0;
    }

    /// <summary>
    /// Stores Warp.BarrierOr(data[index] != 0) into data[index].
    /// </summary>
    [RequiresCapability(BackendCapability.PredicateBarriers)]
    public static void WarpBarrierOrKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        data[index] = Warp.BarrierOr(data[index] != 0) ? 1 : 0;
    }

    /// <summary>
    /// Calls Group.BarrierOr between two stores and discards its result.
    /// </summary>
    [RequiresCapability(BackendCapability.PredicateBarriers)]
    public static void GroupBarrierOrUnusedKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        data[index] = index.X;
        Group.BarrierOr(index.X == 0);
        data[index] = data[index] + 1;
    }

    /// <summary>
    /// Calls Warp.BarrierPopCount between two stores and discards its result.
    /// </summary>
    [RequiresCapability(BackendCapability.PredicateBarriers)]
    public static void WarpBarrierPopCountUnusedKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        data[index] = index.X;
        Warp.BarrierPopCount(index.X == 0);
        data[index] = data[index] + 1;
    }

    /// <summary>
    /// Combines Group.BarrierPopCount and Group.BarrierAnd over the iterations of
    /// a loop, so that each call site runs repeatedly.
    /// </summary>
    [RequiresCapability(BackendCapability.PredicateBarriers)]
    public static void GroupBarrierLoopKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int sum = 0;
        for (int k = 0; k < 4; ++k)
        {
            int value = data[index];
            sum += Group.BarrierPopCount(value > k);
            sum += Group.BarrierAnd(value >= k) ? 100 : 0;
        }
        data[index] = sum;
    }

    /// <summary>
    /// Combines Warp.BarrierPopCount and Warp.BarrierAnd over the iterations of a
    /// loop, so that each call site runs repeatedly.
    /// </summary>
    [RequiresCapability(BackendCapability.PredicateBarriers)]
    public static void WarpBarrierLoopKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int sum = 0;
        for (int k = 0; k < 4; ++k)
        {
            int value = data[index];
            sum += Warp.BarrierPopCount(value > k);
            sum += Warp.BarrierAnd(value >= k) ? 100 : 0;
        }
        data[index] = sum;
    }

    /// <summary>
    /// Counts a group-uniform predicate taken from a scalar kernel parameter.
    /// </summary>
    [RequiresCapability(BackendCapability.PredicateBarriers)]
    public static void GroupBarrierPopCountUniformKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int flag)
    {
        data[index] = Group.BarrierPopCount(flag != 0);
    }
}
