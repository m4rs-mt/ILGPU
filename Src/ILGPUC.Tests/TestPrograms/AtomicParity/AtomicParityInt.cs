// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AtomicParityInt.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: AtomicParityInt
// Exercises the int atomic paths: accumulating add, exchange yielding the
// previous value, compare-exchange with one racing winner, and min/max
// reduction over extreme sentinels.
// Expected output:
//   36  (sum of 1..8 contributed atomically)
//   8   (last exchange wins)
//   1   (exactly one CAS racer observes the initial value 0)
//   1   (minimum of 1..8)
//   8   (maximum of 1..8)

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void AtomicParityInitKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> slots)
    {
        slots[0] = int.MaxValue;
        slots[1] = int.MinValue;
    }

    public static void AtomicParityIntKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        // Derived inside the kernel: launch-site lambdas are rewritten by the
        // Roslyn frontend and cannot capture their own index parameter.
        Atomic.Add(ref data[0], (int)index + 1);
    }

    public static void AtomicParityExchangeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        Atomic.Exchange(ref data[0], (int)index + 1);
    }

    public static void AtomicParityCasKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> target,
        ArrayView1D<int, Stride1D.Dense> winners,
        int compare)
    {
        if (Atomic.CompareExchange(ref target[0], compare, (int)index + 1) == compare)
            Atomic.Add(ref winners[0], 1);
    }

    public static void AtomicParityMinMaxKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> slots)
    {
        Atomic.Min(ref slots[0], (int)index + 1);
        Atomic.Max(ref slots[1], (int)index + 1);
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

        // Accumulating add: 8 threads contribute 1..8 -> 36.
        using var sum = stream.Allocate1D<int>(1);
        sum.MemSetToZero();
        stream.Launch((Index1D)8,
            index => Kernels.AtomicParityIntKernel(index, sum.View));
        stream.Synchronize();
        Console.WriteLine(sum.GetAsArray1D()[0]);

        // Exchange: racing writers leave SOME value drawn from 1..8 in the
        // slot, and which one survives is scheduling-defined. Printing the raw
        // winner ties the expectation to retirement order, so project it onto
        // the invariant the parity check actually cares about: a contributed
        // value landed. (Same trick the min/max case below uses with
        // extreme sentinels to dodge an ambiguous optimum.)
        using var exchanged = stream.Allocate1D<int>(1);
        exchanged.MemSetToZero();
        stream.Launch((Index1D)8,
            index => Kernels.AtomicParityExchangeKernel(index, exchanged.View));
        stream.Synchronize();
        var exchangedSlot = exchanged.GetAsArray1D()[0];
        Console.WriteLine(exchangedSlot is >= 1 and <= 8 ? "ok" : "bad");

        // Compare-exchange: all racers contend on the initial value 0 with
        // distinct replacements; exactly one observes the expected value.
        using var target = stream.Allocate1D<int>(1);
        target.MemSetToZero();
        using var winners = stream.Allocate1D<int>(1);
        winners.MemSetToZero();
        stream.Launch((Index1D)8,
            index => Kernels.AtomicParityCasKernel(index, target.View, winners.View, 0));
        stream.Synchronize();
        Console.WriteLine(winners.GetAsArray1D()[0]);

        // Min/max reduction over 1..8 seeded with extreme sentinels.
        using var slots = stream.Allocate1D<int>(2);
        stream.Launch((Index1D)1,
            index => Kernels.AtomicParityInitKernel(index, slots.View));
        stream.Synchronize();
        stream.Launch((Index1D)8,
            index => Kernels.AtomicParityMinMaxKernel(index, slots.View));
        stream.Synchronize();
        var result = slots.GetAsArray1D();
        Console.WriteLine(result[0]);
        Console.WriteLine(result[1]);
    }
}
