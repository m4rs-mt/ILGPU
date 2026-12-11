// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Fast32BitOnly.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: Fast32BitOnly
// Double arithmetic compiled with MathMode.Fast32BitOnly runs in float. The inputs
// 2^24, 1 and 1 sum to 2^24 + 2 in double, which a float holds exactly, while float
// arithmetic rounds each partial sum 2^24 + 1 back to 2^24 (halfway cases round to
// even), so only the demoted sum differs from the double sum.
// Expected output: 16777216 16777216 16777216 16777216

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void Fast32BitOnlyKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        ArrayView1D<float, Stride1D.Dense> output)
    {
        double a = data[0];
        double b = data[1];
        double c = data[2];
        output[index] = (float)((a + b) + c);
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

        using var data = stream.Allocate1D(new float[] { 16777216.0f, 1.0f, 1.0f });
        using var output = stream.Allocate1D<float>(4);
        stream.Launch(
            (Index1D)4,
            index => Kernels.Fast32BitOnlyKernel(index, data.View, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}
