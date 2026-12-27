// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BooleanLogicKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Kernels probing how a logical operator interacts with a comparison OPERAND KIND.
///
/// Two spellings of the same predicate differ in exactly one respect: whether the operand
/// handed to <c>&amp;&amp;</c> is a comparison <em>expression</em> or a boolean
/// <em>local</em>.
///
///   expression  —  (a &lt; b) &amp;&amp; (c &lt; d)
///   local       —  bool u = a &lt; b;  u &amp;&amp; (c &lt; d)
///
/// Semantically identical. Syntactically they lower differently: the first places a
/// comparison directly beneath the logical operator, the second places a variable read.
/// If the two disagree on the device, the discrepancy is in the translator, not the
/// program — and the shape that fails names the construct the emitter mishandles.
///
/// Each kernel writes 1 or 0 per lane, so a divergence shows up as a wrong lane count
/// rather than a subtly wrong magnitude.
/// </summary>
static class BooleanLogicKernels
{
    /// <summary>
    /// Baseline: a lone comparison feeding a conditional expression. Establishes that the
    /// comparison itself translates correctly, so any later divergence implicates the
    /// logical operator rather than the comparator.
    /// </summary>
    public static void LoneComparison(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> a,
        ArrayView1D<long, Stride1D.Dense> b,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        result[index] = (a[index] < b[index]) ? 1 : 0;
    }

    /// <summary>
    /// A comparison expression placed directly beneath <c>&amp;&amp;</c>, with no
    /// intervening local. This is the shape suspected of tripping the emitter.
    /// </summary>
    public static void ComparisonUnderAnd(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> a,
        ArrayView1D<long, Stride1D.Dense> b,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        result[index] = ((a[index] < b[index]) && (a[index] > b[index])) ? 1 : 0;
    }

    /// <summary>
    /// The same conjunction, but with the LEFT operand hoisted into a local
    /// first. Isolates
    /// operand kind from operand position: if hoisting repairs it, the trouble is the
    /// expression sitting under the operator, not the operator itself.
    /// </summary>
    public static void LeftOperandsHoisted(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> a,
        ArrayView1D<long, Stride1D.Dense> b,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        bool u = a[index] < b[index];
        bool v = a[index] > b[index];
        result[index] = (u && v) ? 1 : 0;
    }

    /// <summary>
    /// A conjunction mixing a hoisted local with a fresh comparison expression.
    /// Asymmetric
    /// on purpose: the two operands have different kinds, so a fault here indicts the
    /// mixed form specifically.
    /// </summary>
    public static void MixedOperands(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> a,
        ArrayView1D<long, Stride1D.Dense> b,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        bool u = a[index] < b[index];
        result[index] = (u && (a[index] > b[index])) ? 1 : 0;
    }

    /// <summary>
    /// A disjunction over two comparison expressions. Mirrors the conjunction case with
    /// the opposite operator, to catch an emitter that special-cases one of the two.
    /// </summary>
    public static void ComparisonsUnderOr(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> a,
        ArrayView1D<long, Stride1D.Dense> b,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        result[index] = ((a[index] < b[index]) || (a[index] > b[index])) ? 1 : 0;
    }

    /// <summary>
    /// Three-way disjunction over comparison expressions, forcing a wider merge lattice
    /// than the two-operand cases.
    /// </summary>
    public static void TripleDisjunction(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> a,
        ArrayView1D<long, Stride1D.Dense> b,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        result[index] =
            ((a[index] < b[index]) || (a[index] > b[index]) || (a[index] == b[index]))
                ? 1
                : 0;
    }

    /// <summary>
    /// Nested conjunctions and disjunctions over comparison expressions — the shape a
    /// guarded unsigned-comparison helper tends to grow into.
    /// </summary>
    public static void NestedMixed(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> a,
        ArrayView1D<long, Stride1D.Dense> b,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        bool u = a[index] < b[index];
        bool v = (a[index] >> 32) < (b[index] >> 32);

        result[index] =
            ((u == v && a[index] < b[index]) || ((!u) && v))
                ? 1
                : 0;
    }
}
