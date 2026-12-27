// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WordShifts.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WideArith WordShifts
// Exercises left and right shift operations on 256-bit values via word-level composition.
// Self-verifies against host-side computation; exits non-zero on mismatch.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    // 256-bit left shift by a variable amount (taken from lane index)
    public static void LeftShiftKernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> a,
        ArrayView1D<ulong, Stride1D.Dense> result)
    {
        int i = (int)index;
        int idx = i * 4;

        // Shift amount varies per lane: i * 9 + 1 gives 1, 10, 19, 28, 37, 46, 55, 64
        int shiftAmount = i * 9 + 1; // Gives 1, 10, 19, 28, 37, 46, 55, 64 for i=0..7
        int wordShift = shiftAmount / 64;
        int bitShift = shiftAmount % 64;

        if (wordShift >= 4)
        {
            // Entire value shifted out
            result[idx + 0] = 0;
            result[idx + 1] = 0;
            result[idx + 2] = 0;
            result[idx + 3] = 0;
        }
        else if (bitShift == 0)
        {
            // Whole-word shift, no partial bit shift
            for (int w = 0; w < 4; w++)
            {
                int srcIdx = w - wordShift;
                result[idx + w] = (srcIdx >= 0) ? a[(i * 4) + srcIdx] : 0;
            }
        }
        else
        {
            // Partial shift: combine bits from adjacent words.
            // The neighbor word is chosen with a ternary (direct selection) rather than a
            // branch-controlled assignment: a comparison driving a local-variable phi is
            // mistranslated by the Metal backend, which silently drops the
            // assigned incoming.
            for (int w = 0; w < 4; w++)
            {
                int srcIdx = w - wordShift;
                ulong cur = (srcIdx >= 0) ? a[(i * 4) + srcIdx] : 0UL;
                ulong prev = (srcIdx - 1 >= 0) ? a[(i * 4) + (srcIdx - 1)] : 0UL;
                result[idx + w] = (cur << bitShift) | (prev >> (64 - bitShift));
            }
        }
    }

    // 256-bit right shift by a variable amount (taken from lane index)
    public static void RightShiftKernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> a,
        ArrayView1D<ulong, Stride1D.Dense> result)
    {
        int i = (int)index;
        int idx = i * 4;

        // Shift amount varies per lane: i * 9 + 1 gives 1, 10, 19, 28, 37, 46, 55, 64
        int shiftAmount = i * 9 + 1;
        int wordShift = shiftAmount / 64;
        int bitShift = shiftAmount % 64;

        if (wordShift >= 4)
        {
            // Entire value shifted out
            result[idx + 0] = 0;
            result[idx + 1] = 0;
            result[idx + 2] = 0;
            result[idx + 3] = 0;
        }
        else if (bitShift == 0)
        {
            // Whole-word shift, no partial bit shift
            for (int w = 0; w < 4; w++)
            {
                int srcIdx = w + wordShift;
                result[idx + w] = (srcIdx < 4) ? a[(i * 4) + srcIdx] : 0;
            }
        }
        else
        {
            // Partial shift: combine bits from adjacent words.
            // The neighbor word is chosen with a ternary (direct selection) rather than a
            // branch-controlled assignment: a comparison driving a local-variable phi is
            // mistranslated by the Metal backend, which silently drops the
            // assigned incoming.
            for (int w = 0; w < 4; w++)
            {
                int srcIdx = w + wordShift;
                ulong cur = (srcIdx < 4) ? a[(i * 4) + srcIdx] : 0UL;
                ulong nxt = (srcIdx + 1 < 4) ? a[(i * 4) + (srcIdx + 1)] : 0UL;
                result[idx + w] = (cur >> bitShift) | (nxt << (64 - bitShift));
            }
        }
    }
}

