// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: HalfOverloadResolution.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: HalfOverloadResolution
// XMath and Interop calls with integer constants, byte and sbyte values select
// the float (or integer) overloads, not the Half overloads, and compute in
// single precision; Half values still select the Half overloads. Each lane
// prints its float results scaled by 1000 and rounded, so that the output
// does not depend on the last bits of the backend's math functions.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    static long Milli(float value) => (long)XMath.Round(value * 1000.0f);

    public static void HalfOverloadResolutionKernel(
        Index1D index,
        ArrayView1D<byte, Stride1D.Dense> bytes,
        ArrayView1D<sbyte, Stride1D.Dense> sbytes,
        ArrayView1D<Half, Stride1D.Dense> halves,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        byte b = bytes[index];
        sbyte sb = sbytes[index];
        Half h = halves[index];
        int i = index * 8;

        output[i] = Milli(XMath.Exp(2));
        output[i + 1] = Milli(XMath.Sin(1));
        output[i + 2] = Milli(XMath.Exp(b));
        output[i + 3] = Milli(XMath.Sqrt(b));
        output[i + 4] = Milli(XMath.Exp(sb));
        output[i + 5] = Interop.FloatAsInt(0) + Interop.FloatAsInt(b);
        output[i + 6] = BitConverter.HalfToUInt16Bits(XMath.Abs(h));
        output[i + 7] = Interop.FloatAsInt(XMath.Sqrt(XMath.Abs(h)));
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

        using var bytes = stream.Allocate1D(new byte[] { 0, 1, 2, 4 });
        using var sbytes = stream.Allocate1D(new sbyte[] { -3, 0, 5, -7 });
        using var halves = stream.Allocate1D(
            new Half[] { (Half)(-2.25f), (Half)0.0f, (Half)4.0f, (Half)0.25f });
        using var output = stream.Allocate1D<long>(8 * 4);
        stream.Launch((Index1D)4, index => Kernels.HalfOverloadResolutionKernel(index, bytes.View, sbytes.View, halves.View, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}
