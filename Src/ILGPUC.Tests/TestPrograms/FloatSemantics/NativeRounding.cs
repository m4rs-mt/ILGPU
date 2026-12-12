// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NativeRounding.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: NativeRounding
// MathF.Truncate, MathF.Round with and without each MidpointRounding mode,
// XMath.RoundToEven and XMath.RoundAwayFromZero match .NET bit for bit on
// halfway cases, on the floats next to them, on values at and above 2^23, on
// signed zeros, subnormals, infinities and NaN, and on random values (devices
// may flush subnormal operands to zero).
// MathF.Cbrt and MathF.SinCos match .NET on special values bit for bit (on
// CUDA, whose cbrt is accurate to 1 ulp only, the cube roots of the special
// values match within 1 ulp) and on all other values within the accuracy of
// the device's math library: on the CPU exactly (cbrt) and within 1 ulp (sin,
// cos), elsewhere within 2 ulp (cbrt) and 4 ulp (sin, cos), where subnormal
// operands may also be flushed to zero.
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
        ArrayView1D<float, Stride1D.Dense> data,
        ArrayView1D<float, Stride1D.Dense> output)
    {
        float x = data[index];
        int i = index * NumRoundings;
        output[i] = MathF.Truncate(x);
        output[i + 1] = MathF.Round(x);
        output[i + 2] = XMath.RoundToEven(x);
        output[i + 3] = XMath.RoundAwayFromZero(x);
        output[i + 4] = MathF.Round(x, MidpointRounding.AwayFromZero);
        output[i + 5] = MathF.Round(x, MidpointRounding.ToZero);
        output[i + 6] = MathF.Round(x, MidpointRounding.ToNegativeInfinity);
        output[i + 7] = MathF.Round(x, MidpointRounding.ToPositiveInfinity);
        output[i + 8] = MathF.Round(x, MidpointRounding.ToEven);
    }

    public static void CbrtSinCosKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        ArrayView1D<float, Stride1D.Dense> output)
    {
        float x = data[index];
        var (sin, cos) = MathF.SinCos(x);
        output[index * 3] = MathF.Cbrt(x);
        output[index * 3 + 1] = sin;
        output[index * 3 + 2] = cos;
    }
}

static class Program
{
    static readonly Random Random = new(4321);

    static float Bits(int bits) => BitConverter.Int32BitsToSingle(bits);

    static int Bits(float value) => BitConverter.SingleToInt32Bits(value);

    static string Text(float value) =>
        Bits(value).ToString("X8", CultureInfo.InvariantCulture);

    // Returns the distance in ulp of two floats of the same sign; NaNs are equal
    static long Ulps(float expected, float actual)
    {
        if (float.IsNaN(expected) || float.IsNaN(actual))
            return float.IsNaN(expected) && float.IsNaN(actual) ? 0 : long.MaxValue;
        if (Bits(expected) < 0 != Bits(actual) < 0)
            return expected == actual ? 0 : long.MaxValue;
        return Math.Abs((long)(Bits(expected) & int.MaxValue) - (Bits(actual) & int.MaxValue));
    }

    // Exact comparison that distinguishes signed zeros; NaNs are equal
    static bool Same(float expected, float actual) =>
        float.IsNaN(expected) ? float.IsNaN(actual) : Bits(expected) == Bits(actual);

