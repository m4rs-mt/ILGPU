// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RoundDigitsDouble.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: RoundDigitsDouble
// Math.Round(x, digits, mode) on doubles matches .NET bit for bit for every midpoint
// rounding mode and every digit count from 0 to 15: on negative values that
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
    static readonly Random Random = new(2468);

    static double Bits(long bits) => BitConverter.Int64BitsToDouble(bits);

    static long Bits(double value) => BitConverter.DoubleToInt64Bits(value);

    static string Text(double value) =>
        Bits(value).ToString("X16", CultureInfo.InvariantCulture);

    // Exact comparison that distinguishes signed zeros; NaNs are equal
    static bool Same(double expected, double actual) =>
        double.IsNaN(expected) ? double.IsNaN(actual) : Bits(expected) == Bits(actual);

    static double Expected(double x, int digits, int mode) =>
        Math.Round(x, digits, (MidpointRounding)mode);

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        bool exact = accelerator.AcceleratorType == AcceleratorType.CPU;

        double inf = double.PositiveInfinity;
        var xs = new List<double>
        {
            0.0, -0.0, inf, -inf, double.NaN, Bits(1), Bits(1) * -1.0,
            Bits(0x000F_FFFF_FFFF_FFFF), double.MaxValue, -double.MaxValue, 1e16, -1e16,
            1e300, -1e300,
        };
        // Values below one unit of the last digit and halfway cases
        foreach (double value in new[]
        {
            0.04, 0.4, 0.004, 4e-5, 4e-7, 4e-15, 4e-16, 0.5, 0.05, 0.25, 0.75, 0.999,
            1.5, 2.5, 1.25, 1.35, 2.675, 123.456, 0.123456789012345, 9999999999999998.0,
        })
        {
            xs.Add(value);
            xs.Add(-value);
        }
        for (int i = 0; i < 2000; ++i)
        {
            // Random signs, exponents from 2^-60 to 2^60 and mantissas
            long exponent = Random.Next(-60, 61) + 1023;
            long sign = (long)Random.Next(2) << 63;
            xs.Add(Bits(sign | exponent << 52 | Random.NextInt64(0, 1L << 52)));
        }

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
            // Devices may flush subnormal operands to zero
            bool subnormal = !exact && double.IsSubnormal(x);
            for (int digits = 0; digits <= Kernels.MaxDigits; ++digits)
            {
                for (int mode = 0; mode < Kernels.NumModes; ++mode)
                {
                    double expected = Expected(x, digits, mode);
                    double actual = results[i * Kernels.NumResults + digits * Kernels.NumModes + mode];
                    if (Same(expected, actual) ||
                        subnormal && Same(Expected(Math.CopySign(0.0, x), digits, mode), actual))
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
