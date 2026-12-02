// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ViewFieldParameters.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: Structure ViewFieldParameters
// A kernel takes a structure parameter holding views of structures, of tuples
// and of integers behind other fields, reads the fields and the first elements
// of the views and writes through the views.
// Expected output: the values the kernel read, then the elements of the views.

using System;
using ILGPU;
using ILGPU.Runtime;

struct Pair { public int X; public int Y; }

struct ViewHolder
{
    public int A;
    public ArrayView<Pair> Pairs;
    public long B;
    public ArrayView<int> Ints;
    public ArrayView<(int, (int, int))> Tuples;
    public short C;
}

static class Kernels
{
    public static void ViewFieldKernel(
        Index1D index,
        ViewHolder holder,
        ArrayView<long> output)
    {
        if (index == 0)
        {
            output[0] = holder.A;
            output[1] = holder.Pairs.Length;
            output[2] = holder.Pairs[0].Y;
            output[3] = holder.B;
            output[4] = holder.Ints.Length;
            output[5] = holder.Ints[0];
            output[6] = holder.Tuples.Length;
            output[7] = holder.Tuples[0].Item2.Item2;
            output[8] = holder.C;
        }

        var pair = holder.Pairs[index];
        holder.Pairs[index] = new Pair { X = pair.X + 10, Y = pair.Y + holder.C };
        holder.Ints[index] += 100 + holder.A;
        var tuple = holder.Tuples[index];
        holder.Tuples[index] = (tuple.Item1 * 2, (tuple.Item2.Item1 * 3, tuple.Item2.Item2 + (int)holder.B));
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

        using var pairs = stream.Allocate1D<Pair>(2);
        using var ints = stream.Allocate1D<int>(2);
        using var tuples = stream.Allocate1D<(int, (int, int))>(2);
        using var output = stream.Allocate1D<long>(9);
        pairs.View.CopyFromCPU(stream, new[] { new Pair { X = 1, Y = 2 }, new Pair { X = 3, Y = 4 } });
        ints.View.CopyFromCPU(stream, new[] { 5, 6 });
        tuples.View.CopyFromCPU(stream, new[] { (7, (8, 9)), (10, (11, 12)) });

        var holder = new ViewHolder
        {
            A = 13,
            Pairs = pairs.View,
            B = 14,
            Ints = ints.View,
            Tuples = tuples.View,
            C = 15,
        };
        stream.Launch((Index1D)2, index => Kernels.ViewFieldKernel(index, holder, output.View));
        stream.Synchronize();

        Console.WriteLine(string.Join(" ", output.GetAsArray1D()));
        foreach (var pair in pairs.GetAsArray1D())
            Console.WriteLine($"{pair.X} {pair.Y}");
        Console.WriteLine(string.Join(" ", ints.GetAsArray1D()));
        Console.WriteLine(string.Join(" ", tuples.GetAsArray1D()));
    }
}
