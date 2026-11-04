// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FloatClampNative.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// Test program: FloatClampNative
// float.ClampNative with per-lane bounds. Each line holds float.ClampNative and
// float.Clamp of one (value, min, max) triple; the last line counts the
// results that differ from the kernel rule below. .NET leaves the results for
// NaN and signed zeros to the platform (on the host, MinNative(MaxNative(value,
// min), max) may ignore a NaN value or bound) and throws if min > max. Kernels
// give the results of float.Clamp: a NaN value or bound gives NaN, and min > max
// gives min, as Math.Clamp does in kernels. The last two triples have min > max.
// FloatClampNativeDouble has the triples with signed zeros.
// Expected output: see FloatSemanticsExecutionTests.
// FloatClampNative_ProducesCorrectOutput.

using System;
using System.Globalization;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void FloatClampNativeKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        ArrayView1D<float, Stride1D.Dense> output)
    {
        float value = data[index * 3];
        float min = data[index * 3 + 1];
        float max = data[index * 3 + 2];
        output[index * 2] = float.ClampNative(value, min, max);
        output[index * 2 + 1] = float.Clamp(value, min, max);
    }
}

static class Program
{
    static float Expected(float value, float min, float max) =>
        min > max ? min : float.Clamp(value, min, max);

    static string Format(float value) =>
        float.IsNaN(value) ? "nan" :
        float.IsPositiveInfinity(value) ? "inf" :
        float.IsNegativeInfinity(value) ? "-inf" :
        value == 0.0f && float.IsNegative(value) ? "-0" :
        value.ToString(CultureInfo.InvariantCulture);

    static void Main()
    {
        float nan = float.NaN;
        float inf = float.PositiveInfinity;
        float[] inputs =
        [
            5, 1, 3,
            0, 1, 3,
            2, 1, 3,
            nan, 1, 3,
            2, nan, 3,
            2, 1, nan,
            inf, 1, 3,
            -inf, 1, 3,
            2, -inf, inf,
            -inf, -inf, inf,
            2, 3, 1,
            -2, 3, 1,
        ];
        int count = inputs.Length / 3;

        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var data = stream.Allocate1D(inputs);
        using var output = stream.Allocate1D<float>(count * 2);
        stream.Launch(
            (Index1D)count,
            index => Kernels.FloatClampNativeKernel(index, data.View, output.View));
        stream.Synchronize();

        var values = output.GetAsArray1D();
        int mismatches = 0;
        for (int i = 0; i < count; i++)
        {
            float expected = Expected(
                inputs[i * 3], inputs[i * 3 + 1], inputs[i * 3 + 2]);
            var line = new string[2];
            for (int j = 0; j < 2; j++)
            {
                float value = values[i * 2 + j];
                if (float.IsNaN(value) != float.IsNaN(expected) ||
                    !float.IsNaN(value) &&
                    BitConverter.SingleToInt32Bits(value) !=
                        BitConverter.SingleToInt32Bits(expected))
                {
                    mismatches++;
                }
                line[j] = Format(value);
            }
            Console.WriteLine(string.Join(" ", line));
        }
        Console.WriteLine($"mismatches {mismatches}");
    }
}
