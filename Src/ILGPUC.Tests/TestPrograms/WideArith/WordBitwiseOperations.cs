// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WordBitwiseOperations.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WideArith WordBitwiseOperations
// Exercises bitwise operations (AND, OR, XOR, NOT) on 256-bit values via word-level
// composition.
// Self-verifies against host-side computation; exits non-zero on mismatch.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    // 256-bit bitwise operations: operate independently on each 64-bit word
    public static void BitwiseAndKernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> a,
        ArrayView1D<ulong, Stride1D.Dense> b,
        ArrayView1D<ulong, Stride1D.Dense> result)
    {
        int i = (int)index;
        int idx = i * 4;

        result[idx + 0] = a[idx + 0] & b[idx + 0];
        result[idx + 1] = a[idx + 1] & b[idx + 1];
        result[idx + 2] = a[idx + 2] & b[idx + 2];
        result[idx + 3] = a[idx + 3] & b[idx + 3];
    }

    public static void BitwiseOrKernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> a,
        ArrayView1D<ulong, Stride1D.Dense> b,
        ArrayView1D<ulong, Stride1D.Dense> result)
    {
        int i = (int)index;
        int idx = i * 4;

        result[idx + 0] = a[idx + 0] | b[idx + 0];
        result[idx + 1] = a[idx + 1] | b[idx + 1];
        result[idx + 2] = a[idx + 2] | b[idx + 2];
        result[idx + 3] = a[idx + 3] | b[idx + 3];
    }

    public static void BitwiseXorKernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> a,
        ArrayView1D<ulong, Stride1D.Dense> b,
        ArrayView1D<ulong, Stride1D.Dense> result)
    {
        int i = (int)index;
        int idx = i * 4;

        result[idx + 0] = a[idx + 0] ^ b[idx + 0];
        result[idx + 1] = a[idx + 1] ^ b[idx + 1];
        result[idx + 2] = a[idx + 2] ^ b[idx + 2];
        result[idx + 3] = a[idx + 3] ^ b[idx + 3];
    }

    public static void BitwiseNotKernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> a,
        ArrayView1D<ulong, Stride1D.Dense> result)
    {
        int i = (int)index;
        int idx = i * 4;

        result[idx + 0] = ~a[idx + 0];
        result[idx + 1] = ~a[idx + 1];
        result[idx + 2] = ~a[idx + 2];
        result[idx + 3] = ~a[idx + 3];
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

        // Test data: 8 lanes x 4 words, chosen to exercise bitwise edge cases.
        // Lane 0: 0 OP 0               (identity)
        // Lane 1: MAX OP MAX          (all bits set)
        // Lane 2: 0 OP MAX          (disjoint bits)
        // Lane 3: MAX OP 0          (disjoint bits, commutative)
        // Lane 4: alternating 1010... pattern
        // Lane 5: alternating 0101... pattern
        // Lane 6: single bit set (bit 0)
        // Lane 7: single bit set (bit 63)
        ulong[,] aWords = new ulong[8, 4];
        ulong[,] bWords = new ulong[8, 4];

        // Lane 0: both zero
        aWords[0, 0] = 0x0000000000000000; aWords[0, 1] = 0x0000000000000000;
        aWords[0, 2] = 0x0000000000000000; aWords[0, 3] = 0x0000000000000000;
        bWords[0, 0] = 0x0000000000000000; bWords[0, 1] = 0x0000000000000000;
        bWords[0, 2] = 0x0000000000000000; bWords[0, 3] = 0x0000000000000000;

        // Lane 1: MAX (all bits set)
        aWords[1, 0] = ulong.MaxValue; aWords[1, 1] = ulong.MaxValue;
        aWords[1, 2] = ulong.MaxValue; aWords[1, 3] = ulong.MaxValue;
        bWords[1, 0] = ulong.MaxValue; bWords[1, 1] = ulong.MaxValue;
        bWords[1, 2] = ulong.MaxValue; bWords[1, 3] = ulong.MaxValue;

        // Lane 2: 0 vs MAX
        aWords[2, 0] = 0x0000000000000000; aWords[2, 1] = 0x0000000000000000;
        aWords[2, 2] = 0x0000000000000000; aWords[2, 3] = 0x0000000000000000;
        bWords[2, 0] = ulong.MaxValue; bWords[2, 1] = ulong.MaxValue;
        bWords[2, 2] = ulong.MaxValue; bWords[2, 3] = ulong.MaxValue;

        // Lane 3: MAX vs 0
        aWords[3, 0] = ulong.MaxValue; aWords[3, 1] = ulong.MaxValue;
        aWords[3, 2] = ulong.MaxValue; aWords[3, 3] = ulong.MaxValue;
        bWords[3, 0] = 0x0000000000000000; bWords[3, 1] = 0x0000000000000000;
        bWords[3, 2] = 0x0000000000000000; bWords[3, 3] = 0x0000000000000000;

        // Lane 4: alternating 1010... pattern (odd bits set)
        aWords[4, 0] = 0xAAAAAAAAAAAAAAAA; aWords[4, 1] = 0xAAAAAAAAAAAAAAAA;
        aWords[4, 2] = 0xAAAAAAAAAAAAAAAA; aWords[4, 3] = 0xAAAAAAAAAAAAAAAA;
        bWords[4, 0] = 0x5555555555555555; bWords[4, 1] = 0x5555555555555555;
        bWords[4, 2] = 0x5555555555555555; bWords[4, 3] = 0x5555555555555555;

        // Lane 5: alternating 0101... pattern (even bits set)
        aWords[5, 0] = 0x5555555555555555; aWords[5, 1] = 0x5555555555555555;
        aWords[5, 2] = 0x5555555555555555; aWords[5, 3] = 0x5555555555555555;
        bWords[5, 0] = 0xAAAAAAAAAAAAAAAA; bWords[5, 1] = 0xAAAAAAAAAAAAAAAA;
        bWords[5, 2] = 0xAAAAAAAAAAAAAAAA; bWords[5, 3] = 0xAAAAAAAAAAAAAAAA;

        // Lane 6: single bit set (bit 0)
        aWords[6, 0] = 0x0000000000000001; aWords[6, 1] = 0x0000000000000000;
        aWords[6, 2] = 0x0000000000000000; aWords[6, 3] = 0x0000000000000000;
        bWords[6, 0] = 0x0000000000000001; bWords[6, 1] = 0x0000000000000000;
        bWords[6, 2] = 0x0000000000000000; bWords[6, 3] = 0x0000000000000000;

        // Lane 7: single bit set (bit 63)
        aWords[7, 0] = 0x8000000000000000; aWords[7, 1] = 0x0000000000000000;
        aWords[7, 2] = 0x0000000000000000; aWords[7, 3] = 0x0000000000000000;
        bWords[7, 0] = 0x8000000000000000; bWords[7, 1] = 0x0000000000000000;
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
        using var andBuf = stream.Allocate1D<ulong>(32);
        using var orBuf = stream.Allocate1D<ulong>(32);
        using var xorBuf = stream.Allocate1D<ulong>(32);
        using var notBuf = stream.Allocate1D<ulong>(32);

        // Launch kernels: 8 lanes, each processing one 256-bit value (4 words)
        stream.Launch((Index1D)8, index =>
            Kernels.BitwiseAndKernel(index, aBuf.View, bBuf.View, andBuf.View));
        stream.Launch((Index1D)8, index =>
            Kernels.BitwiseOrKernel(index, aBuf.View, bBuf.View, orBuf.View));
        stream.Launch((Index1D)8, index =>
            Kernels.BitwiseXorKernel(index, aBuf.View, bBuf.View, xorBuf.View));
        stream.Launch((Index1D)8, index =>
            Kernels.BitwiseNotKernel(index, aBuf.View, notBuf.View));
        stream.Synchronize();

        // Download results
        var andData = andBuf.GetAsArray1D();
        var orData = orBuf.GetAsArray1D();
        var xorData = xorBuf.GetAsArray1D();
        var notData = notBuf.GetAsArray1D();

        // Degeneracy gate: reject sweeps whose results are entirely zero. An all-zero
        // result would match an all-zero oracle expectation and certify nothing.
        bool anyNonZero = false;
        foreach (var w in andData) { if (w != 0) { anyNonZero = true; break; } }
        foreach (var w in orData) { if (w != 0) { anyNonZero = true; break; } }
        foreach (var w in xorData) { if (w != 0) { anyNonZero = true; break; } }
        foreach (var w in notData) { if (w != 0) { anyNonZero = true; break; } }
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

            // AND verification
            ulong expectedAnd0 = aWords[lane, 0] & bWords[lane, 0];
            ulong expectedAnd1 = aWords[lane, 1] & bWords[lane, 1];
            ulong expectedAnd2 = aWords[lane, 2] & bWords[lane, 2];
            ulong expectedAnd3 = aWords[lane, 3] & bWords[lane, 3];
            if (andData[idx + 0] != expectedAnd0) mismatches++;
            if (andData[idx + 1] != expectedAnd1) mismatches++;
            if (andData[idx + 2] != expectedAnd2) mismatches++;
            if (andData[idx + 3] != expectedAnd3) mismatches++;

            // OR verification
            ulong expectedOr0 = aWords[lane, 0] | bWords[lane, 0];
            ulong expectedOr1 = aWords[lane, 1] | bWords[lane, 1];
            ulong expectedOr2 = aWords[lane, 2] | bWords[lane, 2];
            ulong expectedOr3 = aWords[lane, 3] | bWords[lane, 3];
            if (orData[idx + 0] != expectedOr0) mismatches++;
            if (orData[idx + 1] != expectedOr1) mismatches++;
            if (orData[idx + 2] != expectedOr2) mismatches++;
            if (orData[idx + 3] != expectedOr3) mismatches++;

            // XOR verification
            ulong expectedXor0 = aWords[lane, 0] ^ bWords[lane, 0];
            ulong expectedXor1 = aWords[lane, 1] ^ bWords[lane, 1];
            ulong expectedXor2 = aWords[lane, 2] ^ bWords[lane, 2];
            ulong expectedXor3 = aWords[lane, 3] ^ bWords[lane, 3];
            if (xorData[idx + 0] != expectedXor0) mismatches++;
            if (xorData[idx + 1] != expectedXor1) mismatches++;
            if (xorData[idx + 2] != expectedXor2) mismatches++;
            if (xorData[idx + 3] != expectedXor3) mismatches++;

            // NOT verification (only on a)
            ulong expectedNot0 = ~aWords[lane, 0];
            ulong expectedNot1 = ~aWords[lane, 1];
            ulong expectedNot2 = ~aWords[lane, 2];
            ulong expectedNot3 = ~aWords[lane, 3];
            if (notData[idx + 0] != expectedNot0) mismatches++;
            if (notData[idx + 1] != expectedNot1) mismatches++;
            if (notData[idx + 2] != expectedNot2) mismatches++;
            if (notData[idx + 3] != expectedNot3) mismatches++;
        }

        // Print results
        Console.WriteLine("// BitwiseResults");
        for (int lane = 0; lane < 8; lane++)
        {
            int idx = lane * 4;
            Console.WriteLine($"LANE{lane}_AND: " +
                              $"{andData[idx]:X16}{andData[idx + 1]:X16}" +
                              $"{andData[idx + 2]:X16}{andData[idx + 3]:X16}");
            Console.WriteLine($"LANE{lane}_OR:  " +
                              $"{orData[idx]:X16}{orData[idx + 1]:X16}" +
                              $"{orData[idx + 2]:X16}{orData[idx + 3]:X16}");
            Console.WriteLine($"LANE{lane}_XOR: " +
                              $"{xorData[idx]:X16}{xorData[idx + 1]:X16}" +
                              $"{xorData[idx + 2]:X16}{xorData[idx + 3]:X16}");
            Console.WriteLine($"LANE{lane}_NOT: " +
                              $"{notData[idx]:X16}{notData[idx + 1]:X16}" +
                              $"{notData[idx + 2]:X16}{notData[idx + 3]:X16}");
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
