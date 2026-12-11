// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ReciprocalIntrinsicsDouble.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: ReciprocalIntrinsicsDouble
// XMath.Rcp and XMath.Rsqrt of double operands, for a different value per lane
// and for a uniform value. Lane l computes with x = l + 1. The first lines are,
// per lane, Rcp(double) and Rsqrt(double); the last two lines are the same results
// for the uniform value 4. Every result is printed multiplied by 100 and rounded.
// Expected output (one value per line): 100 100, 50 71, 33 58, 25 50, then 25 50.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void ReciprocalIntrinsicsDoubleKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> output,
        float uniform)
    {
        float x = index + 1;
        double xd = x;
        int o = index * 2;
        output[o + 0] = (float)XMath.Rcp(xd);
        output[o + 1] = (float)XMath.Rsqrt(xd);
        if (index != 0)
            return;
        double ud = uniform;
        output[8] = (float)XMath.Rcp(ud);
        output[9] = (float)XMath.Rsqrt(ud);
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

        using var output = stream.Allocate1D<float>(10);
        float uniform = 4f;
        stream.Launch(
            (Index1D)4,
            index => Kernels.ReciprocalIntrinsicsDoubleKernel(index, output.View, uniform));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine((int)MathF.Round(v * 100f));
    }
}
