// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RoundDigitsLimit.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: RoundDigitsLimit
// MathF.Round(x, digits, mode) matches .NET bit for bit up to the largest rounded
// magnitude of .NET (1e8): on every 277th float in [1e7, 1e8] with alternating
// signs, on random values in that range, on the neighbors of 1e7, 2^24, 2^25,
// 2^26 and 1e8, on halfway cases just below 2^23, signed zeros, infinities and
// NaN. In [1e7, 1e8), scaling by 10^digits and back changes many values.
// At most 20 mismatches are printed before the number of mismatches.
// Expected output: round digits limit: mismatches 0

using System;
using System.Collections.Generic;
using System.Globalization;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    internal const int MaxDigits = 6;
    internal const int NumModes = 5;
    internal const int NumResults = (MaxDigits + 1) * NumModes;

    public static void RoundDigitsKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        ArrayView1D<float, Stride1D.Dense> output)
    {
        float x = data[index];
        int i = index * NumResults;
        for (int digits = 0; digits <= MaxDigits; ++digits)
        {
            int j = i + digits * NumModes;
            output[j] = MathF.Round(x, digits, MidpointRounding.ToEven);
            output[j + 1] = MathF.Round(x, digits, MidpointRounding.AwayFromZero);
            output[j + 2] = MathF.Round(x, digits, MidpointRounding.ToZero);
            output[j + 3] = MathF.Round(x, digits, MidpointRounding.ToNegativeInfinity);
            output[j + 4] = MathF.Round(x, digits, MidpointRounding.ToPositiveInfinity);
        }
    }
}

static class Program
{
    static readonly Random Random = new(1357);

    static float Bits(int bits) => BitConverter.Int32BitsToSingle(bits);

    static int Bits(float value) => BitConverter.SingleToInt32Bits(value);

    static string Text(float value) =>
        Bits(value).ToString("X8", CultureInfo.InvariantCulture);

    // Exact comparison that distinguishes signed zeros; NaNs are equal
    static bool Same(float expected, float actual) =>
        float.IsNaN(expected) ? float.IsNaN(actual) : Bits(expected) == Bits(actual);

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        int lower = Bits(1e7f);
        int upper = Bits(1e8f);
        var xs = new List<float>
        {
            0f, -0f, float.PositiveInfinity, float.NegativeInfinity, float.NaN,
            float.MaxValue, -float.MaxValue,
        };
        // Neighbors of the limits and of the powers of two in between, the
        // examples 10001813 and 14700969, and halfway cases below 2^23
        foreach (float value in new[] { 1e7f, 16777216f, 33554432f, 67108864f, 1e8f })
        {
            xs.Add(MathF.BitDecrement(value));
            xs.Add(value);
            xs.Add(MathF.BitIncrement(value));
        }
        foreach (float value in new[]
        {
            10001813f, 14700969f, 99999992f, 8388607.5f, 4194304.5f, 1234567.5f,
            123456.75f, 0.125f,
        })
        {
            xs.Add(value);
        }
        int count = xs.Count;
        for (int i = 0; i < count; ++i)
            xs.Add(-xs[i]);
        // Every 277th float in [1e7, 1e8] with alternating signs
        for (int bits = lower, k = 0; bits <= upper; bits += 277, ++k)
            xs.Add(Bits(bits | (k & 1) << 31));
        // Random floats in [1e7, 1e8) with random signs
        for (int i = 0; i < 2000; ++i)
            xs.Add(Bits(Random.Next(lower, upper) | Random.Next(2) << 31));

        var values = xs.ToArray();
        using var input = stream.Allocate1D(values);
        using var output = stream.Allocate1D<float>(values.Length * Kernels.NumResults);
        stream.Launch(
            (Index1D)values.Length,
            index => Kernels.RoundDigitsKernel(index, input.View, output.View));
        stream.Synchronize();
        var results = output.GetAsArray1D();
        int mismatches = 0;
        for (int i = 0; i < values.Length; ++i)
        {
            float x = values[i];
            for (int digits = 0; digits <= Kernels.MaxDigits; ++digits)
            {
                for (int mode = 0; mode < Kernels.NumModes; ++mode)
                {
                    float expected = MathF.Round(x, digits, (MidpointRounding)mode);
                    float actual = results[i * Kernels.NumResults + digits * Kernels.NumModes + mode];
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
