// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NegNegated.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: NegNegated
// Negations of values that are themselves negations, also across casts, of
// floats, longs, halves and of scalar parameters. The generated source must not glue the two
// minus signs into a decrement.
// Expected output: 5 6 7 8, then 5 5 5 -6 -6 -6, then 1.5 -2.25, then 9 9, then
// 5000000000 -7, then 1.5 -2.25

using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Id(int value) => value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static float IdF(float value) => value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static long IdL(long value) => value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Half IdH(Half value) => value;

    public static void NegNegKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int value = -Id(input[index]);
        output[index] = -value;
    }

    public static void NegNegCastKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int x = input[index];
        int a = -Id(x);
        long l = -(long)a;
        float f = -IdF(x);
        output[index * 3] = -a;
        output[index * 3 + 1] = (int)-(-l);
        output[index * 3 + 2] = (int)(-f);
    }

    public static void NegNegFloatKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data)
    {
        float value = -IdF(data[index]);
        data[index] = -value;
    }

    public static void NegNegLongKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> data)
    {
        long value = -IdL(data[index]);
        data[index] = -value;
    }

    public static void NegNegHalfKernel(
        Index1D index,
        ArrayView1D<Half, Stride1D.Dense> data)
    {
        Half value = -IdH(data[index]);
        data[index] = -value;
    }

    public static void NegNegScalarKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output,
        int scalar)
    {
        int value = -scalar;
        output[index] = -value;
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

        using var input = stream.Allocate1D(new int[] { 5, 6, 7, 8 });
        using var output = stream.Allocate1D<int>(4);
        stream.Launch((Index1D)4, index => Kernels.NegNegKernel(index, input.View, output.View));
        stream.Synchronize();
        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);

        using var castInput = stream.Allocate1D(new int[] { 5, -6 });
        using var castOutput = stream.Allocate1D<int>(6);
        stream.Launch((Index1D)2, index => Kernels.NegNegCastKernel(index, castInput.View, castOutput.View));
        stream.Synchronize();
        foreach (var v in castOutput.GetAsArray1D())
            Console.WriteLine(v);

        using var floats = stream.Allocate1D(new float[] { 1.5f, -2.25f });
        stream.Launch((Index1D)2, index => Kernels.NegNegFloatKernel(index, floats.View));
        stream.Synchronize();
        foreach (var v in floats.GetAsArray1D())
            Console.WriteLine(v.ToString(CultureInfo.InvariantCulture));

        using var scalarOutput = stream.Allocate1D<int>(2);
        stream.Launch((Index1D)2, index => Kernels.NegNegScalarKernel(index, scalarOutput.View, 9));
        stream.Synchronize();
        foreach (var v in scalarOutput.GetAsArray1D())
            Console.WriteLine(v);

        using var longs = stream.Allocate1D(new long[] { 5000000000L, -7L });
        stream.Launch((Index1D)2, index => Kernels.NegNegLongKernel(index, longs.View));
        stream.Synchronize();
        foreach (var v in longs.GetAsArray1D())
            Console.WriteLine(v);

        using var halves = stream.Allocate1D(new Half[] { (Half)1.5f, (Half)(-2.25f) });
        stream.Launch((Index1D)2, index => Kernels.NegNegHalfKernel(index, halves.View));
        stream.Synchronize();
        foreach (var v in halves.GetAsArray1D())
            Console.WriteLine(((float)v).ToString(CultureInfo.InvariantCulture));
    }
}
