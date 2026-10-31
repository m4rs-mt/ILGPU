// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LoopExitPolarityDivergent.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: LoopExitPolarityDivergent
// Loops that leave through a test at their top, with a loop-invariant operand in the
// test or with a second exit from the loop body. Compiled with optimizations, the
// loop header leaves the loop on the true edge of its branch.
// Expected output: one line per kernel, "Name: v0,...,v7".

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void ForBreak(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int limit)
    {
        int v = data[index];
        int n;
        for (n = 0; ; n++)
        {
            if (v + n >= limit)
                break;
        }
        data[index] = n;
    }

    public static void CompoundBreak(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int limit)
    {
        int v = data[index];
        int n = 0;
        while (true)
        {
            if (v >= limit || (v & 7) == 5)
                break;
            v = v * 2 + 1;
            n++;
        }
        data[index] = v * 100 + n;
    }
}

static class Program
{
    static void Print(string name, int[] values) =>
        Console.WriteLine(name + ": " + string.Join(",", values));

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        int[] ramp = [0, 1, 2, 3, 4, 5, 6, 7];

        using (var data = stream.Allocate1D(ramp))
        {
            stream.Launch((Index1D)8, index => Kernels.ForBreak(index, data.View, 5));
            stream.Synchronize();
            Print("ForBreak", data.GetAsArray1D());
        }

        using (var data = stream.Allocate1D(ramp))
        {
            stream.Launch((Index1D)8, index => Kernels.CompoundBreak(index, data.View, 40));
            stream.Synchronize();
            Print("CompoundBreak", data.GetAsArray1D());
        }
    }
}
