// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WordAddition.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WideArith WordAddition
// Exercises 256-bit addition via word-level composition (ripple-carry across 4 words).
// Self-verifies against an independent BigInteger oracle; exits non-zero on mismatch.

using System;
using System.Numerics;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    // 256-bit addition: ripple-carry across 4 words (little-endian: word 0 = least
    // significant).
    //
    // Carry-out detection for a word-level adder: given operands x, y and incoming
    // carry cin,
    // the sum is s = (x + y + cin) mod 2^64 and the carry-out is [x + y + cin >= 2^64].
    // Computing t = (x + y) mod 2^64 first, the carry-out equals (t < x) | (s < t):
    //   - (t < x) detects a wrap in x + y  (true iff x + y >= 2^64, since t =
    // x+y-2^64 < x <=> y < 2^64)
    //   - (s < t) detects a wrap in t + cin (true iff t + cin >= 2^64)
    // The OR captures both sources. Note (s < x) | (s < y) is NOT equivalent and
    // fails when
    // x = y = MAX, cin = 1 (s = MAX, both comparisons false, but the true
    // carry-out is 1).
    public static void Add256Kernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> a,
        ArrayView1D<ulong, Stride1D.Dense> b,
        ArrayView1D<ulong, Stride1D.Dense> sum)
    {
        int i = (int)index;
        int idx = i * 4;

        // Word 0 (least significant), no incoming carry
        ulong a0 = a[idx + 0];
        ulong b0 = b[idx + 0];
        ulong t0 = a0 + b0;
        ulong s0 = t0;
        ulong c0 = (t0 < a0) ? 1UL : 0UL;

        // Word 1
        ulong a1 = a[idx + 1];
        ulong b1 = b[idx + 1];
        ulong t1 = a1 + b1;
        ulong s1 = t1 + c0;
        ulong c1 = (t1 < a1) ? 1UL : ((s1 < t1) ? 1UL : 0UL);

        // Word 2
        ulong a2 = a[idx + 2];
        ulong b2 = b[idx + 2];
        ulong t2 = a2 + b2;
        ulong s2 = t2 + c1;
        ulong c2 = (t2 < a2) ? 1UL : ((s2 < t2) ? 1UL : 0UL);

        // Word 3 (most significant); final carry discarded (result truncated to 256 bits)
        ulong a3 = a[idx + 3];
        ulong b3 = b[idx + 3];
        ulong t3 = a3 + b3;
        ulong s3 = t3 + c2;

        sum[idx + 0] = s0;
        sum[idx + 1] = s1;
        sum[idx + 2] = s2;
        sum[idx + 3] = s3;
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

    // Split a BigInteger back into 4 little-endian words (truncating to 256 bits)
    static void BigIntToWords(BigInteger value, out ulong w0, out ulong w1, out ulong w2,
                             out ulong w3)
    {
        // Mask to 256 bits (discard any overflow beyond 256 bits)
        value &= (BigInteger.One << 256) - 1;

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

        // Test data: 8 lanes x 4 words, chosen to exercise carry propagation
        // and boundary cases.
        // Lane 0: 0 + 0               (no activity)
        // Lane 1: MAX + MAX          (every word wraps; carry chain lights up fully)
        // Lane 2: 1 + 0             (minimal increment)
        // Lane 3: 0 + 1             (minimal decrement partner)
        // Lane 4: MAX + 1           (word 0 wraps to 0, cascades)
        // Lane 5: 0x8000... + 0x7FFF... (sign-bit boundary, sums to all-ones)
        // Lane 6: 0xFFFF...FE + 1  (lowest word wraps, propagate)
        // Lane 7: 0xDEADBEEF... + 0x1234... (mixed magnitudes)
        ulong[,] aWords = new ulong[8, 4];
        ulong[,] bWords = new ulong[8, 4];

        aWords[0, 0] = 0x0000000000000000; aWords[0, 1] = 0x0000000000000000;
        aWords[0, 2] = 0x0000000000000000; aWords[0, 3] = 0x0000000000000000;
        bWords[0, 0] = 0x0000000000000000; bWords[0, 1] = 0x0000000000000000;
        bWords[0, 2] = 0x0000000000000000; bWords[0, 3] = 0x0000000000000000;

        aWords[1, 0] = ulong.MaxValue; aWords[1, 1] = ulong.MaxValue;
        aWords[1, 2] = ulong.MaxValue; aWords[1, 3] = ulong.MaxValue;
        bWords[1, 0] = ulong.MaxValue; bWords[1, 1] = ulong.MaxValue;
        bWords[1, 2] = ulong.MaxValue; bWords[1, 3] = ulong.MaxValue;

        aWords[2, 0] = 0x0000000000000001; aWords[2, 1] = 0x0000000000000000;
        aWords[2, 2] = 0x0000000000000000; aWords[2, 3] = 0x0000000000000000;
        bWords[2, 0] = 0x0000000000000000; bWords[2, 1] = 0x0000000000000000;
        bWords[2, 2] = 0x0000000000000000; bWords[2, 3] = 0x0000000000000000;

        aWords[3, 0] = 0x0000000000000000; aWords[3, 1] = 0x0000000000000000;
        aWords[3, 2] = 0x0000000000000000; aWords[3, 3] = 0x0000000000000000;
        bWords[3, 0] = 0x0000000000000001; bWords[3, 1] = 0x0000000000000000;
        bWords[3, 2] = 0x0000000000000000; bWords[3, 3] = 0x0000000000000000;

        aWords[4, 0] = ulong.MaxValue; aWords[4, 1] = 0x0000000000000000;
        aWords[4, 2] = 0x0000000000000000; aWords[4, 3] = 0x0000000000000000;
        bWords[4, 0] = 0x0000000000000001; bWords[4, 1] = 0x0000000000000000;
        bWords[4, 2] = 0x0000000000000000; bWords[4, 3] = 0x0000000000000000;

        aWords[5, 0] = 0x8000000000000000; aWords[5, 1] = 0x0000000000000000;
        aWords[5, 2] = 0x0000000000000000; aWords[5, 3] = 0x0000000000000000;
        bWords[5, 0] = 0x7FFFFFFFFFFFFFFF; bWords[5, 1] = 0x0000000000000000;
        bWords[5, 2] = 0x0000000000000000; bWords[5, 3] = 0x0000000000000000;

        aWords[6, 0] = 0xFFFFFFFFFFFFFFFE; aWords[6, 1] = 0x0000000000000000;
        aWords[6, 2] = 0x0000000000000000; aWords[6, 3] = 0x0000000000000000;
        bWords[6, 0] = 0x0000000000000001; bWords[6, 1] = 0x0000000000000000;
        bWords[6, 2] = 0x0000000000000000; bWords[6, 3] = 0x0000000000000000;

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
        using var sumBuf = stream.Allocate1D<ulong>(32);

        // Launch kernel: 8 lanes, each processing one 256-bit value (4 words)
        stream.Launch((Index1D)8, index =>
            Kernels.Add256Kernel(index, aBuf.View, bBuf.View, sumBuf.View));
        stream.Synchronize();

        // Download results
        var sumData = sumBuf.GetAsArray1D();

        // Degeneracy gate: reject sweeps whose results are entirely zero. An all-zero
        // result would match an all-zero oracle expectation and certify nothing.
        bool anyNonZero = false;
        foreach (var w in sumData) { if (w != 0) { anyNonZero = true; break; } }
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
            BigInteger expectedSum = aVal + bVal;

            BigIntToWords(expectedSum, out ulong ew0, out ulong ew1, out ulong ew2,
                          out ulong ew3);

            int idx = lane * 4;
            if (sumData[idx + 0] != ew0) mismatches++;
            if (sumData[idx + 1] != ew1) mismatches++;
            if (sumData[idx + 2] != ew2) mismatches++;
            if (sumData[idx + 3] != ew3) mismatches++;
        }

        // Print results
        Console.WriteLine("// AdditionResults");
        for (int lane = 0; lane < 8; lane++)
        {
            int idx = lane * 4;
            Console.WriteLine($"LANE{lane}: " +
                              $"{aFlat[idx]:X16}{aFlat[idx + 1]:X16}" +
                              $"{aFlat[idx + 2]:X16}{aFlat[idx + 3]:X16}" +
                              $" + " +
                              $"{bFlat[idx]:X16}{bFlat[idx + 1]:X16}" +
                              $"{bFlat[idx + 2]:X16}{bFlat[idx + 3]:X16}" +
                              $" = " +
                              $"{sumData[idx]:X16}{sumData[idx + 1]:X16}" +
                              $"{sumData[idx + 2]:X16}{sumData[idx + 3]:X16}");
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
