// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RoundDigits.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: RoundDigits
// MathF.Round(x, digits, mode) matches .NET bit for bit for every midpoint
// rounding mode and every digit count from 0 to 6: on negative values that
// round to -0 towards positive infinity or towards zero, positive values that
// round to +0 towards negative infinity, halfway cases, signed zeros,
// infinities, NaN, values at and above the largest rounded magnitude and on
// random values (devices may flush subnormal operands to zero).
// Mismatches are printed before the number of mismatches.
// Expected output: round digits: mismatches 0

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
    static readonly Random Random = new(2468);

    static float Bits(int bits) => BitConverter.Int32BitsToSingle(bits);

    static int Bits(float value) => BitConverter.SingleToInt32Bits(value);

    static string Text(float value) =>
        Bits(value).ToString("X8", CultureInfo.InvariantCulture);

    // Exact comparison that distinguishes signed zeros; NaNs are equal
    static bool Same(float expected, float actual) =>
        float.IsNaN(expected) ? float.IsNaN(actual) : Bits(expected) == Bits(actual);

    static float Expected(float x, int digits, int mode) =>
        MathF.Round(x, digits, (MidpointRounding)mode);

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        bool exact = accelerator.AcceleratorType == AcceleratorType.CPU;

        float inf = float.PositiveInfinity;
        var xs = new List<float>
        {
            0f, -0f, inf, -inf, float.NaN, Bits(1), Bits(1) * -1f, Bits(0x007FFFFF),
            float.MaxValue, -float.MaxValue, 1e8f, -1e8f, 1e30f, -1e30f,
        };
        // Values below one unit of the last digit and halfway cases
        foreach (float value in new[]
        {
            0.04f, 0.4f, 0.004f, 4e-5f, 4e-7f, 0.5f, 0.05f, 0.25f, 0.75f, 0.999f,
            1.5f, 2.5f, 1.25f, 1.35f, 2.675f, 123.456f, 0.123456f, 9999999f,
        })
        {
            xs.Add(value);
            xs.Add(-value);
        }
        for (int i = 0; i < 2000; ++i)
        {
            // Random signs, exponents from 2^-30 to 2^22 and mantissas
            int exponent = Random.Next(-30, 23) + 127;
            int sign = Random.Next(2) << 31;
            xs.Add(Bits(sign | exponent << 23 | Random.Next(0, 1 << 23)));
        }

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
            // Devices may flush subnormal operands to zero
            bool subnormal = !exact && float.IsSubnormal(x);
            for (int digits = 0; digits <= Kernels.MaxDigits; ++digits)
            {
                for (int mode = 0; mode < Kernels.NumModes; ++mode)
                {
                    float expected = Expected(x, digits, mode);
                    float actual = results[i * Kernels.NumResults + digits * Kernels.NumModes + mode];
                    if (Same(expected, actual) ||
                        subnormal && Same(Expected(MathF.CopySign(0f, x), digits, mode), actual))
                    {
                        continue;
                    }
                    Console.WriteLine(
                        $"round digits {digits} mode {(MidpointRounding)mode} of {Text(x)}: expected {Text(expected)} but got {Text(actual)}");
                    ++mismatches;
                }
            }
        }
        Console.WriteLine($"round digits: mismatches {mismatches}");
    }
}
