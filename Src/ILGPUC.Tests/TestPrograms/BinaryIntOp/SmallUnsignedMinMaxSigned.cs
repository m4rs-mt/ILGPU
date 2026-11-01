// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SmallUnsignedMinMaxSigned.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: SmallUnsignedMinMaxSigned
// Math and XMath Min and Max of byte and ushort values converted to sbyte and
// short, which extends the sign of the result: (sbyte)Math.Max(10, 200) is
// -56. The pairs of values cross the signed boundary in both directions. The
// results are compared with the results of .NET. The last line holds the
// results of the first lane, of 10 and 200 and of 10 and 40000.
// Expected output: mismatches 0, then 10 -56 10 -25536

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    internal const int NumResults = 4;

    public static void SmallUnsignedMinMaxSignedKernel(
        Index1D index,
        ArrayView1D<byte, Stride1D.Dense> bytes,
        ArrayView1D<ushort, Stride1D.Dense> ushorts,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        byte a = bytes[index * 2];
        byte b = bytes[index * 2 + 1];
        ushort x = ushorts[index * 2];
        ushort y = ushorts[index * 2 + 1];
        int offset = index * NumResults;
        output[offset + 0] = (sbyte)Math.Min(a, b);
        output[offset + 1] = (sbyte)XMath.Max(a, b);
        output[offset + 2] = (short)XMath.Min(x, y);
        output[offset + 3] = (short)Math.Max(x, y);
    }

    internal static int[] ComputeOnHost(byte a, byte b, ushort x, ushort y) =>
    [
        (sbyte)Math.Min(a, b),
        (sbyte)Math.Max(a, b),
        (short)Math.Min(x, y),
        (short)Math.Max(x, y),
    ];
}

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        // Pairs of values on both sides of the signed boundary, on it and
        // equal values
        byte[] bytes =
        [
            10, 200, 200, 10, 127, 128, 128, 127, 0, 255, 255, 0, 1, 254,
            129, 130, 5, 6, 255, 255, 128, 128, 100, 150, 250, 3, 0, 0,
            127, 255, 200, 9,
        ];
        ushort[] ushorts =
        [
            10, 40000, 40000, 10, 32767, 32768, 32768, 32767, 0, 65535, 65535,
            0, 1, 65534, 32769, 32770, 5, 6, 65535, 65535, 32768, 32768, 300,
            50000, 60000, 3, 0, 0, 32767, 65535, 40001, 9,
        ];
        int numLanes = bytes.Length / 2;

        using var a = stream.Allocate1D(bytes);
        using var b = stream.Allocate1D(ushorts);
        using var output = stream.Allocate1D<int>(numLanes * Kernels.NumResults);
        stream.Launch(
            (Index1D)numLanes,
            index => Kernels.SmallUnsignedMinMaxSignedKernel(
                index, a.View, b.View, output.View));
        stream.Synchronize();

        var values = output.GetAsArray1D();
        int mismatches = 0;
        for (int i = 0; i < numLanes; ++i)
        {
            var expected = Kernels.ComputeOnHost(
                bytes[i * 2], bytes[i * 2 + 1], ushorts[i * 2], ushorts[i * 2 + 1]);
            for (int j = 0; j < Kernels.NumResults; ++j)
            {
                if (values[i * Kernels.NumResults + j] != expected[j])
                {
                    ++mismatches;
                    Console.Error.WriteLine(
                        $"lane {i} result {j}: {values[i * Kernels.NumResults + j]} " +
                        $"instead of {expected[j]}");
                }
            }
        }
        Console.WriteLine($"mismatches {mismatches}");
        Console.WriteLine(string.Join(" ", values[..Kernels.NumResults]));
    }
}
