// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SignedZeroMinMaxDouble.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: SignedZeroMinMaxDouble
// Double min and max order -0 below +0 like .NET, whichever operand holds which
// zero: Math.Max(+0, -0) and Math.Max(-0, +0) are +0, Math.Min(+0, -0) and
// Math.Min(-0, +0) are -0. Each lane computes the min and max flavours of its
// own operands and of its value with a uniform -0 and +0, and every result is
// compared with .NET on the host (NaN by IsNaN, everything else by bits).
// Mismatches are printed before the number of mismatches.
// Expected output: mismatches 0

using System;
using System.Globalization;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Count = 16;

    public static void SignedZeroMinMaxDoubleKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> x,
        ArrayView1D<double, Stride1D.Dense> y,
        ArrayView1D<double, Stride1D.Dense> output,
        double negativeZero,
        double positiveZero)
    {
        double a = x[index];
        double b = y[index];
        int i = index * Count;
        output[i + 0] = Math.Max(a, b);
        output[i + 1] = Math.Min(a, b);
        output[i + 2] = Math.Max(b, a);
        output[i + 3] = Math.Min(b, a);
        output[i + 4] = double.Max(a, b);
        output[i + 5] = double.Min(a, b);
        output[i + 6] = XMath.Max(a, b);
        output[i + 7] = XMath.Min(a, b);
        output[i + 8] = double.MaxNumber(a, b);
        output[i + 9] = double.MinNumber(a, b);
        output[i + 10] = double.MaxMagnitude(a, b);
        output[i + 11] = double.MinMagnitude(a, b);
        output[i + 12] = Math.Max(a, negativeZero);
        output[i + 13] = Math.Max(negativeZero, a);
        output[i + 14] = Math.Min(a, positiveZero);
        output[i + 15] = Math.Min(positiveZero, a);
    }
}

static class Program
{
    static string Text(double value) =>
        double.IsNaN(value) ? "nan"
        : value == 0 ? (double.IsNegative(value) ? "-0" : "+0")
        : value.ToString("R", CultureInfo.InvariantCulture);

    static double Expected(double a, double b, int op) => op switch
    {
        0 => Math.Max(a, b),
        1 => Math.Min(a, b),
        2 => Math.Max(b, a),
        3 => Math.Min(b, a),
        4 => double.Max(a, b),
        5 => double.Min(a, b),
        6 => Math.Max(a, b),
        7 => Math.Min(a, b),
        8 => double.MaxNumber(a, b),
        9 => double.MinNumber(a, b),
        10 => double.MaxMagnitude(a, b),
        11 => double.MinMagnitude(a, b),
        12 => Math.Max(a, -0.0),
        13 => Math.Max(-0.0, a),
        14 => Math.Min(a, 0.0),
        _ => Math.Min(0.0, a),
    };

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        double nan = double.NaN;
        double[] xs = [0.0, -0.0, 0.0, -0.0, 1.0, -0.0, -1.0, 0.0, 2.0, -3.0, nan, -0.0, 0.0, nan];
        double[] ys = [-0.0, 0.0, 0.0, -0.0, -0.0, 1.0, 0.0, -1.0, 2.0, 5.0, -0.0, nan, nan, 0.0];

        using var xBuffer = stream.Allocate1D(xs);
        using var yBuffer = stream.Allocate1D(ys);
        using var output = stream.Allocate1D<double>(xs.Length * Kernels.Count);
        stream.Launch(
            (Index1D)xs.Length,
            index => Kernels.SignedZeroMinMaxDoubleKernel(
                index, xBuffer.View, yBuffer.View, output.View, -0.0, 0.0));
        stream.Synchronize();

        var values = output.GetAsArray1D();
        int mismatches = 0;
        for (int i = 0; i < xs.Length; ++i)
        {
            for (int op = 0; op < Kernels.Count; ++op)
            {
                double expected = Expected(xs[i], ys[i], op);
                double actual = values[i * Kernels.Count + op];
                bool equal = double.IsNaN(expected)
                    ? double.IsNaN(actual)
                    : BitConverter.DoubleToInt64Bits(expected) ==
                        BitConverter.DoubleToInt64Bits(actual);
                if (equal)
                    continue;
                Console.WriteLine(
                    $"({Text(xs[i])}, {Text(ys[i])}) op {op}: expected {Text(expected)} " +
                    $"but got {Text(actual)}");
                ++mismatches;
            }
        }
        Console.WriteLine($"mismatches {mismatches}");
    }
}
