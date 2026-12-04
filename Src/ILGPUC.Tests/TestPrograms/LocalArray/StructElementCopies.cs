// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StructElementCopies.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: LocalArray StructElementCopies
// Loops copy the elements of a local array of structures holding arrays, and
// the structures nested in these elements, into locals and sum their fields:
// in helpers that are not inlined and in the kernel. The sums flow into the
// phis of the loop headers. Every thread writes three results.
// Expected output (per thread): the sums .NET computes.

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

struct Inner
{
    public int X;
    public long Y;
}

struct Wrapper
{
    public byte B;
    public Inner I;
    public int[] Values;
}

static class Kernels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int SumInners(Wrapper[] wrappers)
    {
        int sum = 0;
        for (int k = 0; k < wrappers.Length; ++k)
        {
            var inner = wrappers[k].I;
            sum += (int)(inner.Y + inner.X * 10);
        }
        return sum;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int SumElements(Wrapper[] wrappers)
    {
        int sum = 0;
        for (int k = 0; k < wrappers.Length; ++k)
        {
            var wrapper = wrappers[k];
            sum += (int)(wrapper.I.Y + wrapper.I.X * 10) +
                wrapper.Values[0] * 100 + wrapper.B;
        }
        return sum;
    }

    public static void StructElementCopyKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int i = index.X;
        var wrappers = new Wrapper[2];
        wrappers[0].B = 1;
        wrappers[0].I.X = i;
        wrappers[0].I.Y = 1;
        wrappers[0].Values = new int[1];
        wrappers[0].Values[0] = 2;
        wrappers[1].B = 3;
        wrappers[1].I.X = i + 1;
        wrappers[1].I.Y = 3;
        wrappers[1].Values = new int[1];
        wrappers[1].Values[0] = 4;

        output[i * 3] = SumInners(wrappers);
        output[i * 3 + 1] = SumElements(wrappers);

        int product = 0;
        for (int k = 0; k < wrappers.Length; ++k)
        {
            var inner = wrappers[k].I;
            product += inner.X * wrappers[k].Values[0] + (int)inner.Y;
        }
        output[i * 3 + 2] = product;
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

        using var output = stream.Allocate1D<int>(12);
        stream.Launch(
            (Index1D)4,
            index => Kernels.StructElementCopyKernel(index, output.View));
        stream.Synchronize();

        var values = output.GetAsArray1D();
        for (int i = 0; i < 4; ++i)
            Console.WriteLine(string.Join(" ", values[(i * 3)..(i * 3 + 3)]));
    }
}
