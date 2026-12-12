// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MakeAtomicCompareExchange64.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: MakeAtomicCompareExchange64
// Custom atomics on long and double values built with Atomic.MakeAtomic whose
// compare-exchange operation is Atomic.CompareExchange, as a method group and as a
// lambda returning it. Four threads add 3 and 4 to two long slots and 0.25 and 0.75
// to two double slots, which all start at 1.
// Expected output: 13 17 2 4

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void MakeAtomicCompareExchangeInt64Kernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> data)
    {
        Atomic.MakeAtomic(
            ref data[0],
            3L,
            (current, value) => current + value,
            Atomic.CompareExchange);
        Atomic.MakeAtomic(
            ref data[1],
            4L,
            (current, value) => current + value,
            (ref long target, long compare, long value) =>
                Atomic.CompareExchange(ref target, compare, value));
    }

    public static void MakeAtomicCompareExchangeFloat64Kernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data)
    {
        Atomic.MakeAtomic(
            ref data[0],
            0.25,
            (current, value) => current + value,
            Atomic.CompareExchange);
        Atomic.MakeAtomic(
            ref data[1],
            0.75,
            (current, value) => current + value,
            (ref double target, double compare, double value) =>
                Atomic.CompareExchange(ref target, compare, value));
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

        using var longs = stream.Allocate1D(new long[] { 1, 1 });
        using var doubles = stream.Allocate1D(new double[] { 1.0, 1.0 });
        var longView = longs.View;
        var doubleView = doubles.View;
        stream.Launch((Index1D)4, index => Kernels.MakeAtomicCompareExchangeInt64Kernel(index, longView));
        stream.Launch((Index1D)4, index => Kernels.MakeAtomicCompareExchangeFloat64Kernel(index, doubleView));
        stream.Synchronize();

        foreach (var v in longs.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in doubles.GetAsArray1D())
            Console.WriteLine(v);
    }
}
