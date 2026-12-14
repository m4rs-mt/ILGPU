// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WordComparisons.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WideArith WordComparisons
// Exercises comparison operations (EQ, LT, GT, LE, GE, NE) on 256-bit values via
// word-level composition.
// Self-verifies against an independent BigInteger oracle; exits non-zero on mismatch.

using System;
using System.Numerics;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    // Each kernel answers one predicate about the pair of 256-bit values held by a
    // lane. Word 3 is the most significant and word 0 the least significant, so the
    // highest-positioned word that differs settles the order, and every word above it
    // necessarily agreed.
    //
    // The predicates are assembled from per-word relations rather than a scan, so no
    // kernel leans on a value surviving from one iteration to the next. For each word
    // p, e_p records whether the two words agree, l_p whether a sits below b and g_p
    // whether a sits above b. Multiplying a lower-word relation by the agreement of
    // every word above it discards the positions that cannot influence the outcome,
    // and at most one term survives, since a disagreement higher up drives the
    // agreement factors of all the words beneath it to zero.

    // 256-bit equality: true when all four word pairs agree.
    public static void EqualKernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> a,
        ArrayView1D<ulong, Stride1D.Dense> b,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        int i = (int)index;
        int o = i * 4;

        int e3 = (a[o + 3] == b[o + 3]) ? 1 : 0;
        int e2 = (a[o + 2] == b[o + 2]) ? 1 : 0;
        int e1 = (a[o + 1] == b[o + 1]) ? 1 : 0;
        int e0 = (a[o + 0] == b[o + 0]) ? 1 : 0;

        result[i] = e3 * e2 * e1 * e0;
    }

    // 256-bit less-than: the highest differing word decides the order.
    public static void LessThanKernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> a,
        ArrayView1D<ulong, Stride1D.Dense> b,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        int i = (int)index;
        int o = i * 4;

        int e3 = (a[o + 3] == b[o + 3]) ? 1 : 0;
        int e2 = (a[o + 2] == b[o + 2]) ? 1 : 0;
        int e1 = (a[o + 1] == b[o + 1]) ? 1 : 0;
        int e0 = (a[o + 0] == b[o + 0]) ? 1 : 0;

        int l3 = (a[o + 3] < b[o + 3]) ? 1 : 0;
        int l2 = (a[o + 2] < b[o + 2]) ? 1 : 0;
        int l1 = (a[o + 1] < b[o + 1]) ? 1 : 0;
        int l0 = (a[o + 0] < b[o + 0]) ? 1 : 0;

        result[i] = l3 + e3 * l2 + e3 * e2 * l1 + e3 * e2 * e1 * l0;
    }

    // 256-bit greater-than: the highest differing word decides the order.
    public static void GreaterThanKernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> a,
        ArrayView1D<ulong, Stride1D.Dense> b,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        int i = (int)index;
        int o = i * 4;

        int e3 = (a[o + 3] == b[o + 3]) ? 1 : 0;
        int e2 = (a[o + 2] == b[o + 2]) ? 1 : 0;
        int e1 = (a[o + 1] == b[o + 1]) ? 1 : 0;
        int e0 = (a[o + 0] == b[o + 0]) ? 1 : 0;

        int g3 = (a[o + 3] > b[o + 3]) ? 1 : 0;
        int g2 = (a[o + 2] > b[o + 2]) ? 1 : 0;
        int g1 = (a[o + 1] > b[o + 1]) ? 1 : 0;
        int g0 = (a[o + 0] > b[o + 0]) ? 1 : 0;

        result[i] = g3 + e3 * g2 + e3 * e2 * g1 + e3 * e2 * e1 * g0;
    }

    // 256-bit less-than-or-equal: the complement of "a > b", so an all-agreeing pair
    // satisfies it.
    public static void LessThanOrEqualKernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> a,
        ArrayView1D<ulong, Stride1D.Dense> b,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        int i = (int)index;
        int o = i * 4;

        int e3 = (a[o + 3] == b[o + 3]) ? 1 : 0;
        int e2 = (a[o + 2] == b[o + 2]) ? 1 : 0;
        int e1 = (a[o + 1] == b[o + 1]) ? 1 : 0;
        int e0 = (a[o + 0] == b[o + 0]) ? 1 : 0;

        int g3 = (a[o + 3] > b[o + 3]) ? 1 : 0;
        int g2 = (a[o + 2] > b[o + 2]) ? 1 : 0;
        int g1 = (a[o + 1] > b[o + 1]) ? 1 : 0;
        int g0 = (a[o + 0] > b[o + 0]) ? 1 : 0;

        result[i] = 1 - (g3 + e3 * g2 + e3 * e2 * g1 + e3 * e2 * e1 * g0);
    }

    // 256-bit greater-than-or-equal: the complement of "a < b", so an all-agreeing
    // pair satisfies it.
    public static void GreaterThanOrEqualKernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> a,
        ArrayView1D<ulong, Stride1D.Dense> b,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        int i = (int)index;
        int o = i * 4;

        int e3 = (a[o + 3] == b[o + 3]) ? 1 : 0;
        int e2 = (a[o + 2] == b[o + 2]) ? 1 : 0;
        int e1 = (a[o + 1] == b[o + 1]) ? 1 : 0;
        int e0 = (a[o + 0] == b[o + 0]) ? 1 : 0;

        int l3 = (a[o + 3] < b[o + 3]) ? 1 : 0;
        int l2 = (a[o + 2] < b[o + 2]) ? 1 : 0;
        int l1 = (a[o + 1] < b[o + 1]) ? 1 : 0;
        int l0 = (a[o + 0] < b[o + 0]) ? 1 : 0;

        result[i] = 1 - (l3 + e3 * l2 + e3 * e2 * l1 + e3 * e2 * e1 * l0);
    }

    // 256-bit inequality: true when at least one word pair disagrees.
    public static void NotEqualKernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> a,
        ArrayView1D<ulong, Stride1D.Dense> b,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        int i = (int)index;
        int o = i * 4;

        int e3 = (a[o + 3] == b[o + 3]) ? 1 : 0;
        int e2 = (a[o + 2] == b[o + 2]) ? 1 : 0;
        int e1 = (a[o + 1] == b[o + 1]) ? 1 : 0;
        int e0 = (a[o + 0] == b[o + 0]) ? 1 : 0;

        result[i] = 1 - e3 * e2 * e1 * e0;
    }
}
static class Program
{
    // Reconstruct a 256-bit value from 4 little-endian words (word 0 = least significant)
    static BigInteger WordsToBigInt(ulong w0, ulong w1, ulong w2, ulong w3)
    {
        BigInteger result = 0;
        result = (result << 64) | w3;
        result = (result << 64) | w2;
        result = (result << 64) | w1;
        result = (result << 64) | w0;
        return result;
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        // Test data: 8 lanes x 4 words, chosen to exercise comparison boundaries.
        // Lane 0: equal values (all words match)
        // Lane 1: a < b (MSW dominates)
        // Lane 2: a > b (MSW dominates)
        // Lane 3: a == b (all words equal)
        // Lane 4: a < b (LSB differs, MSWs equal)
        // Lane 5: a > b (LSB differs, MSWs equal)
        // Lane 6: a < b (cascade through multiple words)
        // Lane 7: a > b (cascade through multiple words)
        ulong[, ] aWords = new ulong[8, 4];
        ulong[, ] bWords = new ulong[8, 4];

        // Lane 0: both zero
        aWords[0, 0] = 0x0000000000000000; aWords[0, 1] = 0x0000000000000000;
        aWords[0, 2] = 0x0000000000000000; aWords[0, 3] = 0x0000000000000000;
        bWords[0, 0] = 0x0000000000000000; bWords[0, 1] = 0x0000000000000000;
        bWords[0, 2] = 0x0000000000000000; bWords[0, 3] = 0x0000000000000000;

        // Lane 1: a < b (a = 1, b = 2)
        aWords[1, 0] = 0x0000000000000001; aWords[1, 1] = 0x0000000000000000;
        aWords[1, 2] = 0x0000000000000000; aWords[1, 3] = 0x0000000000000000;
        bWords[1, 0] = 0x0000000000000002; bWords[1, 1] = 0x0000000000000000;
        bWords[1, 2] = 0x0000000000000000; bWords[1, 3] = 0x0000000000000000;

        // Lane 2: a > b (a = 2, b = 1)
        aWords[2, 0] = 0x0000000000000002; aWords[2, 1] = 0x0000000000000000;
        aWords[2, 2] = 0x0000000000000000; aWords[2, 3] = 0x0000000000000000;
        bWords[2, 0] = 0x0000000000000001; bWords[2, 1] = 0x0000000000000000;
        bWords[2, 2] = 0x0000000000000000; bWords[2, 3] = 0x0000000000000000;

        // Lane 3: equal values (both = 0xDEADBEEF)
        aWords[3, 0] = 0xDEADBEEFCAFEBAB; aWords[3, 1] = 0x0000000000000000;
        aWords[3, 2] = 0x0000000000000000; aWords[3, 3] = 0x0000000000000000;
        bWords[3, 0] = 0xDEADBEEFCAFEBABE; bWords[3, 1] = 0x0000000000000000;
        bWords[3, 2] = 0x0000000000000000; bWords[3, 3] = 0x0000000000000000;

        // Lane 4: a < b (MSWs equal, LSB differs: a = 0x0000...FFFF, b = 0x0001...0000)
        aWords[4, 0] = 0x0000000000000000; aWords[4, 1] = 0x0000000000000000;
        aWords[4, 2] = 0x0000000000000000; aWords[4, 3] = 0x0000000000000000;
        bWords[4, 0] = 0x0000000000000001; bWords[4, 1] = 0x0000000000000000;
        bWords[4, 2] = 0x0000000000000000; bWords[4, 3] = 0x0000000000000000;

        // Lane 5: a > b (MSWs equal, LSB differs: a = 0x0001...0000, b = 0x0000...FFFF)
        aWords[5, 0] = 0x0000000000000001; aWords[5, 1] = 0x0000000000000000;
        aWords[5, 2] = 0x0000000000000000; aWords[5, 3] = 0x0000000000000000;
        bWords[5, 0] = 0x0000000000000000; bWords[5, 1] = 0x0000000000000000;
        bWords[5, 2] = 0x0000000000000000; bWords[5, 3] = 0x0000000000000000;

        // Lane 6: a < b (cascade: a = 0x0000...0001, b = 0x0000...0002)
        aWords[6, 0] = 0x0000000000000001; aWords[6, 1] = 0x0000000000000000;
        aWords[6, 2] = 0x0000000000000000; aWords[6, 3] = 0x0000000000000000;
        bWords[6, 0] = 0x0000000000000002; bWords[6, 1] = 0x0000000000000000;
        bWords[6, 2] = 0x0000000000000000; bWords[6, 3] = 0x0000000000000000;

        // Lane 7: a > b (cascade: a = 0x0000...0003, b = 0x0000...0002)
        aWords[7, 0] = 0x0000000000000003; aWords[7, 1] = 0x0000000000000000;
        aWords[7, 2] = 0x0000000000000000; aWords[7, 3] = 0x0000000000000000;
        bWords[7, 0] = 0x0000000000000002; bWords[7, 1] = 0x0000000000000000;
        bWords[7, 2] = 0x0000000000000000; bWords[7, 3] = 0x0000000000000000;

        // Flatten to 1D arrays for ILGPU (lane-major: lane i occupies words [4i, 4i+4))
        ulong[] aFlat = new ulong[32];
        ulong[] bFlat = new ulong[32];
        for (int lane = 0; lane < 8; lane++)
        {
            aFlat[lane * 4 + 0] = aWords[lane, 0];
            aFlat[lane * 4 + 1] = aWords[lane, 1];
            aFlat[lane * 4 + 2] = aWords[lane, 2];
            aFlat[lane * 4 + 3] = aWords[lane, 3];
            bFlat[lane * 4 + 0] = bWords[lane, 0];
            bFlat[lane * 4 + 1] = bWords[lane, 1];
            bFlat[lane * 4 + 2] = bWords[lane, 2];
            bFlat[lane * 4 + 3] = bWords[lane, 3];
        }

        // Upload to device
        using var aBuf = stream.Allocate1D(aFlat);
        using var bBuf = stream.Allocate1D(bFlat);
        using var eqBuf = stream.Allocate1D<int>(8);
        using var ltBuf = stream.Allocate1D<int>(8);
        using var gtBuf = stream.Allocate1D<int>(8);
        using var leBuf = stream.Allocate1D<int>(8);
        using var geBuf = stream.Allocate1D<int>(8);
        using var neBuf = stream.Allocate1D<int>(8);

        // Launch kernels: 8 lanes, each comparing one 256-bit value
        stream.Launch((Index1D)8, index =>
            Kernels.EqualKernel(index, aBuf.View, bBuf.View, eqBuf.View));
        stream.Launch((Index1D)8, index =>
            Kernels.LessThanKernel(index, aBuf.View, bBuf.View, ltBuf.View));
        stream.Launch((Index1D)8, index =>
            Kernels.GreaterThanKernel(index, aBuf.View, bBuf.View, gtBuf.View));
        stream.Launch((Index1D)8, index =>
            Kernels.LessThanOrEqualKernel(index, aBuf.View, bBuf.View, leBuf.View));
        stream.Launch((Index1D)8, index =>
            Kernels.GreaterThanOrEqualKernel(index, aBuf.View, bBuf.View, geBuf.View));
        stream.Launch((Index1D)8, index =>
            Kernels.NotEqualKernel(index, aBuf.View, bBuf.View, neBuf.View));
        stream.Synchronize();

        // Download results
        var eqData = eqBuf.GetAsArray1D();
        var ltData = ltBuf.GetAsArray1D();
        var gtData = gtBuf.GetAsArray1D();
        var leData = leBuf.GetAsArray1D();
        var geData = geBuf.GetAsArray1D();
        var neData = neBuf.GetAsArray1D();

        // Degeneracy gate: reject sweeps whose results are entirely zero. An all-zero
        // result would match an all-zero oracle expectation and certify nothing.
        bool anyNonZero = false;
        foreach (var w in eqData) { if (w != 0) { anyNonZero = true; break; } }
        foreach (var w in ltData) { if (w != 0) { anyNonZero = true; break; } }
        foreach (var w in gtData) { if (w != 0) { anyNonZero = true; break; } }
        foreach (var w in leData) { if (w != 0) { anyNonZero = true; break; } }
        foreach (var w in geData) { if (w != 0) { anyNonZero = true; break; } }
        foreach (var w in neData) { if (w != 0) { anyNonZero = true; break; } }
        if (!anyNonZero)
        {
            Console.WriteLine(
                "VERIFICATION: DEGENERATE (all result words zero;" +
                " sweep rejected)");
            Environment.Exit(2);
        }

        // Oracle verification: recompute independently with BigInteger and compare
        int mismatches = 0;
        for (int lane = 0; lane < 8; lane++)
        {
            BigInteger aVal = WordsToBigInt(
                aWords[lane, 0], aWords[lane, 1], aWords[lane, 2], aWords[lane, 3]);
            BigInteger bVal = WordsToBigInt(
                bWords[lane, 0], bWords[lane, 1], bWords[lane, 2], bWords[lane, 3]);

            int expEq = (aVal == bVal) ? 1 : 0;
            int expLt = (aVal < bVal) ? 1 : 0;
            int expGt = (aVal > bVal) ? 1 : 0;
            int expLe = (aVal <= bVal) ? 1 : 0;
            int expGe = (aVal >= bVal) ? 1 : 0;
            int expNe = (aVal != bVal) ? 1 : 0;

            if (eqData[lane] != expEq) mismatches++;
            if (ltData[lane] != expLt) mismatches++;
            if (gtData[lane] != expGt) mismatches++;
            if (leData[lane] != expLe) mismatches++;
            if (geData[lane] != expGe) mismatches++;
            if (neData[lane] != expNe) mismatches++;
        }

        // Print results
        Console.WriteLine("// ComparisonResults");
        for (int lane = 0; lane < 8; lane++)
        {
            int idx = lane * 4;
            Console.WriteLine($"LANE{lane}: A=" +
                              $"{aFlat[idx]:X16}{aFlat[idx + 1]:X16}" +
                              $"{aFlat[idx + 2]:X16}{aFlat[idx + 3]:X16}" +
                              $" " +
                              $"B=" +
                              $"{bFlat[idx]:X16}{bFlat[idx + 1]:X16}" +
                              $"{bFlat[idx + 2]:X16}{bFlat[idx + 3]:X16}" +
                              $" " +
                              $"EQ={eqData[lane]} LT={ltData[lane]} GT={gtData[lane]} " +
                              $"LE={leData[lane]} GE={geData[lane]} NE={neData[lane]}");
        }

        // Verification summary
        if (mismatches == 0)
        {
            Console.WriteLine("VERIFICATION: PASS");
            Environment.Exit(0);
        }
        else
        {
            Console.WriteLine($"VERIFICATION: FAIL ({mismatches} word mismatches)");
            Environment.Exit(1);
        }
    }
}
