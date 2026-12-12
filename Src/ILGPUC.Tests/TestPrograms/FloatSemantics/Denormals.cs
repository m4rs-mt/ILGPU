// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Denormals.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// Test program: Denormals
// Multiplies a denormal input, computes a denormal product and adds two
// denormals, each of which is zero if the kernel flushes denormals to zero,
// and reports XMath.FlushToZero.
// Inputs: 1e-40 (denormal), 1e-30, 2^24, 1e-9
// Expected output: "kept" or "flushed" three times, then 1 if XMath.FlushToZero

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void DenormalsKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        ArrayView1D<float, Stride1D.Dense> output)
    {
        float denormal = data[0];
        output[0] = denormal * data[2];
        output[1] = data[1] * data[3];
        output[2] = denormal + denormal;
        output[3] = XMath.FlushToZero ? 1.0f : 0.0f;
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

        using var data = stream.Allocate1D(
            new float[] { 1e-40f, 1e-30f, 16777216f, 1e-9f });
        using var output = stream.Allocate1D<float>(4);
        stream.Launch(
            (Index1D)1,
            index => Kernels.DenormalsKernel(index, data.View, output.View));
        stream.Synchronize();

        var result = output.GetAsArray1D();
        for (int i = 0; i < 3; i++)
            Console.WriteLine(result[i] != 0.0f ? "kept" : "flushed");
        Console.WriteLine(result[3]);
    }
}
