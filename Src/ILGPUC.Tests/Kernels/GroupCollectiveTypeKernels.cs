// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupCollectiveTypeKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using System;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Group reductions and scans of the operations and types that OpenCL has
/// native work-group functions for, and of ones that it does not use them for
/// (a product, an exclusive maximum of floats), in implicitly and explicitly
/// grouped kernels, so that every backend's native compiler checks the emitted
/// calls.
/// </summary>
static class GroupCollectiveTypeKernels
{
    public static void GroupReduceMinUIntKernel(
        Index1D index, ArrayView1D<uint, Stride1D.Dense> data) =>
        data[index] = Group.Reduce(data[index], uint.MaxValue, XMath.Min);

    public static void GroupAllReduceMaxIntKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = Group.AllReduce(data[index], int.MinValue, XMath.Max);

    public static void GroupInclusiveScanMaxLongKernel(
        Index1D index, ArrayView1D<long, Stride1D.Dense> data) =>
        data[index] = Group.InclusiveScan(data[index], long.MinValue, XMath.Max);

    public static void GroupExclusiveScanMinULongKernel(
        Index1D index, ArrayView1D<ulong, Stride1D.Dense> data) =>
        data[index] = Group.ExclusiveScan(data[index], ulong.MaxValue, XMath.Min);

    public static void GroupExclusiveScanAddFloatKernel(
        Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
        data[index] = Group.ExclusiveScan(data[index], 0.0f, (a, b) => a + b);

    public static void GroupExclusiveScanMaxFloatKernel(
        Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
        data[index] = Group.ExclusiveScan(
            data[index],
            float.NegativeInfinity,
            XMath.Max);

    public static void GroupAllReduceMinFloatKernel(
        Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
        data[index] = Group.AllReduce(data[index], float.PositiveInfinity, XMath.Min);

    public static void GroupAllReduceMaxDoubleKernel(
        Index1D index, ArrayView1D<double, Stride1D.Dense> data) =>
        data[index] = Group.AllReduce(
            data[index],
            double.NegativeInfinity,
            XMath.Max);

    public static void GroupInclusiveScanAddHalfKernel(
        Index1D index, ArrayView1D<Half, Stride1D.Dense> data) =>
        data[index] = Group.InclusiveScan(data[index], Half.Zero, (a, b) => a + b);

    public static void GroupAllReduceMulIntKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = Group.AllReduce(data[index], 1, (a, b) => a * b);

    // Explicitly grouped kernels, whose work-items all reach the collectives: on
    // OpenCL C 2.0, the native work-group functions; the implicitly grouped
    // kernels above keep the generic lowering

    private static int GetIndex(KernelIndex index) =>
        (int)index.GridIndex * Group.Dimension + index.GroupIndex;

    public static void GroupedReduceMinUIntKernel(
        KernelIndex index, ArrayView1D<uint, Stride1D.Dense> data)
    {
        int i = GetIndex(index);
        data[i] = Group.Reduce(data[i], uint.MaxValue, XMath.Min);
    }

    public static void GroupedAllReduceMaxIntKernel(
        KernelIndex index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int i = GetIndex(index);
        data[i] = Group.AllReduce(data[i], int.MinValue, XMath.Max);
    }

    public static void GroupedInclusiveScanMaxLongKernel(
        KernelIndex index, ArrayView1D<long, Stride1D.Dense> data)
    {
        int i = GetIndex(index);
        data[i] = Group.InclusiveScan(data[i], long.MinValue, XMath.Max);
    }

    public static void GroupedExclusiveScanMinULongKernel(
        KernelIndex index, ArrayView1D<ulong, Stride1D.Dense> data)
    {
        int i = GetIndex(index);
        data[i] = Group.ExclusiveScan(data[i], ulong.MaxValue, XMath.Min);
    }

    public static void GroupedExclusiveScanAddFloatKernel(
        KernelIndex index, ArrayView1D<float, Stride1D.Dense> data)
    {
        int i = GetIndex(index);
        data[i] = Group.ExclusiveScan(data[i], 0.0f, (a, b) => a + b);
    }

    public static void GroupedAllReduceMinFloatKernel(
        KernelIndex index, ArrayView1D<float, Stride1D.Dense> data)
    {
        int i = GetIndex(index);
        data[i] = Group.AllReduce(data[i], float.PositiveInfinity, XMath.Min);
    }

    public static void GroupedAllReduceMaxDoubleKernel(
        KernelIndex index, ArrayView1D<double, Stride1D.Dense> data)
    {
        int i = GetIndex(index);
        data[i] = Group.AllReduce(data[i], double.NegativeInfinity, XMath.Max);
    }

    public static void GroupedInclusiveScanAddHalfKernel(
        KernelIndex index, ArrayView1D<Half, Stride1D.Dense> data)
    {
        int i = GetIndex(index);
        data[i] = Group.InclusiveScan(data[i], Half.Zero, (a, b) => a + b);
    }

    public static void GroupedRadixSortIntKernel(
        KernelIndex index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int i = GetIndex(index);
        data[i] = Group.RadixSort<int, ILGPU.RadixSort.AscendingInt32>(data[i]);
    }
}
