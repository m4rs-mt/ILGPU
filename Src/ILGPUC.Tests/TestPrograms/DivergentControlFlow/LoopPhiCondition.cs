// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LoopPhiCondition.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: LoopPhiCondition
// A per-lane loop whose header branches on its own phi: the edge back to the
// header overwrites the phi, which must not change the lanes taking the other
// edge.
// Each lane computes the function on x = index % 9; with the default SIMD width of 8,
// twelve lanes span two SIMD groups. Expected output: one result per lane.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    static long Compute(int x)
    {
        bool cur = x % 2 == 0;
        int n = 0;
        int extra = 0;
        while (true)
        {
            bool prev = cur;
            n++;
            cur = (n + x) % 3 != 0;
            if (prev)
                continue;
            extra += 100;
            if (n >= 4 || (n + x) % 4 == 1)
                break;
        }
        return extra + n * 10 + x;
    }

    public static void LoopPhiConditionKernel(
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
        stream.Launch((Index1D)12, index => Kernels.LoopPhiConditionKernel(index, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}
