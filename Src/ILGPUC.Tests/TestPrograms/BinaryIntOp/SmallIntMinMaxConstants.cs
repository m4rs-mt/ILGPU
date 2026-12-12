// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SmallIntMinMaxConstants.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: SmallIntMinMaxConstants
// Math and XMath Min, Max and Clamp of sbyte, short, byte and ushort values
// with constant bounds on either side, including negative bounds, the minimum
// values and unsigned bounds above the signed range, compared with the
// results of .NET. The last line holds the results of the first lane, whose
// values are the minimum values of the types.
// Expected output: mismatches 0, then -128 -50 -10 -32768 1000 -300 0 50 50 0 300 300 -128 -32768

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    internal const int NumResults = 14;

    public static void SmallIntMinMaxConstantsKernel(
        Index1D index,
        ArrayView1D<sbyte, Stride1D.Dense> sbytes,
        ArrayView1D<short, Stride1D.Dense> shorts,
        ArrayView1D<byte, Stride1D.Dense> bytes,
        ArrayView1D<ushort, Stride1D.Dense> ushorts,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        sbyte s = sbytes[index];
        short h = shorts[index];
        byte b = bytes[index];
        ushort u = ushorts[index];
        int offset = index * NumResults;
        output[offset + 0] = Math.Min(s, (sbyte)50);
        output[offset + 1] = XMath.Max((sbyte)-50, s);
        output[offset + 2] = Math.Clamp(s, (sbyte)-10, (sbyte)50);
        output[offset + 3] = XMath.Min(h, (short)-1000);
        output[offset + 4] = Math.Max((short)1000, h);
        output[offset + 5] = XMath.Clamp(h, (short)-300, (short)200);
        output[offset + 6] = Math.Min(b, (byte)200);
        output[offset + 7] = XMath.Max((byte)50, b);
        output[offset + 8] = Math.Clamp(b, (byte)50, (byte)200);
        output[offset + 9] = XMath.Min(u, (ushort)40000);
        output[offset + 10] = Math.Max((ushort)300, u);
        output[offset + 11] = XMath.Clamp(u, (ushort)300, (ushort)40000);
        output[offset + 12] = Math.Min(s, sbyte.MinValue);
        output[offset + 13] = XMath.Max(h, short.MinValue);
    }

    internal static int[] ComputeOnHost(sbyte s, short h, byte b, ushort u) =>
    [
        Math.Min(s, (sbyte)50),
        Math.Max((sbyte)-50, s),
        Math.Clamp(s, (sbyte)-10, (sbyte)50),
        Math.Min(h, (short)-1000),
        Math.Max((short)1000, h),
        Math.Clamp(h, (short)-300, (short)200),
        Math.Min(b, (byte)200),
        Math.Max((byte)50, b),
        Math.Clamp(b, (byte)50, (byte)200),
        Math.Min(u, (ushort)40000),
        Math.Max((ushort)300, u),
        Math.Clamp(u, (ushort)300, (ushort)40000),
        Math.Min(s, sbyte.MinValue),
        Math.Max(h, short.MinValue),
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

        // Values around every bound, and the minimum and maximum values
        sbyte[] sbytes =
        [
            -128, -127, -51, -50, -49, -11, -10, -9, -1, 0, 1, 49, 50, 51, 127, 5,
        ];
        short[] shorts =
        [
            -32768, -1001, -1000, -999, -301, -300, -299, -1, 0, 199, 200, 201,
            999, 1000, 1001, 32767,
        ];
        byte[] bytes =
        [
            0, 1, 49, 50, 51, 100, 127, 128, 129, 199, 200, 201, 254, 255, 10, 150,
        ];
        ushort[] ushorts =
        [
            0, 1, 299, 300, 301, 1000, 32767, 32768, 32769, 39999, 40000, 40001,
            50000, 65534, 65535, 2,
        ];
        int numLanes = sbytes.Length;

        using var a = stream.Allocate1D(sbytes);
        using var b = stream.Allocate1D(shorts);
        using var c = stream.Allocate1D(bytes);
        using var d = stream.Allocate1D(ushorts);
        using var output = stream.Allocate1D<int>(numLanes * Kernels.NumResults);
        stream.Launch(
            (Index1D)numLanes,
            index => Kernels.SmallIntMinMaxConstantsKernel(
                index, a.View, b.View, c.View, d.View, output.View));
        stream.Synchronize();

        var values = output.GetAsArray1D();
        int mismatches = 0;
        for (int i = 0; i < numLanes; ++i)
        {
            var expected = Kernels.ComputeOnHost(sbytes[i], shorts[i], bytes[i], ushorts[i]);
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
