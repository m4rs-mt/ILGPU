// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ViewTuples.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: ArrayView ViewTuples
// A kernel splits a view with a helper that is not inlined and returns a tuple
// of views, swaps the views of the tuple and writes every element through one
// of them.
// Expected output: the elements and the total length of the views.

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static (ArrayView<int> First, ArrayView<int> Others) Split(ArrayView<int> view, int count) =>
        (view.SubView(0, count), view.SubView(count));

    public static void SplitKernel(
        Index1D index,
        ArrayView<int> target,
        ArrayView<int> lengths)
    {
        var tuple = Split(target, 3);
        var (others, first) = (tuple.Others, tuple.First);
        if (index < first.Length)
            first[index] = index * 30;
        else
            others[index - first.Length] = index * 30 + 1;
        if (index == 0)
            lengths[0] = (int)(first.Length + others.Length);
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

        using var target = stream.Allocate1D<int>(9);
        using var lengths = stream.Allocate1D<int>(1);
        stream.Launch((Index1D)9, index => Kernels.SplitKernel(index, target.View, lengths.View));
        stream.Synchronize();

        Console.WriteLine(string.Join(" ", target.GetAsArray1D()));
        Console.WriteLine(string.Join(" ", lengths.GetAsArray1D()));
    }
}
