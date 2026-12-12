// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NativeRoundingDouble.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: NativeRoundingDouble
// Math.Truncate, Math.Round with and without each MidpointRounding mode,
// XMath.RoundToEven and XMath.RoundAwayFromZero match .NET bit for bit on
// halfway cases, on the doubles next to them, on values at and above 2^52,
// on signed zeros, subnormals, infinities and NaN, and on random values
// (devices may flush subnormal operands to zero).
// Math.Cbrt and Math.SinCos match .NET on special values bit for bit (on
// CUDA, whose cbrt is accurate to 1 ulp only, the cube roots of the special
// values match within 1 ulp) and on all other values within the accuracy of
// the device's math library: on the CPU exactly (cbrt) and within 1 ulp (sin,
// cos), elsewhere within 2 ulp (cbrt) and 4 ulp (sin, cos), where subnormal
// operands may also be flushed to zero. The other cube roots are compared
// within 4 ulp on CUDA.
// Mismatches are printed before the number of mismatches of each group; the
// largest ulp errors are printed to stderr.
// Expected output: rounding: mismatches 0, cbrt special: mismatches 0,
// cbrt: mismatches 0, sincos special: mismatches 0, sincos: mismatches 0

using System;
using System.Collections.Generic;
using System.Globalization;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    internal const int NumRoundings = 9;

    public static void RoundingKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data,
        ArrayView1D<double, Stride1D.Dense> output)
    {
        double x = data[index];
        int i = index * NumRoundings;
        output[i] = Math.Truncate(x);
        output[i + 1] = Math.Round(x);
        output[i + 2] = XMath.RoundToEven(x);
        output[i + 3] = XMath.RoundAwayFromZero(x);
        output[i + 4] = Math.Round(x, MidpointRounding.AwayFromZero);
        output[i + 5] = Math.Round(x, MidpointRounding.ToZero);
        output[i + 6] = Math.Round(x, MidpointRounding.ToNegativeInfinity);
        output[i + 7] = Math.Round(x, MidpointRounding.ToPositiveInfinity);
        output[i + 8] = Math.Round(x, MidpointRounding.ToEven);
    }

    public static void CbrtSinCosKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data,
        ArrayView1D<double, Stride1D.Dense> output)
    {
        double x = data[index];
        var (sin, cos) = Math.SinCos(x);
        output[index * 3] = Math.Cbrt(x);
        output[index * 3 + 1] = sin;
        output[index * 3 + 2] = cos;
    }
}

static class Program
{
    static readonly Random Random = new(4321);

    static double Bits(long bits) => BitConverter.Int64BitsToDouble(bits);

    static long Bits(double value) => BitConverter.DoubleToInt64Bits(value);

    static string Text(double value) =>
        Bits(value).ToString("X16", CultureInfo.InvariantCulture);

    // Returns the distance in ulp of two doubles of the same sign; NaNs are equal
    static long Ulps(double expected, double actual)
    {
        if (double.IsNaN(expected) || double.IsNaN(actual))
            return double.IsNaN(expected) && double.IsNaN(actual) ? 0 : long.MaxValue;
        if (Bits(expected) < 0 != Bits(actual) < 0)
            return expected == actual ? 0 : long.MaxValue;
        return Math.Abs((Bits(expected) & long.MaxValue) - (Bits(actual) & long.MaxValue));
    }

    // Exact comparison that distinguishes signed zeros; NaNs are equal
    static bool Same(double expected, double actual) =>
        double.IsNaN(expected) ? double.IsNaN(actual) : Bits(expected) == Bits(actual);

    static double[] Rounding(double x) =>
    [
        Math.Truncate(x),
        Math.Round(x),
        Math.Round(x),
        Math.Round(x, MidpointRounding.AwayFromZero),
        Math.Round(x, MidpointRounding.AwayFromZero),
        Math.Round(x, MidpointRounding.ToZero),
        Math.Round(x, MidpointRounding.ToNegativeInfinity),
        Math.Round(x, MidpointRounding.ToPositiveInfinity),
        Math.Round(x, MidpointRounding.ToEven),
    ];

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        bool exact = accelerator.AcceleratorType == AcceleratorType.CPU;
        // The CUDA C++ Programming Guide lists a maximum error of 1 ulp for cbrt
        // and cbrtf, which the cube roots of the special values (subnormals) may
        // reach; the reference of the host adds its own error to the others
        bool cuda = accelerator.AcceleratorType == AcceleratorType.Cuda;
        long cbrtSpecialUlps = cuda ? 1 : 0;
        long cbrtUlps = exact ? 0 : cuda ? 4 : 2;
        // The vectorized sine and cosine of the CPU accelerator
        // (TensorPrimitives) differ from those of .NET by up to 1 ulp
        long sinCosUlps = exact ? 1 : 4;

        double inf = double.PositiveInfinity;
        double[] specials =
        [
            0.0, -0.0, inf, -inf, double.NaN, Bits(1L), Bits(1L) * -1.0,
            Bits(0x000F_FFFF_FFFF_FFFFL), double.MaxValue, -double.MaxValue,
            double.Epsilon * 3.0,
        ];

