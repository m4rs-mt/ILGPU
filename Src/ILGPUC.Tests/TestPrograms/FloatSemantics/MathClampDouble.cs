// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MathClampDouble.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// Test program: MathClampDouble
// Math.Clamp(double, double, double) with per-lane bounds. .NET compares the value
// with the bounds: a NaN bound is ignored, and -0 and +0 compare equal, so the
// value is returned unchanged (unlike double.Clamp). Each line holds the result
// of one listed (value, min, max) triple. The kernel also clamps every triple
// of a grid of special values; the last line counts the results of all triples
// that differ from .NET. .NET throws if min > max; kernels cannot throw and
// return min, also for a NaN value (XMath.Clamp and the other Clamp functions
// return min only for a number and NaN for a NaN value). The last three listed
// triples have min > max.
// Expected output: see FloatSemanticsExecutionTests.
// MathClampDouble_ProducesCorrectOutput.

using System;
using System.Collections.Generic;
using System.Globalization;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void MathClampDoubleKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data,
        ArrayView1D<double, Stride1D.Dense> output)
    {
        output[index] = Math.Clamp(
            data[index * 3],
            data[index * 3 + 1],
            data[index * 3 + 2]);
    }
}

static class Program
{
    static double Expected(double value, double min, double max) =>
        min > max ? min : Math.Clamp(value, min, max);

    static string Format(double value) =>
        double.IsNaN(value) ? "nan" :
        double.IsPositiveInfinity(value) ? "inf" :
        double.IsNegativeInfinity(value) ? "-inf" :
        value == 0.0 && double.IsNegative(value) ? "-0" :
        value.ToString(CultureInfo.InvariantCulture);

    static void Main()
    {
        double nan = double.NaN;
        double inf = double.PositiveInfinity;
        double[] listed =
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
            -0.0, 0, 1,
            0, -0.0, 1,
            0, -1, -0.0,
            -0.0, -1, 0,
            0, 0, -0.0,
            -0.0, 0, -0.0,
            inf, 1, 3,
            -inf, 1, 3,
            2, -inf, inf,
            2, 3, 1,
            -2, 3, 1,
            5, 3, 1,
        ];
        double[] grid = [nan, -inf, -3, -1, -0.0, 0, 1, 2, 3, inf];
        var inputs = new List<double>(listed);
        foreach (double value in grid)
        {
            foreach (double min in grid)
            {
                foreach (double max in grid)
                    inputs.AddRange([value, min, max]);
            }
        }
        int count = inputs.Count / 3;

        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var data = stream.Allocate1D(inputs.ToArray());
        using var output = stream.Allocate1D<double>(count);
        stream.Launch(
            (Index1D)count,
            index => Kernels.MathClampDoubleKernel(index, data.View, output.View));
        stream.Synchronize();

        var values = output.GetAsArray1D();
        int mismatches = 0;
        for (int i = 0; i < count; i++)
        {
            double expected = Expected(
                inputs[i * 3], inputs[i * 3 + 1], inputs[i * 3 + 2]);
            double value = values[i];
            if (double.IsNaN(value) != double.IsNaN(expected) ||
                !double.IsNaN(value) &&
                BitConverter.DoubleToInt64Bits(value) !=
                    BitConverter.DoubleToInt64Bits(expected))
            {
                mismatches++;
            }
            if (i < listed.Length / 3)
                Console.WriteLine(Format(value));
        }
        Console.WriteLine($"mismatches {mismatches}");
    }
}
