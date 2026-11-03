// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SignedZeroMinMaxHalf.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: SignedZeroMinMaxHalf
// Half min and max order -0 below +0 like .NET, whichever operand holds which
// zero. Each lane computes the System.Half and XMath min and max flavours of
// its own operands and of its value with a uniform -0 and +0, and every result
// is compared with .NET on the host (NaN by IsNaN, everything else by bits).
// Mismatches are printed before the number of mismatches.
// Expected output: mismatches 0

using System;
using System.Globalization;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Count = 16;

    public static void SignedZeroMinMaxHalfKernel(
        Index1D index,
        ArrayView1D<Half, Stride1D.Dense> x,
        ArrayView1D<Half, Stride1D.Dense> y,
        ArrayView1D<Half, Stride1D.Dense> output,
        Half negativeZero,
        Half positiveZero)
    {
        Half a = x[index];
        Half b = y[index];
        int i = index * Count;
        output[i + 0] = Half.Max(a, b);
        output[i + 1] = Half.Min(a, b);
        output[i + 2] = Half.Max(b, a);
        output[i + 3] = Half.Min(b, a);
        output[i + 4] = XMath.Max(a, b);
        output[i + 5] = XMath.Min(a, b);
        output[i + 6] = XMath.Max(b, a);
        output[i + 7] = XMath.Min(b, a);
        output[i + 8] = Half.MaxNumber(a, b);
        output[i + 9] = Half.MinNumber(a, b);
        output[i + 10] = Half.MaxMagnitude(a, b);
        output[i + 11] = Half.MinMagnitude(a, b);
        output[i + 12] = XMath.Max(a, negativeZero);
        output[i + 13] = XMath.Max(negativeZero, a);
        output[i + 14] = XMath.Min(a, positiveZero);
        output[i + 15] = XMath.Min(positiveZero, a);
    }
}

static class Program
{
    static string Text(Half value) =>
        Half.IsNaN(value) ? "nan"
        : value == Half.Zero ? (Half.IsNegative(value) ? "-0" : "+0")
        : ((float)value).ToString("R", CultureInfo.InvariantCulture);

    static Half Expected(Half a, Half b, int op) => op switch
    {
        0 or 4 => Half.Max(a, b),
        1 or 5 => Half.Min(a, b),
        2 or 6 => Half.Max(b, a),
        3 or 7 => Half.Min(b, a),
        8 => Half.MaxNumber(a, b),
        9 => Half.MinNumber(a, b),
        10 => Half.MaxMagnitude(a, b),
        11 => Half.MinMagnitude(a, b),
        12 => Half.Max(a, Half.NegativeZero),
        13 => Half.Max(Half.NegativeZero, a),
        14 => Half.Min(a, Half.Zero),
        _ => Half.Min(Half.Zero, a),
    };

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        float nan = float.NaN;
        float[] xs = [0f, -0f, 0f, -0f, 1f, -0f, -1f, 0f, 2f, -3f, nan, -0f, 0f, nan];
        float[] ys = [-0f, 0f, 0f, -0f, -0f, 1f, 0f, -1f, 2f, 5f, -0f, nan, nan, 0f];
        Half[] hx = Array.ConvertAll(xs, v => (Half)v);
        Half[] hy = Array.ConvertAll(ys, v => (Half)v);

        using var xBuffer = stream.Allocate1D(hx);
        using var yBuffer = stream.Allocate1D(hy);
        using var output = stream.Allocate1D<Half>(hx.Length * Kernels.Count);
        stream.Launch(
            (Index1D)hx.Length,
            index => Kernels.SignedZeroMinMaxHalfKernel(
                index, xBuffer.View, yBuffer.View, output.View, Half.NegativeZero, Half.Zero));
        stream.Synchronize();

        var values = output.GetAsArray1D();
        int mismatches = 0;
        for (int i = 0; i < hx.Length; ++i)
        {
            for (int op = 0; op < Kernels.Count; ++op)
            {
                Half expected = Expected(hx[i], hy[i], op);
                Half actual = values[i * Kernels.Count + op];
                bool equal = Half.IsNaN(expected)
                    ? Half.IsNaN(actual)
                    : BitConverter.HalfToInt16Bits(expected) ==
                        BitConverter.HalfToInt16Bits(actual);
                if (equal)
                    continue;
                Console.WriteLine(
                    $"({Text(hx[i])}, {Text(hy[i])}) op {op}: expected {Text(expected)} " +
                    $"but got {Text(actual)}");
                ++mismatches;
            }
        }
        Console.WriteLine($"mismatches {mismatches}");
    }
}