static class Program
{
    // Helper to reconstruct a 256-bit value from 4 little-endian words
    static System.Numerics.BigInteger WordsToBigInt(
        ulong w0, ulong w1, ulong w2, ulong w3)
    {
        System.Numerics.BigInteger result = 0;
        result = (result << 64) | w3;
        result = (result << 64) | w2;
        result = (result << 64) | w1;
        result = (result << 64) | w0;
        return result;
    }

    // Helper to split a BigInteger back into 4 little-endian words
    static void BigIntToWords(System.Numerics.BigInteger value, out ulong w0,
                             out ulong w1, out ulong w2, out ulong w3)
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

        // Test data: 8 lanes x 4 words, chosen to exercise shift edge cases.
        // Lane 0:
        // 0x0000000000000000_0000000000000000_0000000000000000_0000000000000001
        // (bit 0 set)
        // Lane 1:
        // 0xFFFFFFFFFFFFFFFF_FFFFFFFFFFFFFFFF_FFFFFFFFFFFFFFFF_FFFFFFFFFFFFFFFF
        // (all bits set)
        // Lane 2:
        // 0x0000000000000001_0000000000000000_0000000000000000_0000000000000000
        // (bit 64 set)
        // Lane 3:
        // 0x8000000000000000_0000000000000000_0000000000000000_0000000000000000
        // (bit 191 set)
        // Lane 4:
        // 0xAAAAAAAAAAAAAAA_AAAAAAAAAAAAAAAA_AAAAAAAAAAAAAAAA_AAAAAAAAAAAAAAAA
        // (alternating 1010)
        // Lane 5:
        // 0x555555555555555_5555555555555555_5555555555555555_5555555555555555
        // (alternating 0101)
        // Lane 6: 0x00000000FFFFFFFF_FFFFFFFF_00000000_00000001 (mixed pattern)
        // Lane 7:
        // 0xF0F0F0F0F0F0F0F_F0F0F0F0F0F0F0F0_F0F0F0F0F0F0F0F0_F0F0F0F0F0F0F0F0
        // (nibble pattern)
        ulong[,] aWords = new ulong[8, 4];

        // Lane 0: single bit at position 0
        aWords[0, 0] = 0x0000000000000001; aWords[0, 1] = 0x0000000000000000;
        aWords[0, 2] = 0x0000000000000000; aWords[0, 3] = 0x0000000000000000;

        // Lane 1: all bits set
        aWords[1, 0] = ulong.MaxValue; aWords[1, 1] = ulong.MaxValue;
        aWords[1, 2] = ulong.MaxValue; aWords[1, 3] = ulong.MaxValue;

        // Lane 2: single bit at position 64
        aWords[2, 0] = 0x0000000000000000; aWords[2, 1] = 0x0000000000000001;
        aWords[2, 2] = 0x0000000000000000; aWords[2, 3] = 0x0000000000000000;

        // Lane 3: single bit at position 191
        aWords[3, 0] = 0x0000000000000000; aWords[3, 1] = 0x0000000000000000;
        aWords[3, 2] = 0x0000000000000000; aWords[3, 3] = 0x8000000000000000;

        // Lane 4: alternating 1010... pattern
        aWords[4, 0] = 0xAAAAAAAAAAAAAAAA; aWords[4, 1] = 0xAAAAAAAAAAAAAAAA;
        aWords[4, 2] = 0xAAAAAAAAAAAAAAAA; aWords[4, 3] = 0xAAAAAAAAAAAAAAAA;

        // Lane 5: alternating 0101... pattern
        aWords[5, 0] = 0x5555555555555555; aWords[5, 1] = 0x5555555555555555;
        aWords[5, 2] = 0x5555555555555555; aWords[5, 3] = 0x5555555555555555;

        // Lane 6: mixed pattern
        aWords[6, 0] = 0x0000000000000001; aWords[6, 1] = 0xFFFFFFFFFFFFFFFF;
        aWords[6, 2] = 0x0000000000000000; aWords[6, 3] = 0x0000000000000000;

