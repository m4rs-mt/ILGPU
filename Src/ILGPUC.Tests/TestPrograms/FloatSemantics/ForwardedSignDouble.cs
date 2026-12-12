// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ForwardedSignDouble.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: ForwardedSignDouble
// Library methods that call a remapped method, on doubles: double.Sign calls
// Math.Sign, INumber<double>.Sign is double.Sign, double.IsOddInteger calls
// double.IsInteger, and double.Truncate and double.Round call Math.Truncate and
// Math.Round. Each line holds double.Sign, INumber<double>.Sign, Math.Sign,
// double.IsOddInteger and the bits of double.Truncate and double.Round of one
// input; the last line counts the values that differ from .NET.
// Expected output: see
// FloatSemanticsExecutionTests.ForwardedSignDouble_ProducesCorrectOutput.

using System;
using System.Globalization;
using System.Numerics;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Count = 6;

    public static int Sign<T>(T value) where T : INumber<T> => T.Sign(value);

    public static void ForwardedSignDoubleKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        double x = data[index];
        output[index * Count + 0] = double.Sign(x);
        output[index * Count + 1] = Sign(x);
        output[index * Count + 2] = Math.Sign(x);
        output[index * Count + 3] = double.IsOddInteger(x) ? 1 : 0;
        output[index * Count + 4] = BitConverter.DoubleToInt64Bits(double.Truncate(x));
        output[index * Count + 5] = BitConverter.DoubleToInt64Bits(double.Round(x));
    }
}

static class Program
{
    static long[] Expected(double x) =>
    [
        double.Sign(x),
        Kernels.Sign(x),
        Math.Sign(x),
        double.IsOddInteger(x) ? 1 : 0,
        BitConverter.DoubleToInt64Bits(double.Truncate(x)),
        BitConverter.DoubleToInt64Bits(double.Round(x)),
    ];

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        double[] inputs =
        [
            -2.5, -0.0, 0.0, 3.0, 4.0, -3.0, 2.5, double.NegativeInfinity,
            double.PositiveInfinity, double.Epsilon, -double.Epsilon, 9007199254740991.0,
        ];
        using var data = stream.Allocate1D(inputs);
        using var output = stream.Allocate1D<long>(inputs.Length * Kernels.Count);
        stream.Launch(
            (Index1D)inputs.Length,
            index => Kernels.ForwardedSignDoubleKernel(index, data.View, output.View));
        stream.Synchronize();

        var values = output.GetAsArray1D();
        int mismatches = 0;
        for (int i = 0; i < inputs.Length; i++)
        {
            var expected = Expected(inputs[i]);
            var line = new string[Kernels.Count];
            for (int j = 0; j < Kernels.Count; j++)
            {
                long value = values[i * Kernels.Count + j];
                if (value != expected[j])
                    mismatches++;
                line[j] = j >= Kernels.Count - 2
                    ? value.ToString("X16", CultureInfo.InvariantCulture)
                    : value.ToString(CultureInfo.InvariantCulture);
            }
            Console.WriteLine(string.Join(" ", line));
        }
        Console.WriteLine($"mismatches {mismatches}");
    }
}
