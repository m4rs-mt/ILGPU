// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SignedZeroMinMax.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: SignedZeroMinMax
// Float min and max order -0 below +0 like .NET, whichever operand holds which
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

    public static void SignedZeroMinMaxKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> x,
        ArrayView1D<float, Stride1D.Dense> y,
        ArrayView1D<float, Stride1D.Dense> output,
        float negativeZero,
        float positiveZero)
    {
        float a = x[index];
        float b = y[index];
        int i = index * Count;
        output[i + 0] = Math.Max(a, b);
        output[i + 1] = Math.Min(a, b);
        output[i + 2] = MathF.Max(a, b);
        output[i + 3] = MathF.Min(a, b);
        output[i + 4] = float.Max(a, b);
        output[i + 5] = float.Min(a, b);
        output[i + 6] = XMath.Max(a, b);
        output[i + 7] = XMath.Min(a, b);
        output[i + 8] = float.MaxNumber(a, b);
        output[i + 9] = float.MinNumber(a, b);
        output[i + 10] = float.MaxMagnitude(a, b);
        output[i + 11] = float.MinMagnitude(a, b);
        output[i + 12] = Math.Max(a, negativeZero);
        output[i + 13] = Math.Max(negativeZero, a);
        output[i + 14] = Math.Min(a, positiveZero);
        output[i + 15] = Math.Min(positiveZero, a);
    }
}

static class Program
{
    static string Text(float value) =>
        float.IsNaN(value) ? "nan"
        : value == 0 ? (float.IsNegative(value) ? "-0" : "+0")
        : value.ToString("R", CultureInfo.InvariantCulture);

    static float Expected(float a, float b, int op) => op switch
    {
        0 => Math.Max(a, b),
        1 => Math.Min(a, b),
        2 => MathF.Max(a, b),
        3 => MathF.Min(a, b),
        4 => float.Max(a, b),
        5 => float.Min(a, b),
        6 => Math.Max(a, b),
        7 => Math.Min(a, b),
        8 => float.MaxNumber(a, b),
        9 => float.MinNumber(a, b),
        10 => float.MaxMagnitude(a, b),
        11 => float.MinMagnitude(a, b),
        12 => Math.Max(a, -0f),
        13 => Math.Max(-0f, a),
        14 => Math.Min(a, 0f),
        _ => Math.Min(0f, a),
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

        using var xBuffer = stream.Allocate1D(xs);
        using var yBuffer = stream.Allocate1D(ys);
        using var output = stream.Allocate1D<float>(xs.Length * Kernels.Count);
        stream.Launch(
            (Index1D)xs.Length,
            index => Kernels.SignedZeroMinMaxKernel(
                index, xBuffer.View, yBuffer.View, output.View, -0f, 0f));
        stream.Synchronize();

        var values = output.GetAsArray1D();
        int mismatches = 0;
        for (int i = 0; i < xs.Length; ++i)
        {
            for (int op = 0; op < Kernels.Count; ++op)
            {
                float expected = Expected(xs[i], ys[i], op);
                float actual = values[i * Kernels.Count + op];
                bool equal = float.IsNaN(expected)
                    ? float.IsNaN(actual)
                    : BitConverter.SingleToInt32Bits(expected) ==
                        BitConverter.SingleToInt32Bits(actual);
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