    static float[] Rounding(float x) =>
    [
        MathF.Truncate(x),
        MathF.Round(x),
        MathF.Round(x),
        MathF.Round(x, MidpointRounding.AwayFromZero),
        MathF.Round(x, MidpointRounding.AwayFromZero),
        MathF.Round(x, MidpointRounding.ToZero),
        MathF.Round(x, MidpointRounding.ToNegativeInfinity),
        MathF.Round(x, MidpointRounding.ToPositiveInfinity),
        MathF.Round(x, MidpointRounding.ToEven),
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
        // reach
        bool cuda = accelerator.AcceleratorType == AcceleratorType.Cuda;
        long cbrtSpecialUlps = cuda ? 1 : 0;
        // The cube root of Metal (ilgpu_cbrt) is within 1 ulp; other devices
        // use their own native cube roots, which may differ by 2 ulp
        long cbrtUlps = exact ? 0 :
            accelerator.AcceleratorType == AcceleratorType.Metal ? 1 : 2;
        // The vectorized sine and cosine of the CPU accelerator
        // (TensorPrimitives) differ from those of .NET by up to 1 ulp
        long sinCosUlps = exact ? 1 : 4;

        float inf = float.PositiveInfinity;
        float[] specials =
        [
            0f, -0f, inf, -inf, float.NaN, Bits(1), Bits(1) * -1f, Bits(0x007FFFFF),
            float.MaxValue, -float.MaxValue, float.Epsilon * 3f,
        ];

        // Halfway cases, the floats next to them and integers around 2^23 and 2^24
        var rounding = new List<float>(specials);
        foreach (float halfway in new[] { 0.5f, 1.5f, 2.5f, 3.5f, 4.5f, 1023.5f, 4194303.5f, 8388607.5f })
        {
            foreach (float sign in new[] { 1f, -1f })
            {
                float value = halfway * sign;
                rounding.Add(value);
                rounding.Add(MathF.BitDecrement(value));
                rounding.Add(MathF.BitIncrement(value));
            }
        }
        foreach (float value in new[] { 8388608f, 8388609f, 16777215f, 16777216f, 1e7f, 1e30f, 0.25f, 0.75f, 1.25f, 2.75f, 0.49999997f })
        {
            rounding.Add(value);
            rounding.Add(-value);
        }
        for (int i = 0; i < 2000; ++i)
        {
            // Random signs, exponents from 2^-30 to 2^30 and mantissas
            int exponent = Random.Next(-30, 31) + 127;
            int sign = Random.Next(2) << 31;
            rounding.Add(Bits(sign | exponent << 23 | Random.Next(0, 1 << 23)));
        }

        {
            var xs = rounding.ToArray();
            using var input = stream.Allocate1D(xs);
            using var output = stream.Allocate1D<float>(xs.Length * Kernels.NumRoundings);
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
                var flushed = Rounding(MathF.CopySign(0f, xs[i]));
                bool subnormal = !exact && float.IsSubnormal(xs[i]);
                for (int k = 0; k < expected.Length; ++k)
                {
                    float actual = values[i * Kernels.NumRoundings + k];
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
        var others = new List<float>
        {
            1f, -1f, 8f, -27f, 1000f, 0.001f, 3f, -2f, 1e-30f, -1e30f, 1e38f, 3.1415927f,
            1.5707964f, 0.7853982f, 100f, -12345.678f, 1e5f, 6.2831855f,
        };
        for (int i = 0; i < 2000; ++i)
        {
            int exponent = Random.Next(-60, 61) + 127;
            int sign = Random.Next(2) << 31;
            others.Add(Bits(sign | exponent << 23 | Random.Next(0, 1 << 23)));
        }
        // Normal magnitudes from 2^-126 to below 2^-100, which take the scaled
        // path of the Metal cube root
        for (int i = 0; i < 400; ++i)
        {
            int exponent = Random.Next(-126, -100) + 127;
            int sign = Random.Next(2) << 31;
            others.Add(Bits(sign | exponent << 23 | Random.Next(0, 1 << 23)));
        }

        foreach (var (name, xs, special) in new[]
        {
            ("special", specials, true),
            (string.Empty, others.ToArray(), false),
        })
        {
            using var input = stream.Allocate1D(xs);
            using var output = stream.Allocate1D<float>(xs.Length * 3);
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
                var (sin, cos) = MathF.SinCos(xs[i]);
                float[] expected = [MathF.Cbrt(xs[i]), sin, cos];
                // Devices may flush subnormal operands to zero
                var (flushedSin, flushedCos) = MathF.SinCos(MathF.CopySign(0f, xs[i]));
                float[] flushed = [MathF.CopySign(0f, xs[i]), flushedSin, flushedCos];
                bool subnormal = !exact && float.IsSubnormal(xs[i]);
                for (int k = 0; k < expected.Length; ++k)
                {
                    float actual = values[i * 3 + k];
                    bool cbrt = k == 0;
                    // Sine and cosine of subnormals and of the extreme values
                    // are compared in ulp as well: their arguments are finite
                    bool exactValue = special &&
                        ((cbrt && !cuda) || !float.IsFinite(xs[i]) || xs[i] == 0f);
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
