// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InterlockedBitwiseInt.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: InterlockedCas / InterlockedBitwiseInt
// Verifies that System.Threading.Interlocked.And and Interlocked.Or honour the
// CLR contract: each call atomically combines the mask and RETURNS THE ORIGINAL
// value in location1 — NOT the post-operation value. Contrast Add, Increment
// and Decrement, whose contracts demand the NEW value.
// Seed: int slots = 12 (0b1100). Sequence per lane:
//   And(0b1010) -> stores 8,  returns the original 12
//   Or (0b0101) -> stores 13, returns the original 8
// Expected output (four lanes summed):
//   80   (4 x (12 + 8): the two ORIGINAL return values)
//   52   (4 x 13: the slots left behind)
// Folding the mask back into the result — the inverse contract — would report
// 21 per lane (8 + 13) instead of 20, so the first line discriminates the two.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void InterlockedBitwiseIntSeedKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> slots)
    {
        slots[index] = 12;
    }

    public static void InterlockedBitwiseIntKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> slots,
        ArrayView1D<int, Stride1D.Dense> returns)
    {
        // Each call must yield the value BEFORE the combination.
        int r1 = System.Threading.Interlocked.And(ref slots[index], 10);
        int r2 = System.Threading.Interlocked.Or(ref slots[index], 5);
        returns[index] = r1 + r2;
    }
}

static class Program
{
    const int LaneCount = 4;

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var slots = stream.Allocate1D<int>(LaneCount);
        using var returns = stream.Allocate1D<int>(LaneCount);

        stream.Launch((Index1D)LaneCount,
            index => Kernels.InterlockedBitwiseIntSeedKernel(index, slots.View));
        stream.Synchronize();

        stream.Launch((Index1D)LaneCount,
            index => Kernels.InterlockedBitwiseIntKernel(
                index, slots.View, returns.View));
        stream.Synchronize();

        int returnSum = 0;
        foreach (var r in returns.GetAsArray1D())
            returnSum += r;

        int slotSum = 0;
        foreach (var v in slots.GetAsArray1D())
            slotSum += v;

        Console.WriteLine(returnSum);
        Console.WriteLine(slotSum);
    }
}
