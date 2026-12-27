// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InterlockedAddLong.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: InterlockedCas / InterlockedAddLong
// Verifies that System.Threading.Interlocked.Add honours the CLR contract for
// the 64-bit specialization: each call atomically adds the delta and RETURNS
// THE UPDATED (NEW) VALUE. Every lane owns its own slot and the adjustments
// within a lane are strictly sequenced, so the program is fully deterministic
// without any inter-lane synchronization.
// Seed: long slots = 1000. Sequence per lane:
//   Add(+500) -> 1500, Add(+700) -> 2200   (positive deltas)
//   Add(-1) -> 2199, Add(-1) -> 2198       (negative deltas)
//   loop 4x Add(+100)                      (cumulative returns 2298 .. 2598)
// Expected output (four lanes summed):
//   14800  (4 x (1500 + 2200): the positive-add return values)
//   17588  (4 x (2199 + 2198): the negative-add return values)
//   39168  (4 x (2298 + 2398 + 2498 + 2598): the loop's cumulative returns)
//   10392  (4 x 2598: the slots left by the loop)

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void InterlockedAddLongSeedKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> slots)
    {
        slots[index] = 1000;
    }

    public static void InterlockedAddLongKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> slots,
        ArrayView1D<long, Stride1D.Dense> posReturns,
        ArrayView1D<long, Stride1D.Dense> negReturns,
        ArrayView1D<long, Stride1D.Dense> loopReturns)
    {
        // Each call must yield the value AFTER the addition.
        long p1 = System.Threading.Interlocked.Add(ref slots[index], 500);
        long p2 = System.Threading.Interlocked.Add(ref slots[index], 700);
        posReturns[index] = p1 + p2;

        // Negative deltas exercise the signed compensation path.
        long n1 = System.Threading.Interlocked.Add(ref slots[index], -1);
        long n2 = System.Threading.Interlocked.Add(ref slots[index], -1);
        negReturns[index] = n1 + n2;

        // Accumulating loop: each iteration must observe the prior one.
        long loopAcc = 0;
        for (int i = 0; i < 4; ++i)
            loopAcc += System.Threading.Interlocked.Add(ref slots[index], 100);
        loopReturns[index] = loopAcc;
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
        using var posReturns = stream.Allocate1D<long>(LaneCount);
        using var negReturns = stream.Allocate1D<long>(LaneCount);
        using var loopReturns = stream.Allocate1D<long>(LaneCount);

        stream.Launch((Index1D)LaneCount,
            index => Kernels.InterlockedAddLongSeedKernel(index, slots.View));
        stream.Synchronize();

        stream.Launch((Index1D)LaneCount,
            index => Kernels.InterlockedAddLongKernel(
                index, slots.View, posReturns.View, negReturns.View,
                loopReturns.View));
        stream.Synchronize();

        long posSum = 0;
        foreach (var r in posReturns.GetAsArray1D())
            posSum += r;

        long negSum = 0;
        foreach (var r in negReturns.GetAsArray1D())
            negSum += r;

        long loopSum = 0;
        foreach (var r in loopReturns.GetAsArray1D())
            loopSum += r;

        long slotSum = 0;
        foreach (var v in slots.GetAsArray1D())
            slotSum += v;

        Console.WriteLine(posSum);
        Console.WriteLine(negSum);
        Console.WriteLine(loopSum);
        Console.WriteLine(slotSum);
    }
}