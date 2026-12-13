// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ViewHolderTuples.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: ValueTuple ViewHolderTuples
// Kernels take structure parameters holding views next to a nested tuple, which
// the runtime aligns to 8 bytes, and store the nested tuple and the whole tuple
// as values into views.
// Expected output: the stored tuples.

using System;
using ILGPU;
using ILGPU.Runtime;

struct IntViewHolder { public ArrayView<int> Out; public (int, (int, int)) T; }

struct PairViewHolder { public ArrayView<(int, int)> Out; public (int, (int, int)) T; }

static class Kernels
{
    public static void NestedKernel(Index1D index, IntViewHolder holder, ArrayView<(int, int)> pairs)
    {
        pairs[index] = holder.T.Item2;
        holder.Out[index] = holder.T.Item1 + index;
    }

    public static void PairKernel(Index1D index, PairViewHolder holder) =>
        holder.Out[index] = holder.T.Item2;

    public static void WholeKernel(Index1D index, IntViewHolder holder, ArrayView<(int, (int, int))> tuples) =>
        tuples[index] = holder.T;
}

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var ints = stream.Allocate1D<int>(2);
        using var pairs = stream.Allocate1D<(int, int)>(2);
        using var outPairs = stream.Allocate1D<(int, int)>(2);
        using var tuples = stream.Allocate1D<(int, (int, int))>(2);
        var intHolder = new IntViewHolder { Out = ints.View, T = (1, (2, 3)) };
        var pairHolder = new PairViewHolder { Out = outPairs.View, T = (4, (5, 6)) };
        stream.Launch((Index1D)2, index => Kernels.NestedKernel(index, intHolder, pairs.View));
        stream.Launch((Index1D)2, index => Kernels.PairKernel(index, pairHolder));
        stream.Launch((Index1D)2, index => Kernels.WholeKernel(index, intHolder, tuples.View));
        stream.Synchronize();

        Console.WriteLine(string.Join(" ", pairs.GetAsArray1D()));
        Console.WriteLine(string.Join(" ", ints.GetAsArray1D()));
        Console.WriteLine(string.Join(" ", outPairs.GetAsArray1D()));
        Console.WriteLine(string.Join(" ", tuples.GetAsArray1D()));
    }
}
