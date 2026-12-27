// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InterlockedDecrementIncrementInt.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: InterlockedCas / InterlockedDecrementIncrementInt
// Verifies that System.Threading.Interlocked.Decrement and Interlocked.Increment
// honour the CLR contract: each call atomically adjusts the location and
// RETURNS THE UPDATED (NEW) VALUE. Every lane owns its own slot and the
// adjustments within a lane are strictly sequenced, so the program is fully
// deterministic without any inter-lane synchronization.
// Seed: int slots = 10. Sequence per lane:
//   Decrement -> 9, Decrement -> 8, Increment -> 9, Increment -> 10
// Expected output (four lanes summed):
//   68  (4 x (9 + 8): the decrement return values)
//   76  (4 x (9 + 10): the increment return values)
//   40  (4 x 10: the slots restored to their seed)

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void InterlockedDecrementIncrementIntSeedKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> slots)
    {
        slots[index] = 10;
    }

    public static void InterlockedDecrementIncrementIntKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> slots,
        ArrayView1D<int, Stride1D.Dense> returns)
    {
        // Each call must yield the value AFTER the adjustment.
        int dec1 = System.Threading.Interlocked.Decrement(ref slots[index]);
        int dec2 = System.Threading.Interlocked.Decrement(ref slots[index]);
        int inc1 = System.Threading.Interlocked.Increment(ref slots[index]);
        int inc2 = System.Threading.Interlocked.Increment(ref slots[index]);

        // Pack the decrement and increment halves apart so a swapped
        // old-/new-value semantic cannot cancel out in a flat sum.
        returns[index] = (dec1 + dec2) * 100 + (inc1 + inc2);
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
            index => Kernels.InterlockedDecrementIncrementIntSeedKernel(
                index, slots.View));
        stream.Synchronize();

        stream.Launch((Index1D)LaneCount,
            index => Kernels.InterlockedDecrementIncrementIntKernel(
                index, slots.View, returns.View));
        stream.Synchronize();

        int decSum = 0;
        int incSum = 0;
        foreach (var ret in returns.GetAsArray1D())
        {
            // Recover the packed halves: the first two calls decremented,
            // the last two incremented.
            decSum += ret / 100;
            incSum += ret % 100;
        }

        int slotSum = 0;
        foreach (var v in slots.GetAsArray1D())
            slotSum += v;

        Console.WriteLine(decSum);
        Console.WriteLine(incSum);
        Console.WriteLine(slotSum);
    }
}
