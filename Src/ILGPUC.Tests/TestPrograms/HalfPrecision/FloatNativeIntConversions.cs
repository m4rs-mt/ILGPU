// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FloatNativeIntConversions.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: FloatNativeIntConversions
// Conversions of single precision values to the native-sized integers nint and
// nuint (conv.i and conv.u) truncate like the host. Each lane prints (nint)x and
// (nuint)|x| of its value.
// Expected output: one line per value: 1 1, -1 1, 100 100, 65535 65535

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void FloatNativeIntKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        float value = data[index];
        output[index * 2] = (long)(nint)value;
        output[index * 2 + 1] = (long)(nuint)Math.Abs(value);
    }
}

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        float[] values = [1.9f, -1.9f, 100.5f, 65535.5f];
        using var data = stream.Allocate1D(values);
        using var output = stream.Allocate1D<long>(values.Length * 2);
        stream.Launch(
            (Index1D)values.Length,
            index => Kernels.FloatNativeIntKernel(index, data.View, output.View));
        stream.Synchronize();

        var result = output.GetAsArray1D();
        for (int i = 0; i < values.Length; i++)
            Console.WriteLine($"{result[i * 2]} {result[i * 2 + 1]}");
    }
}
