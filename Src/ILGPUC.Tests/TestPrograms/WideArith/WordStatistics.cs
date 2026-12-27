// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WordStatistics.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WideArith WordStatistics
// Exercises statistical operations (population count, leading zeros, trailing zeros)
// on 256-bit values.
// Self-verifies against host-side computation; exits non-zero on mismatch.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    // 256-bit population count: count total number of set bits
    //
    // Branch-free SWAR reduction. Each stage folds the upper half of every bit
    // field onto its
    // lower half, so a running total never escapes the field holding it. Stages
    // 1-3 run on the
    // four words separately and leave a per-byte tally of at most 8; the four
    // tallies are then
    // added together, which cannot carry between bytes, and stages 4-6 fold the
    // merged bytes into
    // a single 64-bit total.
    public static void PopulationCountKernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> a,
        ArrayView1D<ulong, Stride1D.Dense> result)
    {
        int i = (int)index;
        int idx = i * 4;

        ulong x0 = a[idx + 0];
        ulong x1 = a[idx + 1];
        ulong x2 = a[idx + 2];
        ulong x3 = a[idx + 3];

        // Pair up bits, then nibbles, then bytes.
        x0 = (x0 & 0x5555555555555555UL) + ((x0 >> 1) & 0x5555555555555555UL);
        x1 = (x1 & 0x5555555555555555UL) + ((x1 >> 1) & 0x5555555555555555UL);
        x2 = (x2 & 0x5555555555555555UL) + ((x2 >> 1) & 0x5555555555555555UL);
        x3 = (x3 & 0x5555555555555555UL) + ((x3 >> 1) & 0x5555555555555555UL);

        x0 = (x0 & 0x3333333333333333UL) + ((x0 >> 2) & 0x3333333333333333UL);
        x1 = (x1 & 0x3333333333333333UL) + ((x1 >> 2) & 0x3333333333333333UL);
        x2 = (x2 & 0x3333333333333333UL) + ((x2 >> 2) & 0x3333333333333333UL);
        x3 = (x3 & 0x3333333333333333UL) + ((x3 >> 2) & 0x3333333333333333UL);

        x0 = (x0 & 0x0F0F0F0F0F0F0F0FUL) + ((x0 >> 4) & 0x0F0F0F0F0F0F0F0FUL);
        x1 = (x1 & 0x0F0F0F0F0F0F0F0FUL) + ((x1 >> 4) & 0x0F0F0F0F0F0F0F0FUL);
        x2 = (x2 & 0x0F0F0F0F0F0F0F0FUL) + ((x2 >> 4) & 0x0F0F0F0F0F0F0F0FUL);
        x3 = (x3 & 0x0F0F0F0F0F0F0F0FUL) + ((x3 >> 4) & 0x0F0F0F0F0F0F0F0FUL);

        // Merge the four per-word tallies, then fold the result down to a single count.
        ulong count = x0 + x1 + x2 + x3;

        count = (count & 0x00FF00FF00FF00FFUL) + ((count >> 8) & 0x00FF00FF00FF00FFUL);
        count = (count & 0x0000FFFF0000FFFFUL) + ((count >> 16) & 0x0000FFFF0000FFFFUL);
        count = (count & 0x00000000FFFFFFFFUL) + ((count >> 32) & 0x00000000FFFFFFFFUL);

        // Store the total count in the first word (result is a single 64-bit value)
        result[idx + 0] = count;
        result[idx + 1] = 0;
        result[idx + 2] = 0;
        result[idx + 3] = 0;
    }

    // 256-bit leading zero count: count leading zeros before first set bit
    //
    // Words are weighed from the most significant downwards. Each fully-zero word
    // contributes 64,
    // so the highest non-zero word fixes the scale and the position of its most
    // significant set
    // bit finishes the count. An all-zero value has no set bit at all, and
    // saturates at 256.
    //
    // The bit position is located by successive halving: at every step the upper
    // half of the
    // window is tested, and the window slides down by half its width whenever that
    // half is empty.
    // Writing the six halvings out removes the scan loop and its early exit entirely.
    public static void LeadingZeroCountKernel(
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

        // Bits contributed by the fully-zero words sitting below the highest
        // non-zero word.
        int scale = (w3 != 0) ? 192 : ((w2 != 0) ? 128 : ((w1 != 0) ? 64 : 0));

        // Walk the window down towards the most significant set bit, six halvings wide.
        ulong hi = (w3 != 0) ? w3 : ((w2 != 0) ? w2 : ((w1 != 0) ? w1 : w0));

        int pos = ((hi >> 32) != 0) ? 32 : 0;
        hi = ((hi >> 32) != 0) ? (hi >> 32) : hi;

        pos = pos + (((hi >> 16) != 0) ? 16 : 0);
        hi = ((hi >> 16) != 0) ? (hi >> 16) : hi;

        pos = pos + (((hi >> 8) != 0) ? 8 : 0);
        hi = ((hi >> 8) != 0) ? (hi >> 8) : hi;

        pos = pos + (((hi >> 4) != 0) ? 4 : 0);
        hi = ((hi >> 4) != 0) ? (hi >> 4) : hi;

        pos = pos + (((hi >> 2) != 0) ? 2 : 0);
        hi = ((hi >> 2) != 0) ? (hi >> 2) : hi;

        pos = pos + (((hi >> 1) != 0) ? 1 : 0);

        // Any set bit lies somewhere in the value, so subtract its position
        // from the last index.
        int lead = (w0 | w1 | w2 | w3) != 0 ? (255 - (scale + pos)) : 256;

        // Store the total count in the first word
        result[idx + 0] = (ulong)lead;
        result[idx + 1] = 0;
        result[idx + 2] = 0;
        result[idx + 3] = 0;
    }

    // 256-bit trailing zero count: count trailing zeros after last set bit
    //
    // Words are weighed from the least significant upwards. Each fully-zero word
    // contributes 64,
    // so the lowest non-zero word fixes the scale and the position of its least
    // significant set
    // bit finishes the count. An all-zero value has no set bit at all, and
    // saturates at 256.
    //
    // The bit position is located by successive halving: at every step the lower
    // half of the
    // window is tested, and the window slides down by half its width whenever that
    // half is empty.
    // Writing the six halvings out removes the scan loop and its early exit entirely.
    public static void TrailingZeroCountKernel(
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

        // Bits contributed by the fully-zero words sitting below the lowest
        // non-zero word.
        int scale = (w0 != 0) ? 0 : ((w1 != 0) ? 64 : ((w2 != 0) ? 128 : 192));

        // Walk the window up towards the least significant set bit, six halvings wide.
        ulong lo = (w0 != 0) ? w0 : ((w1 != 0) ? w1 : ((w2 != 0) ? w2 : w3));

        int bits = ((lo & 0xFFFFFFFFUL) != 0) ? 0 : 32;
        lo = ((lo & 0xFFFFFFFFUL) != 0) ? lo : (lo >> 32);

        bits = bits + (((lo & 0xFFFFUL) != 0) ? 0 : 16);
        lo = ((lo & 0xFFFFUL) != 0) ? lo : (lo >> 16);

        bits = bits + (((lo & 0xFFUL) != 0) ? 0 : 8);
        lo = ((lo & 0xFFUL) != 0) ? lo : (lo >> 8);

        bits = bits + (((lo & 0xFUL) != 0) ? 0 : 4);
        lo = ((lo & 0xFUL) != 0) ? lo : (lo >> 4);

        bits = bits + (((lo & 0x3UL) != 0) ? 0 : 2);
        lo = ((lo & 0x3UL) != 0) ? lo : (lo >> 2);

        bits = bits + (((lo & 0x1UL) != 0) ? 0 : 1);

        // Any set bit lies somewhere in the value, so add its position to the word scale.
        int trail = (w0 | w1 | w2 | w3) != 0 ? (scale + bits) : 256;

        // Store the total count in the first word
        result[idx + 0] = (ulong)trail;
        result[idx + 1] = 0;
        result[idx + 2] = 0;
        result[idx + 3] = 0;
    }
}

