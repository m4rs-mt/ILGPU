// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SwitchPhiSelector.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: SwitchPhiSelector
// A per-lane switch whose cases jump back to the switch with a new selector:
// the edge back overwrites the selector, which must not change the lanes
// taking the later cases.
// Each lane computes the function on x = index % 9; with the default SIMD width of 8,
// twelve lanes span two SIMD groups. Expected output: one result per lane.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    static long Compute(int x)
    {
        int s = x % 4;
        int n = 0;
    top:
        switch (s)
        {
            case 0: s = 2; n += 1; goto top;
            case 1: s = 3; n += 10; goto top;
            case 2: s = 4 + x % 2; n += 100; goto top;
            case 3: s = 0; n += 1000; goto top;
            case 4: s = 6; n += 5; goto top;
            default: break;
        }
        return n;
    }

    public static void SwitchPhiSelectorKernel(
        Index1D index, ArrayView1D<long, Stride1D.Dense> output)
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

        using var output = stream.Allocate1D<long>(12);
        stream.Launch((Index1D)12, index => Kernels.SwitchPhiSelectorKernel(index, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}
