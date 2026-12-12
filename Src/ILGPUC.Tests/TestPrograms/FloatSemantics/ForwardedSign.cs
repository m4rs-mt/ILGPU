// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ForwardedSign.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: ForwardedSign
// Library methods that call a remapped method: MathF.Sign and float.Sign call
// Math.Sign, INumber<float>.Sign is float.Sign, float.IsOddInteger calls
// float.IsInteger, and float.Truncate and float.Round call MathF.Truncate and
// MathF.Round. Each line holds MathF.Sign, float.Sign, INumber<float>.Sign,
// Math.Sign, float.IsOddInteger and the bits of float.Truncate and float.Round
// of one input; the last line counts the values that differ from .NET. There
// are no subnormal inputs, as Metal flushes them to zero, and no NaN input, as
// Math.Sign throws an ArithmeticException for NaN on the host, while the kernels
// return 0 (XMath.Sign).
// Expected output: see FloatSemanticsExecutionTests.ForwardedSign_ProducesCorrectOutput.

using System;
using System.Globalization;
using System.Numerics;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Count = 7;

    public static int Sign<T>(T value) where T : INumber<T> => T.Sign(value);

    public static void ForwardedSignKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        float x = data[index];
        output[index * Count + 0] = MathF.Sign(x);
        output[index * Count + 1] = float.Sign(x);
        output[index * Count + 2] = Sign(x);
        output[index * Count + 3] = Math.Sign(x);
        output[index * Count + 4] = float.IsOddInteger(x) ? 1 : 0;
        output[index * Count + 5] = BitConverter.SingleToInt32Bits(float.Truncate(x));
        output[index * Count + 6] = BitConverter.SingleToInt32Bits(float.Round(x));
    }
}

static class Program
{
    static int[] Expected(float x) =>
    [
        MathF.Sign(x),
        float.Sign(x),
        Kernels.Sign(x),
        Math.Sign(x),
        float.IsOddInteger(x) ? 1 : 0,
        BitConverter.SingleToInt32Bits(float.Truncate(x)),
        BitConverter.SingleToInt32Bits(float.Round(x)),
    ];

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        float[] inputs =
        [
            -2.5f, -0.0f, 0.0f, 3.0f, 4.0f, -3.0f, 2.5f, float.NegativeInfinity,
            float.PositiveInfinity, 0.5f, -1.5f, 16777215.0f,
        ];
        using var data = stream.Allocate1D(inputs);
        using var output = stream.Allocate1D<int>(inputs.Length * Kernels.Count);
        stream.Launch(
            (Index1D)inputs.Length,
            index => Kernels.ForwardedSignKernel(index, data.View, output.View));
        stream.Synchronize();

        var values = output.GetAsArray1D();
        int mismatches = 0;
        for (int i = 0; i < inputs.Length; i++)
        {
            var expected = Expected(inputs[i]);
            var line = new string[Kernels.Count];
            for (int j = 0; j < Kernels.Count; j++)
            {
                int value = values[i * Kernels.Count + j];
                if (value != expected[j])
                    mismatches++;
                line[j] = j >= Kernels.Count - 2
                    ? value.ToString("X8", CultureInfo.InvariantCulture)
                    : value.ToString(CultureInfo.InvariantCulture);
            }
            Console.WriteLine(string.Join(" ", line));
        }
        Console.WriteLine($"mismatches {mismatches}");
    }
}