        // Halfway cases, the doubles next to them and integers around 2^52 and 2^53
        var rounding = new List<double>(specials);
        foreach (double halfway in new[] { 0.5, 1.5, 2.5, 3.5, 4.5, 1023.5, 2251799813685247.5, 4503599627370495.5 })
        {
            foreach (double sign in new[] { 1.0, -1.0 })
            {
                double value = halfway * sign;
                rounding.Add(value);
                rounding.Add(Math.BitDecrement(value));
                rounding.Add(Math.BitIncrement(value));
            }
        }
        foreach (double value in new[] { 4503599627370496.0, 4503599627370497.0, 9007199254740991.0, 1e16, 1e300, 0.25, 0.75, 1.25, 2.75, 0.49999999999999994 })
        {
            rounding.Add(value);
            rounding.Add(-value);
        }
        for (int i = 0; i < 2000; ++i)
        {
            // Random signs, exponents from 2^-60 to 2^60 and mantissas
            long exponent = Random.Next(-60, 61) + 1023;
            long sign = (long)Random.Next(2) << 63;
            rounding.Add(Bits(sign | exponent << 52 | Random.NextInt64(0, 1L << 52)));
        }

        {
            var xs = rounding.ToArray();
            using var input = stream.Allocate1D(xs);
            using var output = stream.Allocate1D<double>(xs.Length * Kernels.NumRoundings);
            stream.Launch(
                (Index1D)xs.Length,
                index => Kernels.RoundingKernel(index, input.View, output.View));
            stream.Synchronize();
            var values = output.GetAsArray1D();
            int mismatches = 0;
            for (int i = 0; i < xs.Length; ++i)
            {
                var expected = Rounding(xs[i]);
                // Devices may flush subnormal operands to zero
                var flushed = Rounding(Math.CopySign(0.0, xs[i]));
                bool subnormal = !exact && double.IsSubnormal(xs[i]);
                for (int k = 0; k < expected.Length; ++k)
                {
                    double actual = values[i * Kernels.NumRoundings + k];
                    if (Same(expected[k], actual) || subnormal && Same(flushed[k], actual))
                        continue;
                    Console.WriteLine(
                        $"rounding {k} of {Text(xs[i])}: expected {Text(expected[k])} but got {Text(actual)}");
                    ++mismatches;
                }
            }
            Console.WriteLine($"rounding: mismatches {mismatches}");
        }

        // Cube roots and sines and cosines: special values are exact, all
        // others are compared in ulp
        var others = new List<double>
        {
            1.0, -1.0, 8.0, -27.0, 1000.0, 0.001, 3.0, -2.0, 1e-300, -1e300, 1e308,
            Math.PI, Math.PI / 2, Math.PI / 4, 100.0, -12345.678, 1e5, Math.Tau,
        };
        for (int i = 0; i < 2000; ++i)
        {
            long exponent = Random.Next(-300, 301) + 1023;
            long sign = (long)Random.Next(2) << 63;
            others.Add(Bits(sign | exponent << 52 | Random.NextInt64(0, 1L << 52)));
        }

        foreach (var (name, xs, special) in new[]
        {
            ("special", specials, true),
            (string.Empty, others.ToArray(), false),
        })
        {
            using var input = stream.Allocate1D(xs);
            using var output = stream.Allocate1D<double>(xs.Length * 3);
            stream.Launch(
                (Index1D)xs.Length,
                index => Kernels.CbrtSinCosKernel(index, input.View, output.View));
            stream.Synchronize();
            var values = output.GetAsArray1D();

            int cbrtMismatches = 0;
            int sinCosMismatches = 0;
            long cbrtMax = 0;
            long sinCosMax = 0;
            for (int i = 0; i < xs.Length; ++i)
            {
                var (sin, cos) = Math.SinCos(xs[i]);
                double[] expected = [Math.Cbrt(xs[i]), sin, cos];
                // Devices may flush subnormal operands to zero
                var (flushedSin, flushedCos) = Math.SinCos(Math.CopySign(0.0, xs[i]));
                double[] flushed = [Math.CopySign(0.0, xs[i]), flushedSin, flushedCos];
                bool subnormal = !exact && double.IsSubnormal(xs[i]);
                for (int k = 0; k < expected.Length; ++k)
                {
                    double actual = values[i * 3 + k];
                    bool cbrt = k == 0;
                    // Sine and cosine of subnormals and of the extreme values
                    // are compared in ulp as well: their arguments are finite
                    bool exactValue = special &&
                        ((cbrt && !cuda) || !double.IsFinite(xs[i]) || xs[i] == 0.0);
                    long ulps = Ulps(expected[k], actual);
                    long allowedUlps = cbrt
                        ? (special ? cbrtSpecialUlps : cbrtUlps)
                        : sinCosUlps;
                    if (exactValue ? Same(expected[k], actual) : ulps <= allowedUlps)
                    {
                        if (cbrt)
                            cbrtMax = Math.Max(cbrtMax, ulps);
                        else
                            sinCosMax = Math.Max(sinCosMax, ulps);
                        continue;
                    }
                    if (subnormal && Same(flushed[k], actual))
                        continue;
                    Console.WriteLine(
                        $"{(cbrt ? "cbrt" : k == 1 ? "sin" : "cos")} of {Text(xs[i])}: expected {Text(expected[k])} but got {Text(actual)}");
                    if (cbrt)
                        ++cbrtMismatches;
                    else
                        ++sinCosMismatches;
                }
            }
            string suffix = special ? $" {name}" : string.Empty;
            Console.Error.WriteLine($"cbrt{suffix}: max ulp {cbrtMax}, sincos{suffix}: max ulp {sinCosMax}");
            Console.WriteLine($"cbrt{suffix}: mismatches {cbrtMismatches}");
            Console.WriteLine($"sincos{suffix}: mismatches {sinCosMismatches}");
        }
    }
}
