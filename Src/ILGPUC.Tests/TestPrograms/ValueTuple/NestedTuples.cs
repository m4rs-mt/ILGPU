// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NestedTuples.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: ValueTuple NestedTuples
// Kernels read, write and take references to the fields of nested tuples, whose
// runtime layout pads the nested tuples, of a 30-element tuple, which C# nests
// in Rest fields, and of nested tuples of mixed field sizes.
// Expected output: the values .NET computes for the same code, per index
// 3 lines of NestedTupleKernel, then 2 lines of LongTupleKernel, then 1 line of
// MixedTupleKernel.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void NestedTupleKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int x = index.X;
        var t = (x, (x + 1, (x + 2, (x + 3, x + 4))));
        output[index * 3] = t.Item2.Item2.Item2.Item2 * 10 + t.Item2.Item2.Item1;

        t.Item2.Item2.Item2.Item2 = x * 7;
        t.Item2.Item1 += 1;
        ref var inner = ref t.Item2.Item2;
        inner.Item2.Item1 += 5;
        ref int last = ref t.Item2.Item2.Item2.Item2;
        last += 2;
        output[index * 3 + 1] = t.Item2.Item2.Item2.Item2 * 1000 +
            t.Item2.Item2.Item2.Item1 * 100 + t.Item2.Item1 * 10 + inner.Item1;

        t.Item2.Item2 = (x * 2, (x * 3, x * 4));
        output[index * 3 + 2] = t.Item1 * 1000 + t.Item2.Item1 * 100 +
            t.Item2.Item2.Item2.Item1 * 10 + t.Item2.Item2.Item2.Item2;
    }

    public static void LongTupleKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int x = index.X;
        var t = (x, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, x + 29);
        output[index * 2] = t.Item30 * 10 + t.Item9;

        t.Item30 = x * 3;
        t.Item15 += x;
        ref int r = ref t.Item22;
        r += 100;
        output[index * 2 + 1] = t.Item30 * 10000 + t.Item15 * 1000 + t.Item22 + t.Item8;
    }

    public static void MixedTupleKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int x = index.X;
        var t = ((short)x, ((byte)(x + 1), ((byte)(x + 2), (long)x << 33)));
        t.Item2.Item2.Item2 += 5;
        t.Item2.Item2.Item1 = (byte)(x * 2);
        output[index] = t.Item2.Item2.Item2 + t.Item2.Item2.Item1 * 10 +
            t.Item2.Item1 * 100 + t.Item1 * 1000;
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

        using var nested = stream.Allocate1D<int>(12);
        using var wide = stream.Allocate1D<int>(8);
        using var mixed = stream.Allocate1D<long>(4);
        stream.Launch((Index1D)4, index => Kernels.NestedTupleKernel(index, nested.View));
        stream.Launch((Index1D)4, index => Kernels.LongTupleKernel(index, wide.View));
        stream.Launch((Index1D)4, index => Kernels.MixedTupleKernel(index, mixed.View));
        stream.Synchronize();

        var nestedData = nested.GetAsArray1D();
        var wideData = wide.GetAsArray1D();
        var mixedData = mixed.GetAsArray1D();
        for (int i = 0; i < 4; i++)
        {
            Console.WriteLine(nestedData[i * 3]);
            Console.WriteLine(nestedData[i * 3 + 1]);
            Console.WriteLine(nestedData[i * 3 + 2]);
            Console.WriteLine(wideData[i * 2]);
            Console.WriteLine(wideData[i * 2 + 1]);
            Console.WriteLine(mixedData[i]);
        }
    }
}
