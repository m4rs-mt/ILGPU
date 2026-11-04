// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FloatClampDouble.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// Test program: FloatClampDouble
// double.Clamp and INumber<double>.Clamp with per-lane bounds. Each line holds
// double.Clamp and INumber<double>.Clamp of one (value, min, max) triple; the
// last line counts the results that differ from .NET. A NaN value or bound
// gives NaN, and -0 is less than +0, as in .NET. .NET throws if min > max;
// kernels cannot throw and return min, as Math.Clamp does in kernels. The
// last three triples have min > max, including min = +0 and max = -0, where
// .NET returns -0.
// Expected output: see FloatSemanticsExecutionTests.
// FloatClampDouble_ProducesCorrectOutput.

using System;
using System.Globalization;
using System.Numerics;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static T Clamp<T>(T value, T min, T max) where T : INumber<T> =>
        T.Clamp(value, min, max);

    public static void DoubleClampKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data,
        ArrayView1D<double, Stride1D.Dense> output)
    {
        double value = data[index * 3];
        double min = data[index * 3 + 1];
        double max = data[index * 3 + 2];
        output[index * 2] = double.Clamp(value, min, max);
        output[index * 2 + 1] = Clamp(value, min, max);
    }
}

static class Program
{
    static double Expected(double value, double min, double max) =>
        min > max || BitConverter.DoubleToInt64Bits(min) == 0 &&
            BitConverter.DoubleToInt64Bits(max) == long.MinValue
            ? min
            : double.Clamp(value, min, max);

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
        double[] inputs =
        [
            5, 1, 3,
            0, 1, 3,
            2, 1, 3,
            nan, 1, 3,
            2, nan, 3,
            2, 1, nan,
            -0.0, 0, 1,
            0, -0.0, 1,
            0, -1, -0.0,
            -0.0, -1, 0,
            0, -0.0, -0.0,
            -0.0, 0, 0,
            inf, 1, 3,
            -inf, 1, 3,
            2, -inf, inf,
            -inf, -inf, inf,
            2, 3, 1,
            -2, 3, 1,
            0, 0, -0.0,
        ];
        int count = inputs.Length / 3;

        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var data = stream.Allocate1D(inputs);
        using var output = stream.Allocate1D<double>(count * 2);
        stream.Launch(
            (Index1D)count,
            index => Kernels.DoubleClampKernel(index, data.View, output.View));
        stream.Synchronize();

        var values = output.GetAsArray1D();
        int mismatches = 0;
        for (int i = 0; i < count; i++)
        {
            double expected = Expected(
                inputs[i * 3], inputs[i * 3 + 1], inputs[i * 3 + 2]);
            var line = new string[2];
            for (int j = 0; j < 2; j++)
            {
                double value = values[i * 2 + j];
                if (double.IsNaN(value) != double.IsNaN(expected) ||
                    !double.IsNaN(value) &&
                    BitConverter.DoubleToInt64Bits(value) !=
                        BitConverter.DoubleToInt64Bits(expected))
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
