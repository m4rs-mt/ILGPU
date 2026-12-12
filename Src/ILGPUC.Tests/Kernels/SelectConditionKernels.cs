// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SelectConditionKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Conditionals whose condition is itself a conditional. The inner conditional
/// must be parenthesized, since c ? a : b ? x : y reads as c ? a : (b ? x : y).
/// </summary>
static class SelectConditionKernels
{
    public static void SelectOfSelectConditionKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output,
        int p,
        int q)
    {
        bool c = p > 3 ? q > 0 : q < -5;
        output[index] = c ? 11 : 22;
    }

    public static void NotSelectConditionKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output,
        int p,
        int q)
    {
        bool c = p > 3 ? q > 0 : q < -5;
        output[index] = !c ? 1 : 2;
    }

    public static void NotSelectBoolStoreKernel(
        Index1D index,
        ArrayView1D<bool, Stride1D.Dense> output,
        int p,
        int q)
    {
        output[index] = !(p > 3 ? q > 0 : q < -5);
    }

    public static void SharedSelectConditionKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output,
        int p,
        int q)
    {
        bool c = p > 3 ? q > 0 : q < -5;
        int value = c ? 11 : 22;
        output[index] = value * value + value;
    }

    public static void PerLaneSelectConditionKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> p,
        ArrayView1D<int, Stride1D.Dense> q,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        bool c = p[index] > 3 ? q[index] > 0 : q[index] < -5;
        output[index] = c ? 11 : 22;
    }

    /// <summary>
    /// A conditional in the false arm of another conditional. The condition of
    /// the outer conditional is a bool parameter and its arms are parameters, so
    /// that the optimizer neither rewrites the arms into arithmetic nor inverts
    /// the condition to move the nested conditional into the true arm (it does
    /// that for a comparison as the condition).
    /// </summary>
    public static void SelectInFalseArmOfValuesKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output,
        bool flag,
        int q,
        int a,
        int b,
        int c)
    {
        output[index] = flag ? a : q > 0 ? b : c;
    }

    /// <summary>
    /// A single conditional whose condition is a plain comparison.
    /// </summary>
    public static void ComparisonConditionKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output,
        int p)
    {
        output[index] = p > 3 ? 11 : 22;
    }
}