        // Lane 7: nibble pattern
        aWords[7, 0] = 0xF0F0F0F0F0F0F0F0; aWords[7, 1] = 0xF0F0F0F0F0F0F0F0;
        aWords[7, 2] = 0xF0F0F0F0F0F0F0F0; aWords[7, 3] = 0xF0F0F0F0F0F0F0F0;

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
        using var leftShiftBuf = stream.Allocate1D<ulong>(32);
        using var rightShiftBuf = stream.Allocate1D<ulong>(32);

        // Launch kernels: 8 lanes, each processing one 256-bit value (4 words)
        stream.Launch((Index1D)8, index =>
            Kernels.LeftShiftKernel(index, aBuf.View, leftShiftBuf.View));
        stream.Launch((Index1D)8, index =>
            Kernels.RightShiftKernel(index, aBuf.View, rightShiftBuf.View));
        stream.Synchronize();

        // Download results
        var leftShiftData = leftShiftBuf.GetAsArray1D();
        var rightShiftData = rightShiftBuf.GetAsArray1D();

        // Degeneracy gate: reject sweeps whose results are entirely zero. An all-zero
        // result would match an all-zero oracle expectation and certify nothing.
        bool anyNonZero = false;
        foreach (var w in leftShiftData) { if (w != 0) { anyNonZero = true; break; } }
        foreach (var w in rightShiftData) { if (w != 0) { anyNonZero = true; break; } }
        if (!anyNonZero)
        {
            Console.WriteLine(
                "VERIFICATION: DEGENERATE (all result words zero;" +
                " sweep rejected)");
            Environment.Exit(2);
        }

        // Host-side verification: recompute independently and compare word-for-word
        int mismatches = 0;
        for (int lane = 0; lane < 8; lane++)
        {
            int idx = lane * 4;

            // Compute shift amount (same formula as kernel)
            int shiftAmount = lane * 9 + 1;
            System.Numerics.BigInteger aValue = WordsToBigInt(
                aWords[lane, 0], aWords[lane, 1], aWords[lane, 2], aWords[lane, 3]);

            // Left shift
            System.Numerics.BigInteger expectedLeft = aValue << shiftAmount;
            // Mask to 256 bits
            expectedLeft &= (System.Numerics.BigInteger.One << 256) - 1;

            ulong el0, el1, el2, el3;
            BigIntToWords(expectedLeft, out el0, out el1, out el2, out el3);
            if (leftShiftData[idx + 0] != el0) mismatches++;
            if (leftShiftData[idx + 1] != el1) mismatches++;
            if (leftShiftData[idx + 2] != el2) mismatches++;
            if (leftShiftData[idx + 3] != el3) mismatches++;

            // Right shift
            System.Numerics.BigInteger expectedRight = aValue >> shiftAmount;
            ulong er0, er1, er2, er3;
            BigIntToWords(expectedRight, out er0, out er1, out er2, out er3);
            if (rightShiftData[idx + 0] != er0) mismatches++;
            if (rightShiftData[idx + 1] != er1) mismatches++;
            if (rightShiftData[idx + 2] != er2) mismatches++;
            if (rightShiftData[idx + 3] != er3) mismatches++;
        }

        // Print results
        Console.WriteLine("// ShiftResults");
        for (int lane = 0; lane < 8; lane++)
        {
            int idx = lane * 4;
            Console.WriteLine($"LANE{lane}_LEFT: " +
                              $"{leftShiftData[idx]:X16}{leftShiftData[idx + 1]:X16}" +
                              $"{leftShiftData[idx + 2]:X16}" +
                              $"{leftShiftData[idx + 3]:X16}");
            Console.WriteLine($"LANE{lane}_RIGHT: " +
                              $"{rightShiftData[idx]:X16}{rightShiftData[idx + 1]:X16}" +
                              $"{rightShiftData[idx + 2]:X16}" +
                              $"{rightShiftData[idx + 3]:X16}");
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
