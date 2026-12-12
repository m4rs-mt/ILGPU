// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SmallUnsignedMinMax.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: SmallUnsignedMinMax
// Math and XMath Min, Max and Clamp of byte and ushort values compare
// unsigned: values with the top bit set are large, not negative. The pairs of
// values cross the signed boundary in both directions, and the results are
// stored as int as well as back into byte and ushort arrays. They are
// compared with the results of .NET. The last line holds the results of the
// first lane, Min, Max and Clamp of 10 and 200 and of 10 and 40000.
// Expected output: mismatches 0, then 10 200 10 200 200 10 10 40000 10 40000 40000 10 10 40000

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    internal const int NumResults = 14;

    public static void SmallUnsignedMinMaxKernel(
        Index1D index,
        ArrayView1D<byte, Stride1D.Dense> bytes,
        ArrayView1D<ushort, Stride1D.Dense> ushorts,
        ArrayView1D<int, Stride1D.Dense> output,
        ArrayView1D<byte, Stride1D.Dense> byteOutput,
        ArrayView1D<ushort, Stride1D.Dense> ushortOutput)
    {
        byte a = bytes[index * 2];
        byte b = bytes[index * 2 + 1];
        ushort x = ushorts[index * 2];
        ushort y = ushorts[index * 2 + 1];
        int offset = index * NumResults;
        output[offset + 0] = Math.Min(a, b);
        output[offset + 1] = Math.Max(a, b);
        output[offset + 2] = XMath.Min(b, a);
        output[offset + 3] = XMath.Max(b, a);
        output[offset + 4] = Math.Clamp(b, (byte)10, (byte)200);
        output[offset + 5] = XMath.Clamp(a, (byte)10, (byte)200);
        output[offset + 6] = Math.Min(x, y);
        output[offset + 7] = Math.Max(x, y);
        output[offset + 8] = XMath.Min(y, x);
        output[offset + 9] = XMath.Max(y, x);
        output[offset + 10] = Math.Clamp(y, (ushort)10, (ushort)40000);
        output[offset + 11] = XMath.Clamp(x, (ushort)10, (ushort)40000);
        byteOutput[index] = Math.Min(a, b);
        ushortOutput[index] = Math.Max(x, y);
        output[offset + 12] = byteOutput[index];
        output[offset + 13] = ushortOutput[index];
    }

    internal static int[] ComputeOnHost(byte a, byte b, ushort x, ushort y) =>
    [
        Math.Min(a, b),
        Math.Max(a, b),
        Math.Min(b, a),
        Math.Max(b, a),
        Math.Clamp(b, (byte)10, (byte)200),
        Math.Clamp(a, (byte)10, (byte)200),
        Math.Min(x, y),
        Math.Max(x, y),
        Math.Min(y, x),
        Math.Max(y, x),
        Math.Clamp(y, (ushort)10, (ushort)40000),
        Math.Clamp(x, (ushort)10, (ushort)40000),
        Math.Min(a, b),
        Math.Max(x, y),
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
        using var byteOutput = stream.Allocate1D<byte>(numLanes);
        using var ushortOutput = stream.Allocate1D<ushort>(numLanes);
        stream.Launch(
            (Index1D)numLanes,
            index => Kernels.SmallUnsignedMinMaxKernel(
                index, a.View, b.View, output.View, byteOutput.View, ushortOutput.View));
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
