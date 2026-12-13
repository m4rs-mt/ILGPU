// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: PointerSpans.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: LocalArray PointerSpans
// Spans over a local variable, created from its address or a reference to it,
// are read and written at constant indices, and the lengths of the default and
// the empty span are read. Kernels reject spans over arrays, but not these.
// Expected output (per thread i): 6 + i, 7 + i, 1

using System;
using ILGPU;
using ILGPU.Runtime;

static unsafe class Kernels
{
    public static void PointerSpansKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int i = index;
        int value = 5 + i;
        var fromPointer = new Span<int>(&value, 1);
        fromPointer[0] += 1;
        var fromReference = new Span<int>(ref value);
        Span<int> none = default;
        output[i] = fromPointer[0];
        output[4 + i] = fromReference[0] + fromPointer.Length;
        output[8 + i] = none.Length + Span<int>.Empty.Length + (none.IsEmpty ? 1 : 0);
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
            index => Kernels.PointerSpansKernel(index, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}
