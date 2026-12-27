// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InterlockedDecrementIncrementLong.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: InterlockedCas / InterlockedDecrementIncrementLong
// Verifies that System.Threading.Interlocked.Decrement and Interlocked.Increment
// honour the CLR contract for the 64-bit specialization: each call atomically
// adjusts the location and RETURNS THE UPDATED (NEW) VALUE. Every lane owns
// its own slot and the adjustments within a lane are strictly sequenced, so
// the program is fully deterministic without any inter-lane synchronization.
// Seed: long slots = 1000. Sequence per lane:
//   Decrement -> 999, Decrement -> 998, Increment -> 999, Increment -> 1000
// Expected output (four lanes summed):
//   7988  (4 x (999 + 998): the decrement return values)
//   7996  (4 x (999 + 1000): the increment return values)
//   4000  (4 x 1000: the slots restored to their seed)

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void InterlockedDecrementIncrementLongSeedKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> slots)
    {
        slots[index] = 1000;
    }

    public static void InterlockedDecrementIncrementLongKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> slots,
        ArrayView1D<long, Stride1D.Dense> returns)
    {
        // Each call must yield the value AFTER the adjustment.
        long dec1 = System.Threading.Interlocked.Decrement(ref slots[index]);
        long dec2 = System.Threading.Interlocked.Decrement(ref slots[index]);
        long inc1 = System.Threading.Interlocked.Increment(ref slots[index]);
        long inc2 = System.Threading.Interlocked.Increment(ref slots[index]);

        // Pack the decrement and increment halves apart so a swapped
        // old-/new-value semantic cannot cancel out in a flat sum.
        returns[index] = (dec1 + dec2) * 10000 + (inc1 + inc2);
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

        using var slots = stream.Allocate1D<long>(LaneCount);
        using var returns = stream.Allocate1D<long>(LaneCount);

        stream.Launch((Index1D)LaneCount,
            index => Kernels.InterlockedDecrementIncrementLongSeedKernel(
                index, slots.View));
        stream.Synchronize();

        stream.Launch((Index1D)LaneCount,
            index => Kernels.InterlockedDecrementIncrementLongKernel(
                index, slots.View, returns.View));
        stream.Synchronize();

        long decSum = 0;
        long incSum = 0;
        foreach (var ret in returns.GetAsArray1D())
        {
            // Recover the packed halves: the first two calls decremented,
            // the last two incremented.
            decSum += ret / 10000;
            incSum += ret % 10000;
        }

        long slotSum = 0;
        foreach (var v in slots.GetAsArray1D())
            slotSum += v;

        Console.WriteLine(decSum);
        Console.WriteLine(incSum);
        Console.WriteLine(slotSum);
    }
}
