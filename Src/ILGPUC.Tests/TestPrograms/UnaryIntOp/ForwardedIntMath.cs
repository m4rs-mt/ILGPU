// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ForwardedIntMath.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: ForwardedIntMath
// Integer methods that call a remapped Math method: int.Clamp, long.Clamp,
// uint.Clamp and byte.Clamp call Math.Clamp, int.Sign, long.Sign and short.Sign
// call Math.Sign, and INumber<int>.Clamp and INumber<int>.Sign are int.Clamp and
// int.Sign. The bounds are kernel parameters, so that the checks of Math.Clamp
// are not folded. Each line holds the results of one input; the last line counts
// the values that differ from .NET.
// Expected output: see UnaryIntOpExecutionTests.ForwardedIntMath_ProducesCorrectOutput.

using System;
using System.Numerics;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Count = 9;

    public static T Clamp<T>(T value, T min, T max) where T : INumber<T> =>
        T.Clamp(value, min, max);

    public static int Sign<T>(T value) where T : INumber<T> => T.Sign(value);

    public static void ForwardedIntMathKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<long, Stride1D.Dense> output,
        int min,
        int max)
    {
        int x = data[index];
        output[index * Count + 0] = int.Clamp(x, min, max);
        output[index * Count + 1] = long.Clamp(x, min, max);
        output[index * Count + 2] = uint.Clamp((uint)x, (uint)min, (uint)max);
        output[index * Count + 3] = byte.Clamp((byte)x, (byte)min, (byte)max);
        output[index * Count + 4] = Clamp(x, min, max);
        output[index * Count + 5] = int.Sign(x);
        output[index * Count + 6] = long.Sign((long)x * 3);
        output[index * Count + 7] = short.Sign((short)x);
        output[index * Count + 8] = Sign(x);
    }
}

static class Program
{
    static long[] Expected(int x, int min, int max) =>
    [
        int.Clamp(x, min, max),
        long.Clamp(x, min, max),
        uint.Clamp((uint)x, (uint)min, (uint)max),
        byte.Clamp((byte)x, (byte)min, (byte)max),
        Kernels.Clamp(x, min, max),
        int.Sign(x),
        long.Sign((long)x * 3),
        short.Sign((short)x),
        Kernels.Sign(x),
    ];

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        int[] inputs = [-5, 0, 2, 3, 7, 10, 12, 300, int.MinValue, int.MaxValue];
        const int Min = 2;
        const int Max = 10;
        using var data = stream.Allocate1D(inputs);
        using var output = stream.Allocate1D<long>(inputs.Length * Kernels.Count);
        stream.Launch(
            (Index1D)inputs.Length,
            index => Kernels.ForwardedIntMathKernel(
                index, data.View, output.View, Min, Max));
        stream.Synchronize();

        var values = output.GetAsArray1D();
        int mismatches = 0;
        for (int i = 0; i < inputs.Length; i++)
        {
            var expected = Expected(inputs[i], Min, Max);
            var line = new string[Kernels.Count];
            for (int j = 0; j < Kernels.Count; j++)
            {
                long value = values[i * Kernels.Count + j];
                if (value != expected[j])
                    mismatches++;
                line[j] = value.ToString();
            }
            Console.WriteLine(string.Join(" ", line));
        }
        Console.WriteLine($"mismatches {mismatches}");
    }
}
