// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NestedMinMax.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: NestedMinMax
// Nested MathF.Min/Max calls propagate a NaN from any operand to the result.
// Inputs: x = 1, NaN, y = 2 -> Min(Min(Max(x * 2, y), x + y), Max(y * 3, x - y))
// Expected output: 2 NaN

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void NestedMinMaxKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        ArrayView1D<float, Stride1D.Dense> output)
    {
        float x = data[index];
        float y = 2.0f;
        output[index] = MathF.Min(
            MathF.Min(MathF.Max(x * 2.0f, y), x + y),
            MathF.Max(y * 3.0f, x - y));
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

        using var data = stream.Allocate1D(new float[] { 1.0f, float.NaN });
        using var output = stream.Allocate1D<float>(2);
        stream.Launch((Index1D)2, index => Kernels.NestedMinMaxKernel(index, data.View, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}
