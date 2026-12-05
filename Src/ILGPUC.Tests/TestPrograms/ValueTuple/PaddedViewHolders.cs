// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: PaddedViewHolders.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: ValueTuple PaddedViewHolders
// A kernel takes a structure parameter holding a view next to five tuples
// (byte, long), whose 35 bytes of padding exceed the 31 buffers of Metal if every
// padding byte is an argument of its own.
// Expected output: the sums of the tuple elements and the index.

using System;
using ILGPU;
using ILGPU.Runtime;

struct PaddedViewHolder
{
    public ArrayView<long> Out;
    public (byte, long) A;
    public (byte, long) B;
    public (byte, long) C;
    public (byte, long) D;
    public (byte, long) E;
}

static class Kernels
{
    public static void PaddedKernel(Index1D index, PaddedViewHolder holder) =>
        holder.Out[index] = index +
            holder.A.Item1 + holder.A.Item2 + holder.B.Item1 + holder.B.Item2 +
            holder.C.Item1 + holder.C.Item2 + holder.D.Item1 + holder.D.Item2 +
            holder.E.Item1 + holder.E.Item2;
}

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var output = stream.Allocate1D<long>(2);
        var holder = new PaddedViewHolder
        {
            Out = output.View,
            A = (1, 10L << 32),
            B = (2, 20),
            C = (3, 30L << 33),
            D = (4, 40),
            E = (5, 50),
        };
        stream.Launch((Index1D)2, index => Kernels.PaddedKernel(index, holder));
        stream.Synchronize();

        Console.WriteLine(string.Join(" ", output.GetAsArray1D()));
    }
}
