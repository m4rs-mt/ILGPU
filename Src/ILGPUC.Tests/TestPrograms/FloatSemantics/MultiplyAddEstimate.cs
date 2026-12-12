// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MultiplyAddEstimate.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// Test program: MultiplyAddEstimate
// float.MultiplyAddEstimate and float.Lerp, which calls it, on per-lane operands
// and with a uniform multiplier of 3. Each lane prints
// MultiplyAddEstimate(a, b, c), Lerp(a, b, c) and MultiplyAddEstimate(a, 3, c).
// All results are exact, whether the multiply-add is fused or not.
// Expected output: 10 6 10, -1 -4 2.5, -2.75 -0.625 -4.25, 5.5 3 3.5

using System;
using System.Globalization;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void MultiplyAddEstimateKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> a,
        ArrayView1D<float, Stride1D.Dense> b,
        ArrayView1D<float, Stride1D.Dense> c,
        ArrayView1D<float, Stride1D.Dense> output,
        float uniform)
    {
        output[index * 3 + 0] = float.MultiplyAddEstimate(a[index], b[index], c[index]);
        output[index * 3 + 1] = float.Lerp(a[index], b[index], c[index]);
        output[index * 3 + 2] = float.MultiplyAddEstimate(a[index], uniform, c[index]);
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

        using var a = stream.Allocate1D(new float[] { 2, 0.5f, -1.5f, 1 });
        using var b = stream.Allocate1D(new float[] { 3, -4, 2, 5 });
        using var c = stream.Allocate1D(new float[] { 4, 1, 0.25f, 0.5f });
        using var output = stream.Allocate1D<float>(a.Length * 3);
        stream.Launch(
            (Index1D)(int)a.Length,
            index => Kernels.MultiplyAddEstimateKernel(
                index, a.View, b.View, c.View, output.View, 3f));
        stream.Synchronize();

        var results = output.GetAsArray1D();
        for (int i = 0; i < results.Length; i += 3)
        {
            Console.WriteLine(string.Join(
                " ",
                results[i].ToString(CultureInfo.InvariantCulture),
                results[i + 1].ToString(CultureInfo.InvariantCulture),
                results[i + 2].ToString(CultureInfo.InvariantCulture)));
        }
    }
}
