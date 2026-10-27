// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ReciprocalIntrinsics.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: ReciprocalIntrinsics
// XMath.Rcp and XMath.Rsqrt of float and Half operands, for a different value per
// lane and for a uniform value (the scalar path of the CPU backend).
// Lane l computes with x = l + 1. The first lines are, per lane, Rcp(float),
// Rsqrt(float), Rcp(Half), Rsqrt(Half); the last four lines are the same results
// for the uniform value 4. Every result is printed multiplied by 100 and rounded,
// so that the Half results compare equal.
// Expected output (one value per line): 100 100 100 100, 50 71 50 71,
// 33 58 33 58, 25 50 25 50, then 25 50 25 50.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void ReciprocalIntrinsicsKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> output,
        float uniform)
    {
        float x = index + 1;
        Half xh = (Half)x;
        int o = index * 4;
        output[o + 0] = XMath.Rcp(x);
        output[o + 1] = XMath.Rsqrt(x);
        output[o + 2] = (float)XMath.Rcp(xh);
        output[o + 3] = (float)XMath.Rsqrt(xh);
        if (index != 0)
            return;
        Half uh = (Half)uniform;
        output[16] = XMath.Rcp(uniform);
        output[17] = XMath.Rsqrt(uniform);
        output[18] = (float)XMath.Rcp(uh);
        output[19] = (float)XMath.Rsqrt(uh);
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

        using var output = stream.Allocate1D<float>(20);
        float uniform = 4f;
        stream.Launch(
            (Index1D)4,
            index => Kernels.ReciprocalIntrinsicsKernel(index, output.View, uniform));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine((int)MathF.Round(v * 100f));
    }
}
