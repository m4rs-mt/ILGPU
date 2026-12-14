// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InterlockedAddUlong.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: InterlockedCas / InterlockedAddUlong
// Verifies that System.Threading.Interlocked.Add honours the CLR contract for
// the unsigned 64-bit specialization: each call atomically adds the delta and
// RETURNS THE UPDATED (NEW) VALUE. Every lane owns its own slot and the
// adjustments within a lane are strictly sequenced, so the program is fully
// deterministic without any inter-lane synchronization.
// Seed: ulong slots = 1000. Sequence per lane:
//   Add(+500ul) -> 1500, Add(+700ul) -> 2200   (positive deltas)
//   Add(ulong.MaxValue) -> 2199, Add(ulong.MaxValue) -> 2198
//     (ulong.MaxValue is congruent to -1 modulo 2^64: the unsigned face of a
//      negative delta, exercised through modular wrap-around)
//   loop 4x Add(+100ul)                        (cumulative returns 2298 .. 2598)
// Expected output (four lanes summed):
//   14800  (4 x (1500 + 2200): the positive-add return values)
//   17588  (4 x (2199 + 2198): the wrap-around-add return values)
//   39168  (4 x (2298 + 2398 + 2498 + 2598): the loop's cumulative returns)
//   10392  (4 x 2598: the slots left by the loop)

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void InterlockedAddUlongSeedKernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> slots)
    {
        slots[index] = 1000;
    }

    public static void InterlockedAddUlongKernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> slots,
        ArrayView1D<ulong, Stride1D.Dense> posReturns,
        ArrayView1D<ulong, Stride1D.Dense> wrapReturns,
        ArrayView1D<ulong, Stride1D.Dense> loopReturns)
    {
        // Each call must yield the value AFTER the addition.
        ulong p1 = System.Threading.Interlocked.Add(ref slots[index], 500ul);
        ulong p2 = System.Threading.Interlocked.Add(ref slots[index], 700ul);
        posReturns[index] = p1 + p2;

        // ulong.MaxValue acts as -1 modulo 2^64: the modular-wrap analogue of
        // a negative delta on the unsigned specializations.
        ulong w1 = System.Threading.Interlocked.Add(
            ref slots[index], ulong.MaxValue);
        ulong w2 = System.Threading.Interlocked.Add(
            ref slots[index], ulong.MaxValue);
        wrapReturns[index] = w1 + w2;

        // Accumulating loop: each iteration must observe the prior one.
        ulong loopAcc = 0;
        for (int i = 0; i < 4; ++i)
            loopAcc += System.Threading.Interlocked.Add(
                ref slots[index], 100ul);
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

        using var slots = stream.Allocate1D<ulong>(LaneCount);
        using var posReturns = stream.Allocate1D<ulong>(LaneCount);
        using var wrapReturns = stream.Allocate1D<ulong>(LaneCount);
        using var loopReturns = stream.Allocate1D<ulong>(LaneCount);

        stream.Launch((Index1D)LaneCount,
            index => Kernels.InterlockedAddUlongSeedKernel(index, slots.View));
        stream.Synchronize();

        stream.Launch((Index1D)LaneCount,
            index => Kernels.InterlockedAddUlongKernel(
                index, slots.View, posReturns.View, wrapReturns.View,
                loopReturns.View));
        stream.Synchronize();

        ulong posSum = 0;
        foreach (var r in posReturns.GetAsArray1D())
            posSum += r;

        ulong wrapSum = 0;
        foreach (var r in wrapReturns.GetAsArray1D())
            wrapSum += r;

        ulong loopSum = 0;
        foreach (var r in loopReturns.GetAsArray1D())
            loopSum += r;

        ulong slotSum = 0;
        foreach (var v in slots.GetAsArray1D())
            slotSum += v;

        Console.WriteLine(posSum);
        Console.WriteLine(wrapSum);
        Console.WriteLine(loopSum);
        Console.WriteLine(slotSum);
    }
}