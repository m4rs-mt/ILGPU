// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LtUDiamond.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// Test program: CompareULong LtUDiamond
//
// Poses the unsigned-less-than predicate in expanded form: top bits
// extracted by shifting, the two extractions compared for equality, and the whole
// expression combined under && and || before reducing. Unlike the CompareInt and
// CompareFloat programs, which place a bare comparison directly under a ternary and
// so lower to a plain two-way branch, this shape puts comparisons underneath logical
// operators, which is what forms a join in the control-flow graph.
//
// Two kernels share one operand grid. PlainCompare is the control: a lone comparison
// with no logical operator combining it with anything else. DiamondPredicate is the
// suspect: the same operands, but routed through the conjunction and disjunction.
// Each kernel's device result is counted against the same expression evaluated on the
// host, so a mistranslation surfaces as a disagreement wherever it lands rather than
// only at one baked-in operand pair.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    /// <summary>
    /// Control: a bare unsigned comparison reduced by a conditional expression.
    /// </summary>
    public static void PlainCompare(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> a,
        ArrayView1D<ulong, Stride1D.Dense> b,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        result[index] = (a[index] < b[index]) ? 1 : 0;
    }

    /// <summary>
    /// Suspect: comparisons combined under &amp;&amp; and || before reducing.
    /// </summary>
    public static void DiamondPredicate(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> a,
        ArrayView1D<ulong, Stride1D.Dense> b,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        ulong ua = a[index];
        ulong ub = b[index];

        bool aTop = (ua >> 63) != 0;
        bool bTop = (ub >> 63) != 0;
        bool pred = (aTop == bTop && ua < ub) || (!aTop && bTop);

        result[index] = pred ? 1 : 0;
    }
}

static class Program
{
    // Seven operands, ascending, chosen so that index order matches unsigned order.
    // The first five have the top bit clear and the last two have it set, which
    // populates all four combinations of (aTop, bTop) crossed with both orderings.
    static readonly ulong[] Grid =
    [
        0x0000000000000000UL,
        0x0000000000000001UL,
        0x000000007FFFFFFFUL,
        0x0000000080000000UL,
        0x0000000100000000UL,
        0xC000000000000000UL,
        0xFFFFFFFFFFFFFFFFUL,
    ];

    static void Main()
    {
        int n = Grid.Length;
        int len = n * n;

        var av = new ulong[len];
        var bv = new ulong[len];
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++)
            {
                av[(i * n) + j] = Grid[i];
                bv[(i * n) + j] = Grid[j];
            }
        }

        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var xa = stream.Allocate1D(av);
        using var yb = stream.Allocate1D(bv);
        using var rp = stream.Allocate1D<int>(len);
        using var rd = stream.Allocate1D<int>(len);

        stream.Launch((Index1D)len, index =>
            Kernels.PlainCompare(index, xa.View, yb.View, rp.View));
        stream.Launch((Index1D)len, index =>
            Kernels.DiamondPredicate(index, xa.View, yb.View, rd.View));
        stream.Synchronize();

        var plain = rp.GetAsArray1D();
        var diamond = rd.GetAsArray1D();

        int plainAgree = 0, plainDisagree = 0;
        int diamondAgree = 0, diamondDisagree = 0;

        for (int k = 0; k < len; k++)
        {
            // Host oracle: the same two expressions, evaluated on the CPU.
            ulong wa = av[k];
            ulong wb = bv[k];

            bool expectPlain = wa < wb;

            bool wTopA = (wa >> 63) != 0;
            bool wTopB = (wb >> 63) != 0;
            bool expectDiamond = (wTopA == wTopB && wa < wb) || (!wTopA && wTopB);

            if (plain[k] == (expectPlain ? 1 : 0))
                plainAgree++;
            else
                plainDisagree++;

            if (diamond[k] == (expectDiamond ? 1 : 0))
                diamondAgree++;
            else
                diamondDisagree++;
        }

        Console.WriteLine("pairs=" + len);
        Console.WriteLine("plain_agree=" + plainAgree);
        Console.WriteLine("plain_disagree=" + plainDisagree);
        Console.WriteLine("diamond_agree=" + diamondAgree);
        Console.WriteLine("diamond_disagree=" + diamondDisagree);
    }
}
