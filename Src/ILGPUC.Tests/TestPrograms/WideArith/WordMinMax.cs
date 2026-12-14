// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WordMinMax.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WideArith WordMinMax
// Exercises element-wise minimum/maximum on 64-bit words interpreted as UNSIGNED values,
// pairing view loads with view loads, view loads with literal masks, and chained
// comparisons of previously selected values.
// Self-verifies against host-side computation; exits non-zero on mismatch.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    // Word-wise minimum of two 256-bit values stored as four unsigned 64-bit words.
    //
    // Using comparison+ternary operator path instead of Math.Min intrinsic to ensure
    // unsigned semantics: the comparison operators on ulong operands evaluate with
    // unsigned ordering, and the ternary selection picks the winning word.
    public static void Min256Kernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> a,
        ArrayView1D<ulong, Stride1D.Dense> b,
        ArrayView1D<ulong, Stride1D.Dense> result)
    {
        int i = (int)index;
        int idx = i * 4;

        ulong aw0 = a[idx + 0];
        ulong bw0 = b[idx + 0];
        result[idx + 0] = (aw0 < bw0) ? aw0 : bw0;

        ulong aw1 = a[idx + 1];
        ulong bw1 = b[idx + 1];
        result[idx + 1] = (aw1 < bw1) ? aw1 : bw1;

        ulong aw2 = a[idx + 2];
        ulong bw2 = b[idx + 2];
        result[idx + 2] = (aw2 < bw2) ? aw2 : bw2;

        ulong aw3 = a[idx + 3];
        ulong bw3 = b[idx + 3];
        result[idx + 3] = (aw3 < bw3) ? aw3 : bw3;
    }

    // Word-wise maximum of two 256-bit values stored as four unsigned 64-bit words.
    public static void Max256Kernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> a,
        ArrayView1D<ulong, Stride1D.Dense> b,
        ArrayView1D<ulong, Stride1D.Dense> result)
    {
        int i = (int)index;
        int idx = i * 4;

        ulong aw0 = a[idx + 0];
        ulong bw0 = b[idx + 0];
        result[idx + 0] = (aw0 >= bw0) ? aw0 : bw0;

        ulong aw1 = a[idx + 1];
        ulong bw1 = b[idx + 1];
        result[idx + 1] = (aw1 >= bw1) ? aw1 : bw1;

        ulong aw2 = a[idx + 2];
        ulong bw2 = b[idx + 2];
        result[idx + 2] = (aw2 >= bw2) ? aw2 : bw2;

        ulong aw3 = a[idx + 3];
        ulong bw3 = b[idx + 3];
        result[idx + 3] = (aw3 >= bw3) ? aw3 : bw3;
    }

    // Masked min/max: pairs view words with literal masks, covering the
    // view-times-mask and mask-times-view operand shapes, then chains a
    // comparison of two previously selected values.
    //
    // The masks straddle the signed/unsigned ordering divide: 0x8000... is the
    // largest magnitude under unsigned semantics and the smallest under signed
    // semantics, and 0x7FFF... is the mirror image. Using comparison+ternary
    // operator path ensures unsigned semantics throughout.
    public static void MaskedMinMaxKernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> a,
        ArrayView1D<ulong, Stride1D.Dense> result)
    {
        int i = (int)index;
        int idx = i * 4;

        ulong w0 = a[idx + 0];
        ulong w1 = a[idx + 1];
        ulong w2 = a[idx + 2];
        ulong w3 = a[idx + 3];

        // Stage 1: compare view words against masks using ternary selection
        // Cast constants explicitly to ulong to avoid translation issues
        ulong m0 = (w0 < (ulong)0x8000000000000000L) ? w0 : (ulong)0x8000000000000000L;
        ulong m1 = ((ulong)0x7FFFFFFFFFFFFFFFL >= w1) ? (ulong)0x7FFFFFFFFFFFFFFFL : w1;
        ulong m2 = (w2 < (ulong)0xAAAAAAAAAAAAAAAAL) ? w2 : (ulong)0xAAAAAAAAAAAAAAAAL;
        ulong m3 = (w3 >= (ulong)0xAAAAAAAAAAAAAAAAL) ? w3 : (ulong)0xAAAAAAAAAAAAAAAAL;

        // Stage 2: cross-compare the selected values using ternary selection
        result[idx + 0] = (m0 < m2) ? m0 : m2;
        result[idx + 1] = (m1 >= m3) ? m1 : m3;
        result[idx + 2] = (m0 < m3) ? m0 : m3;
        result[idx + 3] = (m1 >= m2) ? m1 : m2;
    }
}

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        // Hand-picked word patterns spanning the unsigned/signed ordering divide.
        // Lane 0: zero. Lane 1: all bits set (largest unsigned, minus one signed).
        // Lane 2: high bit only (smallest signed, 2^63 unsigned).
        // Lane 3: top positive (largest signed, 2^63-1 unsigned).
        // Lanes 4-7: mixed patterns whose high halves sit on opposite sides of the
        // divide, so every pairing of lanes witnesses both orderings agreeing and
        // disagreeing.
        ulong[][] aRows =
        {
            new ulong[] { 0x0000000000000000UL, 0x0000000000000000UL,
                          0x0000000000000000UL, 0x0000000000000000UL },
            new ulong[] { 0xFFFFFFFFFFFFFFFFUL, 0xFFFFFFFFFFFFFFFFUL,
                          0xFFFFFFFFFFFFFFFFUL, 0xFFFFFFFFFFFFFFFFUL },
            new ulong[] { 0x8000000000000000UL, 0x8000000000000000UL,
                          0x8000000000000000UL, 0x8000000000000000UL },
            new ulong[] { 0x7FFFFFFFFFFFFFFFUL, 0x7FFFFFFFFFFFFFFFUL,
                          0x7FFFFFFFFFFFFFFFUL, 0x7FFFFFFFFFFFFFFFUL },
            new ulong[] { 0xDEADBEEFCAFEFABEUL, 0x0000000000000000UL,
                          0xFFFFFFFFFFFFFFFFUL, 0x0000000100000000UL },
            new ulong[] { 0x00000000FFFFFFFFUL, 0xFFFFFFFF00000000UL,
                          0x0000000100000000UL, 0xFFFFFFFFFFFFFFFFUL },
            new ulong[] { 0x0F0F0F0F0F0F0F0FUL, 0xF0F0F0F0F0F0F0F0UL,
                          0x00FF00FF00FF00FFUL, 0xFF00FF00FF00FF00UL },
            new ulong[] { 0x0123456789ABCDEFUL, 0xCDEF0123456789ABUL,
                          0x8000000000000001UL, 0x7FFFFFFFFFFFFFFEUL }
        };

        // Second operand: the word-wise complement of the first. For every word,
        // exactly one of a, b carries the high bit set, so the complement swaps the
        // signed and unsigned winner wherever the two orderings disagree — a leaked
        // signed comparison flips the result.
        ulong[][] bRows = new ulong[aRows.Length][];
        for (int lane = 0; lane < aRows.Length; lane++)
        {
            bRows[lane] = new ulong[4];
            for (int w = 0; w < 4; w++)
                bRows[lane][w] = ~aRows[lane][w];
        }

        // Flatten to 1D arrays (lane-major: lane i occupies words [4i, 4i+4)).
        ulong[] aFlat = new ulong[32];
        ulong[] bFlat = new ulong[32];
        for (int lane = 0; lane < 8; lane++)
        {
            for (int w = 0; w < 4; w++)
            {
                aFlat[lane * 4 + w] = aRows[lane][w];
                bFlat[lane * 4 + w] = bRows[lane][w];
            }
        }

        // Upload to device
        using var aBuf = stream.Allocate1D(aFlat);
        using var bBuf = stream.Allocate1D(bFlat);
        using var minBuf = stream.Allocate1D<ulong>(32);
        using var maxBuf = stream.Allocate1D<ulong>(32);
        using var maskBuf = stream.Allocate1D<ulong>(32);

        // Launch kernels: 8 lanes, each processing one 256-bit value (4 words)
        stream.Launch((Index1D)8, index =>
            Kernels.Min256Kernel(index, aBuf.View, bBuf.View, minBuf.View));
        stream.Launch((Index1D)8, index =>
            Kernels.Max256Kernel(index, aBuf.View, bBuf.View, maxBuf.View));
        stream.Launch((Index1D)8, index =>
            Kernels.MaskedMinMaxKernel(index, aBuf.View, maskBuf.View));
        stream.Synchronize();

        // Download results
        var minData = minBuf.GetAsArray1D();
        var maxData = maxBuf.GetAsArray1D();
        var maskData = maskBuf.GetAsArray1D();

        // Degeneracy gate: reject sweeps whose results are entirely zero. An all-zero
        // result would match an all-zero oracle expectation and certify nothing.
        bool anyNonZero = false;
        foreach (var w in minData) { if (w != 0) { anyNonZero = true; break; } }
        foreach (var w in maxData) { if (w != 0) { anyNonZero = true; break; } }
        foreach (var w in maskData) { if (w != 0) { anyNonZero = true; break; } }
        if (!anyNonZero)
        {
            Console.WriteLine(
                "VERIFICATION: DEGENERATE (all result words zero;" +
                " sweep rejected)");
            Environment.Exit(2);
        }

        // Host-side verification: recompute independently and compare.
        int mismatches = 0;
        for (int lane = 0; lane < 8; lane++)
        {
            int baseIdx = lane * 4;

            // Pairwise kernels: word-wise comparison of the two uploaded streams.
            for (int w = 0; w < 4; w++)
            {
                int idx = baseIdx + w;
                ulong aw = aFlat[idx];
                ulong bw = bFlat[idx];

                // Compute min/max using comparison+ternary (matching kernel logic)
                ulong minVal = (aw < bw) ? aw : bw;
                ulong maxVal = (aw >= bw) ? aw : bw;

                if (minData[idx] != minVal) mismatches++;
                if (maxData[idx] != maxVal) mismatches++;
            }

            // Masked kernel: retranscribe the kernel's cross-word chain exactly.
            ulong w0 = aFlat[baseIdx + 0];
            ulong w1 = aFlat[baseIdx + 1];
            ulong w2 = aFlat[baseIdx + 2];
            ulong w3 = aFlat[baseIdx + 3];

            // Stage 1: compare view words against masks (explicit casts)
            ulong m0 = (w0 < (ulong)0x8000000000000000L)
                ? w0
                : (ulong)0x8000000000000000L;
            ulong m1 = ((ulong)0x7FFFFFFFFFFFFFFFL >= w1)
                ? (ulong)0x7FFFFFFFFFFFFFFFL
                : w1;
            ulong m2 = (w2 < (ulong)0xAAAAAAAAAAAAAAAAL)
                ? w2
                : (ulong)0xAAAAAAAAAAAAAAAAL;
            ulong m3 = (w3 >= (ulong)0xAAAAAAAAAAAAAAAAL)
                ? w3
                : (ulong)0xAAAAAAAAAAAAAAAAL;

            // Stage 2: cross-compare the selected values
            if (maskData[baseIdx + 0] != ((m0 < m2) ? m0 : m2)) mismatches++;
            if (maskData[baseIdx + 1] != ((m1 >= m3) ? m1 : m3)) mismatches++;
            if (maskData[baseIdx + 2] != ((m0 < m3) ? m0 : m3)) mismatches++;
            if (maskData[baseIdx + 3] != ((m1 >= m2) ? m1 : m2)) mismatches++;
        }

        // Print results
        Console.WriteLine("// MinMaxResults");
        for (int lane = 0; lane < 8; lane++)
        {
            int idx = lane * 4;
            Console.WriteLine($"LANE{lane}_MIN:  {minData[idx]:X16}");
            Console.WriteLine($"LANE{lane}_MAX:  {maxData[idx]:X16}");
            Console.WriteLine($"LANE{lane}_MASK: {maskData[idx]:X16}");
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
