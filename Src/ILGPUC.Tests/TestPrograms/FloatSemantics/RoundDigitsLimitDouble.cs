// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RoundDigitsLimitDouble.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: RoundDigitsLimitDouble
// Math.Round(x, digits, mode) on doubles matches .NET bit for bit up to the largest
// rounded magnitude of .NET (1e16): on random values in [2^53, 1e16] and in
// [1e15, 1e17] with random signs, on the neighbors of 1e15, 2^53, 1e16 and 1e17,
// on halfway cases just below 2^52, signed zeros, infinities and NaN.
// In [2^53, 1e16), scaling by 10^digits and back changes many values.
// At most 20 mismatches are printed before the number of mismatches.
// Expected output: round digits limit: mismatches 0

using System;
using System.Collections.Generic;
using System.Globalization;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    internal const int MaxDigits = 15;
    internal const int NumModes = 5;
    internal const int NumResults = (MaxDigits + 1) * NumModes;

    public static void RoundDigitsKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data,
        ArrayView1D<double, Stride1D.Dense> output)
    {
        double x = data[index];
        int i = index * NumResults;
        for (int digits = 0; digits <= MaxDigits; ++digits)
        {
            int j = i + digits * NumModes;
            output[j] = Math.Round(x, digits, MidpointRounding.ToEven);
            output[j + 1] = Math.Round(x, digits, MidpointRounding.AwayFromZero);
            output[j + 2] = Math.Round(x, digits, MidpointRounding.ToZero);
            output[j + 3] = Math.Round(x, digits, MidpointRounding.ToNegativeInfinity);
            output[j + 4] = Math.Round(x, digits, MidpointRounding.ToPositiveInfinity);
        }
    }
}

static class Program
{
    static readonly Random Random = new(1357);

    static double Bits(long bits) => BitConverter.Int64BitsToDouble(bits);

    static long Bits(double value) => BitConverter.DoubleToInt64Bits(value);

    static string Text(double value) =>
        Bits(value).ToString("X16", CultureInfo.InvariantCulture);

    // Exact comparison that distinguishes signed zeros; NaNs are equal
    static bool Same(double expected, double actual) =>
        double.IsNaN(expected) ? double.IsNaN(actual) : Bits(expected) == Bits(actual);

    static void AddRandom(List<double> xs, double lower, double upper, int count)
    {
        for (int i = 0; i < count; ++i)
        {
            long bits = Random.NextInt64(Bits(lower), Bits(upper) + 1);
            xs.Add(Bits(bits | (long)Random.Next(2) << 63));
        }
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        var xs = new List<double>
        {
            0.0, -0.0, double.PositiveInfinity, double.NegativeInfinity, double.NaN,
            double.MaxValue, -double.MaxValue,
        };
        // Neighbors of the limits and of 2^53, and halfway cases below 2^52
        foreach (double value in new[] { 1e15, 9007199254740992.0, 1e16, 1e17 })
        {
            xs.Add(Math.BitDecrement(value));
            xs.Add(value);
            xs.Add(Math.BitIncrement(value));
        }
        foreach (double value in new[]
        {
            9999999999999998.0, 4503599627370495.5, 1234567890123.5, 0.125,
        })
        {
            xs.Add(value);
        }
        int count = xs.Count;
        for (int i = 0; i < count; ++i)
            xs.Add(-xs[i]);
        AddRandom(xs, 9007199254740992.0, 1e16, 10000);
        AddRandom(xs, 1e15, 1e17, 10000);

        var values = xs.ToArray();
        using var input = stream.Allocate1D(values);
        using var output = stream.Allocate1D<double>(values.Length * Kernels.NumResults);
        stream.Launch(
            (Index1D)values.Length,
            index => Kernels.RoundDigitsKernel(index, input.View, output.View));
        stream.Synchronize();
        var results = output.GetAsArray1D();
        int mismatches = 0;
        for (int i = 0; i < values.Length; ++i)
        {
            double x = values[i];
            for (int digits = 0; digits <= Kernels.MaxDigits; ++digits)
            {
                for (int mode = 0; mode < Kernels.NumModes; ++mode)
                {
                    double expected = Math.Round(x, digits, (MidpointRounding)mode);
                    double actual = results[i * Kernels.NumResults + digits * Kernels.NumModes + mode];
                    if (Same(expected, actual))
                        continue;
                    if (++mismatches <= 20)
                        Console.WriteLine($"round digits {digits} mode {(MidpointRounding)mode} of {Text(x)}: expected {Text(expected)} but got {Text(actual)}");
                }
            }
        }
        Console.WriteLine($"round digits limit: mismatches {mismatches}");
    }
}