static class Program
{
    // Helper to count set bits in a 64-bit value
    static int PopCount(ulong x)
    {
        int count = 0;
        while (x != 0)
        {
            x &= x - 1;
            count++;
        }
        return count;
    }

    // Helper to count leading zeros in a 256-bit value (stored as 4 words)
    static int LeadZeros(ulong w0, ulong w1, ulong w2, ulong w3)
    {
        // Scan from MSW (w3) down to LSB (w0)
        for (int word = 3; word >= 0; word--)
        {
            ulong val = word switch
            {
                3 => w3,
                2 => w2,
                1 => w1,
                _ => w0
            };

            if (val == 0)
                continue;

            // Found non-zero word, count leading zeros in it
            int bits = 0;
            while ((val & (1UL << 63)) == 0)
            {
                val <<= 1;
                bits++;
            }

            // Add 64 for each fully-zero word below
            return (3 - word) * 64 + bits;
        }

        return 256; // All words zero
    }

    // Helper to count trailing zeros in a 256-bit value (stored as 4 words)
    static int TrailZeros(ulong w0, ulong w1, ulong w2, ulong w3)
    {
        // Scan from LSB (w0) up to MSW (w3)
        for (int word = 0; word < 4; word++)
        {
            ulong val = word switch
            {
                0 => w0,
                1 => w1,
                2 => w2,
                _ => w3
            };

            if (val == 0)
                continue;

            // Found non-zero word, count trailing zeros in it
            int bits = 0;
            while ((val & 1UL) == 0)
            {
                val >>= 1;
                bits++;
            }

            // Add 64 for each fully-zero word below
            return word * 64 + bits;
        }

        return 256; // All words zero
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        // Test data: 8 lanes x 4 words, chosen to exercise statistic edge cases.
        // Lane 0:
        // 0x0000000000000000_0000000000000000_0000000000000000_0000000000000000
        // (zero)
        // Lane 1:
        // 0xFFFFFFFFFFFFFFFF_FFFFFFFFFFFFFFFF_FFFFFFFFFFFFFFFF_FFFFFFFFFFFFFFFF
        // (all bits set)
        // Lane 2:
        // 0x0000000000000001_0000000000000000_0000000000000000_0000000000000000
        // (single bit at pos 0)
        // Lane 3:
        // 0x8000000000000000_0000000000000000_0000000000000000_0000000000000000
        // (single bit at pos 255)
        // Lane 4:
        // 0x0000000000000000_0000000000000001_0000000000000000_0000000000000000
        // (single bit at pos 64)
        // Lane 5:
        // 0xAAAAAAAAAAAAAAA_AAAAAAAAAAAAAAAA_AAAAAAAAAAAAAAAA_AAAAAAAAAAAAAAAA
        // (alternating 1010)
        // Lane 6:
        // 0x555555555555555_5555555555555555_5555555555555555_5555555555555555
        // (alternating 0101)
        // Lane 7:
        // 0xFEFF_FEFF_FEFF_FEFF_FEFF_FEFF_FEFF_FEFF_FEFF_FEFF_FEFF_FEFF_FEFF_FEFF
        // (sparse pattern)
        ulong[,] aWords = new ulong[8, 4];

        // Lane 0: zero
        aWords[0, 0] = 0x0000000000000000; aWords[0, 1] = 0x0000000000000000;
        aWords[0, 2] = 0x0000000000000000; aWords[0, 3] = 0x0000000000000000;

        // Lane 1: all bits set
        aWords[1, 0] = ulong.MaxValue; aWords[1, 1] = ulong.MaxValue;
        aWords[1, 2] = ulong.MaxValue; aWords[1, 3] = ulong.MaxValue;

        // Lane 2: single bit at position 0 (LSB of word 0)
        aWords[2, 0] = 0x0000000000000001; aWords[2, 1] = 0x0000000000000000;
        aWords[2, 2] = 0x0000000000000000; aWords[2, 3] = 0x0000000000000000;

        // Lane 3: single bit at position 255 (MSB of word 3)
        aWords[3, 0] = 0x0000000000000000; aWords[3, 1] = 0x0000000000000000;
        aWords[3, 2] = 0x0000000000000000; aWords[3, 3] = 0x8000000000000000;

        // Lane 4: single bit at position 64 (bit 0 of word 1)
        aWords[4, 0] = 0x0000000000000000; aWords[4, 1] = 0x0000000000000001;
        aWords[4, 2] = 0x0000000000000000; aWords[4, 3] = 0x0000000000000000;

        // Lane 5: alternating 1010... pattern
        aWords[5, 0] = 0xAAAAAAAAAAAAAAAA; aWords[5, 1] = 0xAAAAAAAAAAAAAAAA;
        aWords[5, 2] = 0xAAAAAAAAAAAAAAAA; aWords[5, 3] = 0xAAAAAAAAAAAAAAAA;

        // Lane 6: alternating 0101... pattern
        aWords[6, 0] = 0x5555555555555555; aWords[6, 1] = 0x5555555555555555;
        aWords[6, 2] = 0x5555555555555555; aWords[6, 3] = 0x5555555555555555;

        // Lane 7: sparse byte pattern
        aWords[7, 0] = 0xFEFF_FEFF_FEFF_FEFF; aWords[7, 1] = 0xFEFF_FEFF_FEFF_FEFF;
        aWords[7, 2] = 0xFEFF_FEFF_FEFF_FEFF; aWords[7, 3] = 0xFEFF_FEFF_FEFF_FEFF;

        // Flatten to 1D arrays for ILGPU (lane-major: lane i occupies words [4i, 4i+4))
        ulong[] aFlat = new ulong[32];
        for (int lane = 0; lane < 8; lane++)
        {
            aFlat[lane * 4 + 0] = aWords[lane, 0];
            aFlat[lane * 4 + 1] = aWords[lane, 1];
            aFlat[lane * 4 + 2] = aWords[lane, 2];
            aFlat[lane * 4 + 3] = aWords[lane, 3];
        }

        // Upload to device
        using var aBuf = stream.Allocate1D(aFlat);
        using var popcntBuf = stream.Allocate1D<ulong>(32);
        using var lzBuf = stream.Allocate1D<ulong>(32);
        using var tzBuf = stream.Allocate1D<ulong>(32);

        // Launch kernels: 8 lanes, each processing one 256-bit value (4 words)
        stream.Launch((Index1D)8, index =>
            Kernels.PopulationCountKernel(index, aBuf.View, popcntBuf.View));
        stream.Launch((Index1D)8, index =>
            Kernels.LeadingZeroCountKernel(index, aBuf.View, lzBuf.View));
        stream.Launch((Index1D)8, index =>
            Kernels.TrailingZeroCountKernel(index, aBuf.View, tzBuf.View));
        stream.Synchronize();

        // Download results
        var popcntData = popcntBuf.GetAsArray1D();
        var lzData = lzBuf.GetAsArray1D();
        var tzData = tzBuf.GetAsArray1D();

        // Degeneracy gate: reject sweeps whose results are entirely zero. An all-zero
        // result would match an all-zero oracle expectation and certify nothing.
        bool anyNonZero = false;
        foreach (var w in popcntData) { if (w != 0) { anyNonZero = true; break; } }
        foreach (var w in lzData) { if (w != 0) { anyNonZero = true; break; } }
        foreach (var w in tzData) { if (w != 0) { anyNonZero = true; break; } }
        if (!anyNonZero)
        {
            Console.WriteLine(
                "VERIFICATION: DEGENERATE (all result words zero;" +
                " sweep rejected)");
            Environment.Exit(2);
        }

        // Host-side verification: recompute independently and compare
        int mismatches = 0;
        for (int lane = 0; lane < 8; lane++)
        {
            int idx = lane * 4;

            // Population count
            int expectedPop = PopCount(aWords[lane, 0]) + PopCount(aWords[lane, 1]) +
                             PopCount(aWords[lane, 2]) + PopCount(aWords[lane, 3]);
            if (popcntData[idx + 0] != (ulong)expectedPop) mismatches++;

            // Leading zeros
            int expectedLead = LeadZeros(
                aWords[lane, 0], aWords[lane, 1], aWords[lane, 2], aWords[lane, 3]);
            if (lzData[idx + 0] != (ulong)expectedLead) mismatches++;

            // Trailing zeros
            int expectedTrail = TrailZeros(
                aWords[lane, 0], aWords[lane, 1], aWords[lane, 2], aWords[lane, 3]);
            if (tzData[idx + 0] != (ulong)expectedTrail) mismatches++;
        }

        // Print results
        Console.WriteLine("// StatisticsResults");
        for (int lane = 0; lane < 8; lane++)
        {
            int idx = lane * 4;
            Console.WriteLine($"LANE{lane}_POP:  {popcntData[idx + 0]:X16}");
            Console.WriteLine($"LANE{lane}_LDZ:  {lzData[idx + 0]:X16}");
            Console.WriteLine($"LANE{lane}_TDZ:  {tzData[idx + 0]:X16}");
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
