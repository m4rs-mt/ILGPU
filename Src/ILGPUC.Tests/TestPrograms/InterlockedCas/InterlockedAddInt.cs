// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InterlockedAddInt.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: InterlockedCas / InterlockedAddInt
// Verifies that System.Threading.Interlocked.Add honours the CLR contract:
// each call atomically adds the delta and RETURNS THE UPDATED (NEW) VALUE.
// Every lane owns its own slot and the adjustments within a lane are
// strictly sequenced, so the program is fully deterministic without any
// inter-lane synchronization.
// Seed: int slots = 10. Sequence per lane:
//   Add(+5) -> 15, Add(+7) -> 22        (positive deltas)
//   Add(-3) -> 19, Add(-9) -> 10        (negative deltas, seed restored)
//   loop 4x Add(+2)                     (cumulative returns 12, 14, 16, 18)
// Expected output (four lanes summed):
//   148  (4 x (15 + 22): the positive-add return values)
//   116  (4 x (19 + 10): the negative-add return values)
//   240  (4 x (12 + 14 + 16 + 18): the loop's cumulative returns)
//   72   (4 x 18: the slots left by the loop)

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void InterlockedAddIntSeedKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> slots)
    {
        slots[index] = 10;
    }

    public static void InterlockedAddIntKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> slots,
        ArrayView1D<int, Stride1D.Dense> posReturns,
        ArrayView1D<int, Stride1D.Dense> negReturns,
        ArrayView1D<int, Stride1D.Dense> loopReturns)
    {
        // Each call must yield the value AFTER the addition.
        int p1 = System.Threading.Interlocked.Add(ref slots[index], 5);
        int p2 = System.Threading.Interlocked.Add(ref slots[index], 7);
        posReturns[index] = p1 + p2;

        // Negative deltas exercise the signed compensation path.
        int n1 = System.Threading.Interlocked.Add(ref slots[index], -3);
        int n2 = System.Threading.Interlocked.Add(ref slots[index], -9);
        negReturns[index] = n1 + n2;

        // Accumulating loop: each iteration must observe the prior one.
        int loopAcc = 0;
        for (int i = 0; i < 4; ++i)
            loopAcc += System.Threading.Interlocked.Add(ref slots[index], 2);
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

        using var slots = stream.Allocate1D<int>(LaneCount);
        using var posReturns = stream.Allocate1D<int>(LaneCount);
        using var negReturns = stream.Allocate1D<int>(LaneCount);
        using var loopReturns = stream.Allocate1D<int>(LaneCount);

        stream.Launch((Index1D)LaneCount,
            index => Kernels.InterlockedAddIntSeedKernel(index, slots.View));
        stream.Synchronize();

        stream.Launch((Index1D)LaneCount,
            index => Kernels.InterlockedAddIntKernel(
                index, slots.View, posReturns.View, negReturns.View,
                loopReturns.View));
        stream.Synchronize();

        int posSum = 0;
        foreach (var r in posReturns.GetAsArray1D())
            posSum += r;

        int negSum = 0;
        foreach (var r in negReturns.GetAsArray1D())
            negSum += r;

        int loopSum = 0;
        foreach (var r in loopReturns.GetAsArray1D())
            loopSum += r;

        int slotSum = 0;
        foreach (var v in slots.GetAsArray1D())
            slotSum += v;

        Console.WriteLine(posSum);
        Console.WriteLine(negSum);
        Console.WriteLine(loopSum);
        Console.WriteLine(slotSum);
    }
}