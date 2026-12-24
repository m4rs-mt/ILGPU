// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InterlockedAddUint.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: InterlockedCas / InterlockedAddUint
// Verifies that System.Threading.Interlocked.Add honours the CLR contract for
// the unsigned 32-bit specialization: each call atomically adds the delta and
// RETURNS THE UPDATED (NEW) VALUE. Every lane owns its own slot and the
// adjustments within a lane are strictly sequenced, so the program is fully
// deterministic without any inter-lane synchronization.
// Seed: uint slots = 10. Sequence per lane:
//   Add(+5u) -> 15, Add(+7u) -> 22               (positive deltas)
//   Add(uint.MaxValue) -> 21, Add(uint.MaxValue) -> 20
//     (uint.MaxValue is congruent to -1 modulo 2^32: the unsigned face of a
//      negative delta, exercised through modular wrap-around)
//   loop 4x Add(+2u)                             (cumulative returns 22 .. 28)
// Expected output (four lanes summed):
//   148  (4 x (15 + 22): the positive-add return values)
//   164  (4 x (21 + 20): the wrap-around-add return values)
//   400  (4 x (22 + 24 + 26 + 28): the loop's cumulative returns)
//   112  (4 x 28: the slots left by the loop)

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void InterlockedAddUintSeedKernel(
        Index1D index,
        ArrayView1D<uint, Stride1D.Dense> slots)
    {
        slots[index] = 10;
    }

    public static void InterlockedAddUintKernel(
        Index1D index,
        ArrayView1D<uint, Stride1D.Dense> slots,
        ArrayView1D<uint, Stride1D.Dense> posReturns,
        ArrayView1D<uint, Stride1D.Dense> wrapReturns,
        ArrayView1D<uint, Stride1D.Dense> loopReturns)
    {
        // Each call must yield the value AFTER the addition.
        uint p1 = System.Threading.Interlocked.Add(ref slots[index], 5u);
        uint p2 = System.Threading.Interlocked.Add(ref slots[index], 7u);
        posReturns[index] = p1 + p2;

        // uint.MaxValue acts as -1 modulo 2^32: the modular-wrap analogue of
        // a negative delta on the unsigned specializations.
        uint w1 = System.Threading.Interlocked.Add(
            ref slots[index], uint.MaxValue);
        uint w2 = System.Threading.Interlocked.Add(
            ref slots[index], uint.MaxValue);
        wrapReturns[index] = w1 + w2;

        // Accumulating loop: each iteration must observe the prior one.
        uint loopAcc = 0;
        for (int i = 0; i < 4; ++i)
            loopAcc += System.Threading.Interlocked.Add(ref slots[index], 2u);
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

        using var slots = stream.Allocate1D<uint>(LaneCount);
        using var posReturns = stream.Allocate1D<uint>(LaneCount);
        using var wrapReturns = stream.Allocate1D<uint>(LaneCount);
        using var loopReturns = stream.Allocate1D<uint>(LaneCount);

        stream.Launch((Index1D)LaneCount,
            index => Kernels.InterlockedAddUintSeedKernel(index, slots.View));
        stream.Synchronize();

        stream.Launch((Index1D)LaneCount,
            index => Kernels.InterlockedAddUintKernel(
                index, slots.View, posReturns.View, wrapReturns.View,
                loopReturns.View));
        stream.Synchronize();

        uint posSum = 0;
        foreach (var r in posReturns.GetAsArray1D())
            posSum += r;

        uint wrapSum = 0;
        foreach (var r in wrapReturns.GetAsArray1D())
            wrapSum += r;

        uint loopSum = 0;
        foreach (var r in loopReturns.GetAsArray1D())
            loopSum += r;

        uint slotSum = 0;
        foreach (var v in slots.GetAsArray1D())
            slotSum += v;

        Console.WriteLine(posSum);
        Console.WriteLine(wrapSum);
        Console.WriteLine(loopSum);
        Console.WriteLine(slotSum);
    }
}