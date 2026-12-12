// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: PredicateOperandKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Per-lane conditionals whose uniform condition or arm is itself a conditional.
/// The CPU backend selects per lane and passes the uniform operand to a call.
/// The elements are loaded in front of the conditionals, which can then become
/// selects.
/// </summary>
static class PredicateOperandKernels
{
    public static void UniformSelectConditionKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> a,
        ArrayView1D<int, Stride1D.Dense> output,
        int p,
        int q)
    {
        int x = a[index];
        bool c = p > 3 ? q > 0 : q < -5;
        output[index] = c ? x + 1 : x - 1;
    }

    public static void NotSelectConditionKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> a,
        ArrayView1D<int, Stride1D.Dense> output,
        int p,
        int q)
    {
        int x = a[index];
        output[index] = !(p > 3 ? q > 0 : q < -5) ? x : -x;
    }

    public static void BoolSelectKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> a,
        ArrayView1D<int, Stride1D.Dense> output,
        int p,
        int q)
    {
        int x = a[index];
        bool b = (p > 3 ? q > 0 : q < -5) ? x > 0 : p > x;
        output[index] = b ? 1 : 0;
    }

    public static void ViewSelectKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> a,
        ArrayView1D<int, Stride1D.Dense> b,
        ArrayView1D<int, Stride1D.Dense> output,
        int p,
        int q)
    {
        var source = (p > 3 ? q > 0 : q < -5) ? a : b;
        var lane = a[index] > 1 ? source : b;
        output[index] = lane[index];
    }
}
