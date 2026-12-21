// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BoolNotKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using System.Runtime.CompilerServices;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// An element with a bool field, used to negate a bool loaded from memory.
/// </summary>
public struct BoolNotItem
{
    /// <summary>The payload.</summary>
    public int Value;

    /// <summary>The flag that is tested and negated.</summary>
    public bool Flag;
}

/// <summary>
/// Kernels that negate bool values the compiler cannot fold into a comparison: results
/// of non-inlined calls, bool fields loaded from memory, short-circuit results and
/// float classifications.
/// </summary>
static class BoolNotKernels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool IsOdd(int value) => (value & 1) != 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool IsEven(int value) => !IsOdd(value);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool AllPositive(int a, int b, int c, int d) =>
        a > 0 & b > 0 & c > 0 & d > 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool AnyAbove(int a, int b, int c, int d, int limit) =>
        a > limit | b > limit | c > limit | d > limit;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int ToInt(bool value) => value ? 1 : 0;

    /// <summary>
    /// Loops until a non-inlined bool function returns true.
    /// </summary>
    public static void NoInlineLoopConditionKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int value = data[index];
        int count = 0;
        do
        {
            ++count;
            value += 1;
        }
        while (!IsOdd(value));
        data[index] = count;
    }

    /// <summary>
    /// Branches on a non-inlined bool function, passes its negation to another
    /// function, returns a negation and combines a negation with an or.
    /// </summary>
    public static void NoInlineCallKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int value = input[index];
        if (IsOdd(value))
            output[index * 4] = 1;
        else
            output[index * 4] = 2;
        output[index * 4 + 1] = ToInt(!IsOdd(value));
        output[index * 4 + 2] = ToInt(IsEven(value));
        output[index * 4 + 3] = ToInt(!IsOdd(value) | IsOdd(index.X));
    }

    /// <summary>
    /// Branches on a bool field of a loaded struct and negates it.
    /// </summary>
    public static void BoolFieldKernel(
        Index1D index,
        ArrayView1D<BoolNotItem, Stride1D.Dense> items,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        BoolNotItem item = items[index];
        if (item.Flag)
            output[index * 2] = item.Value;
        else
            output[index * 2] = -1;
        output[index * 2 + 1] = ToInt(!item.Flag);
    }

    /// <summary>
    /// Branches on a flag that is the same for all threads, like a group-wide vote,
    /// and negates another one.
    /// </summary>
    public static void UniformFlagKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int a = input[index];
        int b = input[(index + 1) & 3];
        int c = input[(index + 2) & 3];
        int d = input[(index + 3) & 3];
        bool all = AllPositive(a, b, c, d);
        bool any = AnyAbove(a, b, c, d, 2);
        if (all)
            output[index * 2] = 1;
        else
            output[index * 2] = 2;
        output[index * 2 + 1] = ToInt(!any);
    }

    /// <summary>
    /// Branches on short-circuit conditions over view loads, directly and through
    /// bool locals, and negates the locals.
    /// </summary>
    public static void ShortCircuitKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> a,
        ArrayView1D<int, Stride1D.Dense> b,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        if (a[index] > 0 && b[index] > 0)
            output[index * 4] = 1;
        else
            output[index * 4] = 0;
        bool both = a[index] > 0 && b[index] > 0;
        bool either = a[index] > 0 || b[index] > 0;
        if (either)
            output[index * 4 + 1] = 1;
        else
            output[index * 4 + 1] = 0;
        output[index * 4 + 2] = ToInt(!both);
        output[index * 4 + 3] = ToInt(!either);
    }

    /// <summary>
    /// Branches on the exclusive or of two non-inlined bool functions.
    /// </summary>
    public static void XorBranchKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        bool differ = IsOdd(input[index]) ^ IsOdd(index.X);
        if (differ)
            output[index] = 1;
        else
            output[index] = 2;
    }

    /// <summary>
    /// Negates elements of a bool view, which are loaded as bytes and compared.
    /// </summary>
    public static void BoolViewKernel(
        Index1D index,
        ArrayView1D<bool, Stride1D.Dense> flags,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        output[index] = ToInt(!flags[index]);
    }

    /// <summary>
    /// Negates an integer comparison, which folds into the inverted comparison.
    /// </summary>
    public static void NegatedCompareKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int value = input[index];
        output[index * 2] = ToInt(!(value < 2));
        if (!(value < 2))
            output[index * 2 + 1] = 1;
        else
            output[index * 2 + 1] = 0;
    }

    /// <summary>
    /// Negates float classifications, directly and through a selected classification.
    /// </summary>
    public static void FloatClassKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        float value = input[index];
        output[index * 2] = ToInt(!float.IsNaN(value));
        bool special = index.X > 1 ? float.IsNaN(value) : float.IsInfinity(value);
        if (special)
            output[index * 2 + 1] = 1;
        else
            output[index * 2 + 1] = 2;
    }
}
