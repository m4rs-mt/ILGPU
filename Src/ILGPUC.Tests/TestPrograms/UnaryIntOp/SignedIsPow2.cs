// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SignedIsPow2.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: SignedIsPow2
// BitOperations.IsPow2 and the IsPow2 methods of the signed integer types are
// false for negative values, including negated powers of two. Each line holds
// BitOperations.IsPow2 of the int, long and nint values and int.IsPow2,
// long.IsPow2, short.IsPow2 and sbyte.IsPow2 of one input; the inputs are long
// values, and the int, short and sbyte variants take the input narrowed to their
// type, so that the powers of two above the 32-bit range narrow to 0 and the long
// variants see them whole. The last line counts the values that differ from .NET.
// Expected output: see UnaryIntOpExecutionTests.SignedIsPow2_ProducesCorrectOutput.

using System;
using System.Numerics;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Count = 7;

    public static void SignedIsPow2Kernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        long l = data[index];
        int x = (int)l;
        output[index * Count + 0] = BitOperations.IsPow2(x) ? 1 : 0;
        output[index * Count + 1] = BitOperations.IsPow2(l) ? 1 : 0;
        output[index * Count + 2] = BitOperations.IsPow2((nint)l) ? 1 : 0;
        output[index * Count + 3] = int.IsPow2(x) ? 1 : 0;
        output[index * Count + 4] = long.IsPow2(l) ? 1 : 0;
        output[index * Count + 5] = short.IsPow2((short)x) ? 1 : 0;
        output[index * Count + 6] = sbyte.IsPow2((sbyte)x) ? 1 : 0;
    }
}

static class Program
{
    static int[] Expected(long l)
    {
        int x = (int)l;
        return
        [
            BitOperations.IsPow2(x) ? 1 : 0,
            BitOperations.IsPow2(l) ? 1 : 0,
            BitOperations.IsPow2((nint)l) ? 1 : 0,
            int.IsPow2(x) ? 1 : 0,
            long.IsPow2(l) ? 1 : 0,
            short.IsPow2((short)x) ? 1 : 0,
            sbyte.IsPow2((sbyte)x) ? 1 : 0,
        ];
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        long[] inputs =
        [
            0, 1, 4, 6, -1, -4, -64, 64, int.MinValue,
            1L << 40, -(1L << 40), long.MinValue,
        ];
        using var data = stream.Allocate1D(inputs);
        using var output = stream.Allocate1D<int>(inputs.Length * Kernels.Count);
        stream.Launch(
            (Index1D)inputs.Length,
            index => Kernels.SignedIsPow2Kernel(index, data.View, output.View));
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
                line[j] = value.ToString();
            }
            Console.WriteLine(string.Join(" ", line));
        }
        Console.WriteLine($"mismatches {mismatches}");
    }
}
