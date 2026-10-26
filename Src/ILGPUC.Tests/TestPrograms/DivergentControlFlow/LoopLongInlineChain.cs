// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LoopLongInlineChain.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: LoopLongInlineChain
// A value computed in a loop is used after the loop through a chain of twenty
// operations that are inlined into each other. Lanes leave the loop in different
// iterations, so the value must keep the iteration in which each lane left.
// Each lane computes the function on x = index % 9; with the default SIMD width of 8,
// twelve lanes span two SIMD groups. Expected output: one result per lane.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    static int Compute(int x)
    {
        int i = 0;
        int t = 0;
        while (i < x)
        {
            t = i * 5 + x;
            i++;
        }
        int r = t;
        r = r * 3 + 1;
        r = r * 3 + 1;
        r = r * 3 + 1;
        r = r * 3 + 1;
        r = r * 3 + 1;
        r = r * 3 + 1;
        r = r * 3 + 1;
        r = r * 3 + 1;
        r = r * 3 + 1;
        r = r * 3 + 1;
        r = r * 3 + 1;
        r = r * 3 + 1;
        r = r * 3 + 1;
        r = r * 3 + 1;
        r = r * 3 + 1;
        r = r * 3 + 1;
        r = r * 3 + 1;
        r = r * 3 + 1;
        r = r * 3 + 1;
        r = r * 3 + 1;
        return r;
    }

    public static void LoopLongInlineChainKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        output[index] = Compute(index.X % 9);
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
            (Index1D)12,
            index => Kernels.LoopLongInlineChainKernel(index, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}
