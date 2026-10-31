// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NegationKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using System;
using System.Runtime.CompilerServices;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Negations of negations and other combinations of prefix operators. The
/// helpers are not inlined, so that the optimizer keeps both negations.
/// </summary>
static class NegationKernels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Id(int value) => value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Id(long value) => value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static uint Id(uint value) => value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float Id(float value) => value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Half Id(Half value) => value;

    public static void NegNegIntKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int value = -Id(data[index]);
        data[index] = -value;
    }

    public static void NegNegLongKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> data)
    {
        long value = -Id(data[index]);
        data[index] = -value;
    }

    public static void NegNegUIntKernel(
        Index1D index,
        ArrayView1D<uint, Stride1D.Dense> data)
    {
        uint value = 0u - Id(data[index]);
        data[index] = 0u - value;
    }

    public static void NegNegFloatKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data)
    {
        float value = -Id(data[index]);
        data[index] = -value;
    }

    public static void NegNegHalfKernel(
        Index1D index,
        ArrayView1D<Half, Stride1D.Dense> data)
    {
        Half value = -Id(data[index]);
        data[index] = -value;
    }

    public static void NegNegCastKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        long value = -(long)-Id(data[index]);
        data[index] = (int)-(-value);
    }

    public static void NegNegScalarKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int scalar)
    {
        int value = -scalar;
        data[index] = -value;
    }

    public static void NegNegGroupIndexKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int value = -Group.Index;
        data[index] = -value;
    }

    /// <summary>
    /// Combinations of prefix and infix operators that do not form a different
    /// token and are emitted without parentheses.
    /// </summary>
    public static void NegatedOperandsKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int value = Id(data[index]);
        int negated = -Id(value);
        int complement = ~Id(value);
        data[index * 5] = value - negated;
        data[index * 5 + 1] = value + -Id(value);
        data[index * 5 + 2] = Id(value) - -1;
        data[index * 5 + 3] = -complement;
        data[index * 5 + 4] = ~-Id(value);
    }
}
