// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NativeRoundingHalf.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: NativeRoundingHalf
// Half.Truncate, Half.Round with and without MidpointRounding.AwayFromZero
// and XMath.RoundToEven match .NET bit for bit on all 65536 half values.
// Half.Cbrt and Half.SinCos match .NET exactly on the CPU and within 1 ulp
// elsewhere, where the single-precision results of the device are rounded to
// half precision. Mismatches are printed before the number of mismatches of
// each group; the largest ulp errors are printed to stderr.
// Expected output: rounding: mismatches 0, cbrt: mismatches 0, sincos: mismatches 0

using System;
using System.Globalization;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    internal const int NumResults = 7;

    public static void HalfKernel(
        Index1D index,
        ArrayView1D<Half, Stride1D.Dense> data,
        ArrayView1D<Half, Stride1D.Dense> output)
    {
        Half x = data[index];
        var (sin, cos) = Half.SinCos(x);
        int i = index * NumResults;
        output[i] = Half.Truncate(x);
        output[i + 1] = Half.Round(x);
        output[i + 2] = Half.Round(x, MidpointRounding.AwayFromZero);
        output[i + 3] = XMath.RoundToEven(x);
        output[i + 4] = Half.Cbrt(x);
        output[i + 5] = sin;
        output[i + 6] = cos;
    }
}

static class Program
{
    static int Bits(Half value) => BitConverter.HalfToInt16Bits(value);

    static string Text(Half value) =>
        BitConverter.HalfToUInt16Bits(value).ToString("X4", CultureInfo.InvariantCulture);

    // Returns the distance in ulp of two halves of the same sign; NaNs are equal
    static long Ulps(Half expected, Half actual)
    {
        if (Half.IsNaN(expected) || Half.IsNaN(actual))
            return Half.IsNaN(expected) && Half.IsNaN(actual) ? 0 : long.MaxValue;
        if (Bits(expected) < 0 != Bits(actual) < 0)
            return expected == actual ? 0 : long.MaxValue;
        return Math.Abs((Bits(expected) & short.MaxValue) - (Bits(actual) & short.MaxValue));
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        long tolerance = accelerator.AcceleratorType == AcceleratorType.CPU ? 0 : 1;

        var xs = new Half[1 << 16];
        for (int i = 0; i < xs.Length; ++i)
            xs[i] = BitConverter.UInt16BitsToHalf((ushort)i);

        using var input = stream.Allocate1D(xs);
        using var output = stream.Allocate1D<Half>(xs.Length * Kernels.NumResults);
        stream.Launch(
            (Index1D)xs.Length,
            index => Kernels.HalfKernel(index, input.View, output.View));
        stream.Synchronize();
        var values = output.GetAsArray1D();

        string[] names = ["rounding", "cbrt", "sincos"];
        var mismatches = new int[names.Length];
        var maxUlps = new long[names.Length];
        for (int i = 0; i < xs.Length; ++i)
        {
            Half x = xs[i];
            var (sin, cos) = Half.SinCos(x);
            Half[] expected =
            [
                Half.Truncate(x), Half.Round(x), Half.Round(x, MidpointRounding.AwayFromZero),
                Half.Round(x), Half.Cbrt(x), sin, cos,
            ];
            for (int k = 0; k < expected.Length; ++k)
            {
                int group = k < 4 ? 0 : k == 4 ? 1 : 2;
                Half actual = values[i * Kernels.NumResults + k];
                long ulps = Ulps(expected[k], actual);
                bool exact = group == 0 || Half.IsNaN(x) || Half.IsInfinity(x) || x == Half.Zero;
                bool equal = Half.IsNaN(expected[k])
                    ? Half.IsNaN(actual)
                    : Bits(expected[k]) == Bits(actual);
                if (exact ? equal : ulps <= tolerance)
                {
                    if (ulps != long.MaxValue)
                        maxUlps[group] = Math.Max(maxUlps[group], ulps);
                    continue;
                }
                if (mismatches[group]++ < 20)
                {
                    Console.WriteLine(
                        $"result {k} of {Text(x)}: expected {Text(expected[k])} but got {Text(actual)}");
                }
            }
        }
        Console.Error.WriteLine(
            $"max ulp: rounding {maxUlps[0]}, cbrt {maxUlps[1]}, sincos {maxUlps[2]}");
        for (int g = 0; g < names.Length; ++g)
            Console.WriteLine($"{names[g]}: mismatches {mismatches[g]}");
    }
}
