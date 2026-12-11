// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FusedMultiplyAdd.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: FusedMultiplyAdd
// MathF.FusedMultiplyAdd rounds once on per-lane, uniform and mixed operands,
// like the fma functions of the GPU backends. The lane operand is
// a = 1 + k * 2^-12, so that a * a = 1 + k * 2^-11 + k^2 * 2^-24 is not exactly
// representable in single precision for odd k, and a separately rounded
// product would lose k^2 * 2^-24. XMath.IsOddInteger, XMath.Exp2, MathF.Atan2
// and the logarithm to a base are evaluated on lanes mixed with uniform values.
// The fused results are printed scaled by 2^24; the others are scaled by 1000.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    internal const int NumResults = 11;

    internal static long Scale(float value) =>
        (long)(value * 1000.0f + (value < 0.0f ? -0.5f : 0.5f));

    public static void FusedMultiplyAddKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> a,
        ArrayView1D<float, Stride1D.Dense> c,
        ArrayView1D<float, Stride1D.Dense> v,
        ArrayView1D<float, Stride1D.Dense> w,
        ArrayView1D<float, Stride1D.Dense> bases,
        ArrayView1D<long, Stride1D.Dense> output,
        float uniformA,
        float uniformC,
        float uniformV,
        float uniformBase)
    {
        int o = index * NumResults;
        output[o + 0] = (long)(MathF.FusedMultiplyAdd(a[index], a[index], c[index]) * 16777216.0f);
        output[o + 1] = (long)(MathF.FusedMultiplyAdd(uniformA, uniformA, uniformC) * 16777216.0f);
        output[o + 2] = (long)(MathF.FusedMultiplyAdd(a[index], a[index], uniformC) * 16777216.0f);
        output[o + 3] = XMath.IsOddInteger(v[index]) ? 1 : 0;
        output[o + 4] = Scale(XMath.Exp2(v[index]));
        output[o + 5] = Scale(MathF.Atan2(v[index], w[index]));
        output[o + 6] = Scale(MathF.Atan2(v[index], uniformV));
        output[o + 7] = Scale(MathF.Atan2(uniformV, w[index]));
        output[o + 8] = Scale(XMath.Log(w[index], bases[index]));
        output[o + 9] = Scale(XMath.Log(w[index], uniformBase));
        output[o + 10] = Scale(XMath.Log(uniformBase * 32.0f, bases[index]));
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

        const int Count = 4;
        var a = new float[Count];
        var c = new float[Count];
        for (int i = 0; i < Count; i++)
        {
            int k = 2 * i + 1;
            a[i] = 1.0f + k * (1.0f / 4096.0f);
            c[i] = -(1.0f + k * (1.0f / 2048.0f));
        }
        float[] v = [-3.0f, 2.0f, 5.0f, 2.5f];
        float[] w = [8.0f, 16.0f, 81.0f, 100.0f];
        float[] bases = [2.0f, 4.0f, 3.0f, 10.0f];

        using var aBuffer = stream.Allocate1D(a);
        using var cBuffer = stream.Allocate1D(c);
        using var vBuffer = stream.Allocate1D(v);
        using var wBuffer = stream.Allocate1D(w);
        using var basesBuffer = stream.Allocate1D(bases);
        using var output = stream.Allocate1D<long>(Kernels.NumResults * Count);
        float uniformA = 1.0f + 3.0f * (1.0f / 4096.0f);
        float uniformC = -(1.0f + 3.0f * (1.0f / 2048.0f));
        stream.Launch(
            (Index1D)Count,
            index => Kernels.FusedMultiplyAddKernel(
                index, aBuffer.View, cBuffer.View, vBuffer.View, wBuffer.View,
                basesBuffer.View, output.View, uniformA, uniformC, 2.0f, 2.0f));
        stream.Synchronize();

        foreach (var value in output.GetAsArray1D())
            Console.WriteLine(value);
    }
}
