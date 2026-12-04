// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: UnusedViewParameters.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: Structure UnusedViewParameters
// Kernels take structure parameters holding views of tuples and of structures
// that no value of the kernels uses: one kernel leaves the parameters unused,
// the other one reads only the fields next to the views.
// Expected output: the values the kernels write per thread.

using System;
using ILGPU;
using ILGPU.Runtime;

struct Item { public int X; public long Y; }

struct TupleViews { public ArrayView<(int, int)> Tuples; public int K; }

struct NestedViews { public int T; public ItemViews Inner; }

struct ItemViews { public short S; public ArrayView<Item> Items; }

static class Kernels
{
    public static void UnusedKernel(
        Index1D index,
        ArrayView<int> output,
        TupleViews tuples,
        int value,
        NestedViews nested)
    {
        output[index] = value + index;
    }

    public static void FieldKernel(
        Index1D index,
        ArrayView<int> output,
        TupleViews tuples,
        NestedViews nested)
    {
        output[index] = tuples.K * 100 + nested.T * 10 + nested.Inner.S + index;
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

        using var tupleBuffer = stream.Allocate1D<(int, int)>(2);
        using var itemBuffer = stream.Allocate1D<Item>(2);
        var tuples = new TupleViews { Tuples = tupleBuffer.View, K = 3 };
        var nested = new NestedViews
        {
            T = 4,
            Inner = new ItemViews { S = 5, Items = itemBuffer.View },
        };

        using var output = stream.Allocate1D<int>(4);
        stream.Launch(
            (Index1D)4,
            index => Kernels.UnusedKernel(index, output.View, tuples, 6, nested));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", output.GetAsArray1D()));

        stream.Launch(
            (Index1D)4,
            index => Kernels.FieldKernel(index, output.View, tuples, nested));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", output.GetAsArray1D()));
    }
}
