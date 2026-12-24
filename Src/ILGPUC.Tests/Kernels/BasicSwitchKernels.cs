// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BasicSwitchKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Kernel definitions for switch statement tests.
/// </summary>
static class BasicSwitchKernels
{
    /// <summary>
    /// Switch that maps input values to different outputs.
    /// </summary>
    public static void SwitchMapKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int value)
    {
        int result;
        switch (value)
        {
            case 0:
                result = 10;
                break;
            case 1:
                result = 20;
                break;
            case 2:
                result = 30;
                break;
            case 3:
                result = 40;
                break;
            default:
                result = -1;
                break;
        }
        data[index] = result;
    }

    /// <summary>
    /// Switch that stores different computed values.
    /// </summary>
    public static void SwitchStoreKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int selector)
    {
        switch (selector)
        {
            case 0:
                data[index] = index.X * 2;
                break;
            case 1:
                data[index] = index.X + 100;
                break;
            case 2:
                data[index] = index.X * index.X;
                break;
            default:
                data[index] = 0;
                break;
        }
    }

    /// <summary>
    /// Selects one of several inputs with a value-yielding switch expression.
    /// </summary>
    /// <remarks>
    /// A switch expression yields a value rather than transferring control, so
    /// every arm converges on a single merge point. The merge introduces phi
    /// values whose sources are the arm blocks, which makes this shape sensitive
    /// to how the translator maintains the predecessor links those phis read.
    /// </remarks>
    public static void SwitchExprSelectKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> src,
        ArrayView1D<int, Stride1D.Dense> selectors,
        ArrayView1D<long, Stride1D.Dense> dst)
    {
        long a = src[index];
        int s = selectors[index];

        long picked = s switch
        {
            0 => a,
            1 => a + 1,
            2 => a + 2,
            3 => a + 3,
            _ => 0
        };

        dst[index] = picked;
    }

    /// <summary>
    /// Guards a cascade with a compound condition and returns early when it fails.
    /// </summary>
    /// <remarks>
    /// The compound condition splits into two comparisons joined by a logical
    /// operator, each of which can fold against a compile-time constant. A folded
    /// comparison leaves one branch target unreachable, and that target must be
    /// retired rather than left standing as a block nothing transfers control to.
    /// </remarks>
    public static void CompoundGuardCascadeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> amounts,
        ArrayView1D<long, Stride1D.Dense> dst)
    {
        int amt = amounts[index];

        if (amt < 0 || amt >= 256)
        {
            dst[index] = 0;
            return;
        }

        long acc;
        switch (amt & 3)
        {
            case 0:
                acc = amt;
                break;
            case 1:
                acc = amt + 1;
                break;
            case 2:
                acc = amt + 2;
                break;
            default:
                acc = amt + 3;
                break;
        }

        dst[index] = acc;
    }

    /// <summary>
    /// Composes a wide value from adjacent limbs using shifts and logical operations.
    /// </summary>
    /// <remarks>
    /// Assembles a 64-bit result from two 32-bit limbs. The low limb is first
    /// reshaped by a switch expression, so the arms converge through shifts and
    /// masks rather than through arithmetic alone, and the composition itself
    /// relies on the wide value surviving the trip through the limb arrays.
    /// </remarks>
    public static void WordExtractionKernel(
        Index1D index,
        ArrayView1D<uint, Stride1D.Dense> limbs,
        ArrayView1D<ulong, Stride1D.Dense> dst)
    {
        uint lo = limbs[2 * index];
        uint hi = limbs[2 * index + 1];

        uint shaped = lo switch
        {
            0 => lo,
            1 => ~lo,
            2 => lo >> 1,
            _ => lo << 1
        };

        dst[index] = ((ulong)shaped << 32) | (ulong)hi;
    }
}
