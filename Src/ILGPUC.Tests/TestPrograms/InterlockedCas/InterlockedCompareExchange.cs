// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InterlockedCompareExchange.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: InterlockedCas / InterlockedCompareExchange
// Verifies that System.Threading.Interlocked.CompareExchange honours the CLR
// argument order (location, newValue, expectedValue) instead of ILGPU's
// Atomic.CompareExchange order (location, expectedValue, newValue).
// Every lane owns its own slot, so the program is deterministic without any
// inter-lane synchronization.
// Expected output:
//   196 (four lanes x (7 + 42): the successful exchange yielded the old value,
//        the stale one yielded the current value)
//   168 (four lanes x 42: the stale exchange left the replaced value in place)
//   16  (four lanes x (1.5f + 2.5f) for the float specialization)
//   10  (four lanes x 2.5f)

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void InterlockedCasSeedKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> slots,
        ArrayView1D<float, Stride1D.Dense> floats)
    {
        slots[index] = 7;
        floats[index] = 1.5f;
    }

    public static void InterlockedCasKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> slots,
        ArrayView1D<float, Stride1D.Dense> floats,
        ArrayView1D<int, Stride1D.Dense> intReturns,
        ArrayView1D<float, Stride1D.Dense> floatReturns)
    {
        // Expectation matches the slot: the exchange succeeds and yields the
        // old value 7.
        int first = System.Threading.Interlocked.CompareExchange(
            ref slots[index], 42, 7);

        // Stale expectation: the slot now holds 42, so nothing is exchanged and
        // the call yields the current value.
        int second = System.Threading.Interlocked.CompareExchange(
            ref slots[index], 99, 7);

        intReturns[index] = first + second;

        // Same sequence for the float specialization.
        float ffirst = System.Threading.Interlocked.CompareExchange(
            ref floats[index], 2.5f, 1.5f);
        float fsecond = System.Threading.Interlocked.CompareExchange(
            ref floats[index], 3.5f, 1.5f);

        floatReturns[index] = ffirst + fsecond;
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
        using var floats = stream.Allocate1D<float>(LaneCount);
        using var intReturns = stream.Allocate1D<int>(LaneCount);
        using var floatReturns = stream.Allocate1D<float>(LaneCount);

        stream.Launch((Index1D)LaneCount,
            index => Kernels.InterlockedCasSeedKernel(index, slots.View, floats.View));
        stream.Synchronize();

        stream.Launch((Index1D)LaneCount,
            index => Kernels.InterlockedCasKernel(
                index, slots.View, floats.View, intReturns.View, floatReturns.View));
        stream.Synchronize();

        int intReturnSum = 0;
        foreach (var v in intReturns.GetAsArray1D())
            intReturnSum += v;

        int slotSum = 0;
        foreach (var v in slots.GetAsArray1D())
            slotSum += v;

        float floatReturnSum = 0f;
        foreach (var v in floatReturns.GetAsArray1D())
            floatReturnSum += v;

        float floatSlotSum = 0f;
        foreach (var v in floats.GetAsArray1D())
            floatSlotSum += v;

        Console.WriteLine(intReturnSum);
        Console.WriteLine(slotSum);
        Console.WriteLine((int)floatReturnSum);
        Console.WriteLine((int)floatSlotSum);
    }
}
