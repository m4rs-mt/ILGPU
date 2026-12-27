// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WordSubtraction.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WideArith WordSubtraction
// Exercises 256-bit subtraction via word-level composition (borrow propagation across
// 4 words).
// Self-verifies against an independent BigInteger oracle; exits non-zero on mismatch.

using System;
using System.Numerics;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    // 256-bit subtraction: borrow propagation across 4 words (little-endian: word
    // 0 = least significant).
    //
    // Borrow-out detection for a word-level subtractor: given operands x, y and
    // incoming borrow bin,
    // the difference is d = (x - y - bin) mod 2^64 and the borrow-out is [x - y -
    // bin < 0] = [x < y + bin].
    // Expanding by cases on bin:
    //   - bin = 0: borrow-out = [x < y]
    //   - bin = 1: borrow-out = [x < y + 1] = [x <= y] = [x < y] | [x == y]
    // Combined: borrow-out = [x < y] | ([x == y] & bin).
    //
    // Note the asymmetry with addition: the two-step decomposition (t = x + y, s =
    // t + cin) used for
    // carry detection does NOT transfer to subtraction, because the modular
    // reduction t = (x - y) mod 2^64
    // destroys the sign information. For example, x=0, y=1, bin=0 gives t = MAX (a
    // large positive residue),
    // yet the true difference -1 is negative. The direct case-split on (x < y) |
    // (x == y) is required.
    public static void Sub256Kernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> a,
        ArrayView1D<ulong, Stride1D.Dense> b,
        ArrayView1D<ulong, Stride1D.Dense> diff)
    {
        int i = (int)index;
        int idx = i * 4;

        // Word 0 (least significant), no incoming borrow
        ulong a0 = a[idx + 0];
        ulong b0 = b[idx + 0];
        ulong d0 = a0 - b0;
        ulong borrow0 = (a0 < b0) ? 1UL : 0UL;

        // Word 1
        ulong a1 = a[idx + 1];
        ulong b1 = b[idx + 1];
        ulong d1 = a1 - b1 - borrow0;
        ulong borrow1 = (a1 < b1) ? 1UL : ((a1 == b1) ? borrow0 : 0UL);

        // Word 2
        ulong a2 = a[idx + 2];
        ulong b2 = b[idx + 2];
        ulong d2 = a2 - b2 - borrow1;
        ulong borrow2 = (a2 < b2) ? 1UL : ((a2 == b2) ? borrow1 : 0UL);

        // Word 3 (most significant); final borrow discarded (result truncated
        // to 256 bits)
        ulong a3 = a[idx + 3];
        ulong b3 = b[idx + 3];
        ulong d3 = a3 - b3 - borrow2;

        diff[idx + 0] = d0;
        diff[idx + 1] = d1;
        diff[idx + 2] = d2;
        diff[idx + 3] = d3;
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

    // Split a BigInteger back into 4 little-endian words (assumes non-negative value)
    static void BigIntToWords(BigInteger value, out ulong w0, out ulong w1, out ulong w2,
                             out ulong w3)
    {
        w0 = (ulong)(value & 0xFFFFFFFFFFFFFFFF);
        value >>= 64;
        w1 = (ulong)(value & 0xFFFFFFFFFFFFFFFF);
        value >>= 64;
        w2 = (ulong)(value & 0xFFFFFFFFFFFFFFFF);
        value >>= 64;
        w3 = (ulong)value;
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        // Test data: 8 lanes x 4 words, chosen to exercise borrow propagation
        // and boundary cases.
        // Lane 0: 0 - 0               (no activity)
        // Lane 1: MAX - MAX          (every word borrows; chain lights up fully)
        // Lane 2: 1 - 0             (minimal difference)
        // Lane 3: 0 - 1             (borrow from word 0 cascades)
        // Lane 4: MAX - 1           (word 0 borrows, cascades)
        // Lane 5: 0x8000... - 0x7FFF... (sign-bit boundary, difference is 1)
        // Lane 6: 0xFFFF...FE - 1  (lowest word borrows, propagate)
        // Lane 7: 0xDEADBEEF... - 0x1234... (mixed magnitudes)
        ulong[,] aWords = new ulong[8, 4];
        ulong[,] bWords = new ulong[8, 4];

        // Lane 0: both zero
        aWords[0, 0] = 0x0000000000000000; aWords[0, 1] = 0x0000000000000000;
        aWords[0, 2] = 0x0000000000000000; aWords[0, 3] = 0x0000000000000000;
        bWords[0, 0] = 0x0000000000000000; bWords[0, 1] = 0x0000000000000000;
        bWords[0, 2] = 0x0000000000000000; bWords[0, 3] = 0x0000000000000000;

        // Lane 1: MAX - MAX (every word borrows)
        aWords[1, 0] = ulong.MaxValue; aWords[1, 1] = ulong.MaxValue;
        aWords[1, 2] = ulong.MaxValue; aWords[1, 3] = ulong.MaxValue;
        bWords[1, 0] = ulong.MaxValue; bWords[1, 1] = ulong.MaxValue;
        bWords[1, 2] = ulong.MaxValue; bWords[1, 3] = ulong.MaxValue;

        // Lane 2: 1 - 0
        aWords[2, 0] = 0x0000000000000001; aWords[2, 1] = 0x0000000000000000;
        aWords[2, 2] = 0x0000000000000000; aWords[2, 3] = 0x0000000000000000;
        bWords[2, 0] = 0x0000000000000000; bWords[2, 1] = 0x0000000000000000;
        bWords[2, 2] = 0x0000000000000000; bWords[2, 3] = 0x0000000000000000;

        // Lane 3: 0 - 1 (borrow cascades)
        aWords[3, 0] = 0x0000000000000000; aWords[3, 1] = 0x0000000000000000;
        aWords[3, 2] = 0x0000000000000000; aWords[3, 3] = 0x0000000000000000;
        bWords[3, 0] = 0x0000000000000001; bWords[3, 1] = 0x0000000000000000;
        bWords[3, 2] = 0x0000000000000000; bWords[3, 3] = 0x0000000000000000;

        // Lane 4: MAX - 1
        aWords[4, 0] = ulong.MaxValue; aWords[4, 1] = 0x0000000000000000;
        aWords[4, 2] = 0x0000000000000000; aWords[4, 3] = 0x0000000000000000;
        bWords[4, 0] = 0x0000000000000001; bWords[4, 1] = 0x0000000000000000;
        bWords[4, 2] = 0x0000000000000000; bWords[4, 3] = 0x0000000000000000;

        // Lane 5: 0x8000... - 0x7FFF... (difference is 1)
        aWords[5, 0] = 0x8000000000000000; aWords[5, 1] = 0x0000000000000000;
        aWords[5, 2] = 0x0000000000000000; aWords[5, 3] = 0x0000000000000000;
        bWords[5, 0] = 0x7FFFFFFFFFFFFFFF; bWords[5, 1] = 0x0000000000000000;
        bWords[5, 2] = 0x0000000000000000; bWords[5, 3] = 0x0000000000000000;

        // Lane 6: 0xFFFF...FE - 1
        aWords[6, 0] = 0xFFFFFFFFFFFFFFFE; aWords[6, 1] = 0x0000000000000000;
        aWords[6, 2] = 0x0000000000000000; aWords[6, 3] = 0x0000000000000000;
        bWords[6, 0] = 0x0000000000000001; bWords[6, 1] = 0x0000000000000000;
        bWords[6, 2] = 0x0000000000000000; bWords[6, 3] = 0x0000000000000000;

        // Lane 7: mixed magnitudes
        aWords[7, 0] = 0xDEADBEEFCAFEBABE; aWords[7, 1] = 0x0000000000000000;
        aWords[7, 2] = 0xFFFFFFFFFFFFFFFF; aWords[7, 3] = 0x0000000000000000;
        bWords[7, 0] = 0x1234567890ABCDEFL; bWords[7, 1] = 0xFFFFFFFFFFFFFFFF;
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
        using var diffBuf = stream.Allocate1D<ulong>(32);

        // Launch kernel: 8 lanes, each processing one 256-bit value (4 words)
        stream.Launch((Index1D)8, index =>
            Kernels.Sub256Kernel(index, aBuf.View, bBuf.View, diffBuf.View));
        stream.Synchronize();

        // Download results
        var diffData = diffBuf.GetAsArray1D();

        // Degeneracy gate: reject sweeps whose results are entirely zero. An all-zero
        // result would match an all-zero oracle expectation and certify nothing.
        bool anyNonZero = false;
        foreach (var w in diffData) { if (w != 0) { anyNonZero = true; break; } }
        if (!anyNonZero)
        {
            Console.WriteLine(
                "VERIFICATION: DEGENERATE (all result words zero;" +
                " sweep rejected)");
            Environment.Exit(2);
        }

        // Oracle verification: recompute independently with BigInteger and
        // compare word-for-word
        int mismatches = 0;
        for (int lane = 0; lane < 8; lane++)
        {
            BigInteger aVal = WordsToBigInt(
                aWords[lane, 0], aWords[lane, 1], aWords[lane, 2], aWords[lane, 3]);
            BigInteger bVal = WordsToBigInt(
                bWords[lane, 0], bWords[lane, 1], bWords[lane, 2], bWords[lane, 3]);
            BigInteger expectedDiff = aVal - bVal;

            // Handle negative results (two's complement representation)
            if (expectedDiff.Sign < 0)
            {
                // For negative differences, we expect the two's complement representation
                expectedDiff += BigInteger.Pow(2, 256);
            }

            BigIntToWords(expectedDiff, out ulong ew0, out ulong ew1, out ulong ew2,
                          out ulong ew3);

            int idx = lane * 4;
            if (diffData[idx + 0] != ew0) mismatches++;
            if (diffData[idx + 1] != ew1) mismatches++;
            if (diffData[idx + 2] != ew2) mismatches++;
            if (diffData[idx + 3] != ew3) mismatches++;
        }

        // Print results
        Console.WriteLine("// SubtractionResults");
        for (int lane = 0; lane < 8; lane++)
        {
            int idx = lane * 4;
            Console.WriteLine($"LANE{lane}: " +
                              $"{aFlat[idx]:X16}{aFlat[idx + 1]:X16}" +
                              $"{aFlat[idx + 2]:X16}{aFlat[idx + 3]:X16}" +
                              $" - " +
                              $"{bFlat[idx]:X16}{bFlat[idx + 1]:X16}" +
                              $"{bFlat[idx + 2]:X16}{bFlat[idx + 3]:X16}" +
                              $" = " +
                              $"{diffData[idx]:X16}{diffData[idx + 1]:X16}" +
                              $"{diffData[idx + 2]:X16}{diffData[idx + 3]:X16}");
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
