// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MathClamp.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// Test program: MathClamp
// Math.Clamp(float, float, float) with per-lane bounds. .NET compares the value
// with the bounds: a NaN bound is ignored, and -0 and +0 compare equal, so the
// value is returned unchanged (unlike float.Clamp). Each line holds the result
// of one listed (value, min, max) triple. The kernel also clamps every triple
// of a grid of special values; the last line counts the results of all triples
// that differ from .NET. .NET throws if min > max; kernels cannot throw and
// return min, also for a NaN value (XMath.Clamp and the other Clamp functions
// return min only for a number and NaN for a NaN value). The last three listed
// triples have min > max.
// Expected output: see FloatSemanticsExecutionTests.
// MathClamp_ProducesCorrectOutput.

using System;
using System.Collections.Generic;
using System.Globalization;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void MathClampKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        ArrayView1D<float, Stride1D.Dense> output)
    {
        output[index] = Math.Clamp(
            data[index * 3],
            data[index * 3 + 1],
            data[index * 3 + 2]);
    }
}

static class Program
{
    static float Expected(float value, float min, float max) =>
        min > max ? min : Math.Clamp(value, min, max);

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
        float[] listed =
        [
            5, 1, 3,
            0, 1, 3,
            2, 1, 3,
            nan, 1, 3,
            2, nan, 3,
            2, 1, nan,
            5, nan, 3,
            0, 1, nan,
            nan, nan, nan,
            -0.0f, 0, 1,
            0, -0.0f, 1,
            0, -1, -0.0f,
            -0.0f, -1, 0,
            0, 0, -0.0f,
            -0.0f, 0, -0.0f,
            inf, 1, 3,
            -inf, 1, 3,
            2, -inf, inf,
            2, 3, 1,
            -2, 3, 1,
            5, 3, 1,
        ];
        float[] grid = [nan, -inf, -3, -1, -0.0f, 0, 1, 2, 3, inf];
        var inputs = new List<float>(listed);
        foreach (float value in grid)
        {
            foreach (float min in grid)
            {
                foreach (float max in grid)
                    inputs.AddRange([value, min, max]);
            }
        }
        int count = inputs.Count / 3;

        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var data = stream.Allocate1D(inputs.ToArray());
        using var output = stream.Allocate1D<float>(count);
        stream.Launch(
            (Index1D)count,
            index => Kernels.MathClampKernel(index, data.View, output.View));
        stream.Synchronize();

        var values = output.GetAsArray1D();
        int mismatches = 0;
        for (int i = 0; i < count; i++)
        {
            float expected = Expected(
                inputs[i * 3], inputs[i * 3 + 1], inputs[i * 3 + 2]);
            float value = values[i];
            if (float.IsNaN(value) != float.IsNaN(expected) ||
                !float.IsNaN(value) &&
                BitConverter.SingleToInt32Bits(value) !=
                    BitConverter.SingleToInt32Bits(expected))
            {
                mismatches++;
            }
            if (i < listed.Length / 3)
                Console.WriteLine(Format(value));
        }
        Console.WriteLine($"mismatches {mismatches}");
    }
}
