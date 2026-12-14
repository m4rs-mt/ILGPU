// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Reduce64Bit.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: Reduce64Bit (backends with doubles and 64-bit atomics)
// Runs Reduce with long Math.Min and double sums on dense and general views, with
// both overload kinds, for lengths that end inside a warp and inside a group, and
// compares the results with a CPU reference (the doubles with a tolerance).
// Expected output: "n <n> mismatches 0" for n in 1, 31, 32, 33, 1000, 1048579.

using System;
using ILGPU;
using ILGPU.Runtime;
using ILGPU.ScanReduce;

static class Program
{
    static int _mismatches;

    static void Check(bool condition, string label)
    {
        if (condition)
            return;
        ++_mismatches;
        Console.Error.WriteLine($"mismatch: {label}");
    }

    static bool Near(double expected, double actual) =>
        Math.Abs(expected - actual) <= 1e-9 * Math.Max(1.0, Math.Abs(expected));

    static void Run(AcceleratorStream stream, int n)
    {
        _mismatches = 0;
        var longs = new long[n];
        var doubles = new double[n];
        long longMin = long.MaxValue;
        double doubleSum = 0.0;
        for (int i = 0; i < n; ++i)
        {
            longs[i] = (i * 7919L % 100_003L - 50_000L) * 1_000_000_007L;
            longMin = Math.Min(longMin, longs[i]);
            doubles[i] = (i % 13) * 0.25 + 1.0 / (1 + i % 3);
            doubleSum += doubles[i];
        }

        using var longBuffer = stream.Allocate1D(longs);
        using var doubleBuffer = stream.Allocate1D(doubles);
        using var longOutput = stream.Allocate1D<long>(1);
        using var doubleOutput = stream.Allocate1D<double>(1);

        long min = stream.Reduce(longBuffer.View, long.MaxValue,
            (a, b) => Math.Min(a, b),
            (ref long t, long v) => Atomic.Min(ref t, v));
        Check(min == longMin, "long min");
        double sum = stream.Reduce(doubleBuffer.View.AsGeneral(), 0.0, (a, b) => a + b,
            (ref double t, double v) => Atomic.Add(ref t, v));
        Check(Near(doubleSum, sum), "double sum");

        stream.Reduce(longBuffer.View.AsGeneral(), longOutput.View, long.MaxValue,
            (a, b) => Math.Min(a, b),
            (ref long t, long v) => Atomic.Min(ref t, v));
        stream.Reduce(doubleBuffer.View, doubleOutput.View, 0.0, (a, b) => a + b,
            (ref double t, double v) => Atomic.Add(ref t, v));
        stream.Synchronize();
        Check(longOutput.GetAsArray1D()[0] == longMin, "long min output");
        Check(Near(doubleSum, doubleOutput.GetAsArray1D()[0]), "double sum output");

        Console.WriteLine($"n {n} mismatches {_mismatches}");
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        foreach (int n in new[] { 1, 31, 32, 33, 1000, 1_048_579 })
            Run(stream, n);
    }
}
