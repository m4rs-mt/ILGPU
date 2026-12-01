// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: HugeLongIndex1D.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: HugeLongIndex1D
// A LongIndex1D launch beyond the range of int and of uint. The threads of
// the last 16 indices write their index into a small buffer, and a thread
// that sees a negative index marks slot 16, so a launch that wraps or
// truncates its indices leaves the tail unwritten. The CPU, whose limit was
// the range of int, skips the extent beyond uint, which takes minutes there.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void HugeTailKernel(
        LongIndex1D index, ArrayView1D<long, Stride1D.Dense> tail, long tailStart)
    {
        long i = index;
        if (i >= tailStart)
            tail[i - tailStart] = i;
        else if (i < 0)
            tail[16] = i;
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

        using var tail = stream.Allocate1D<long>(17);
        var view = tail.View;
        long[] extents = accelerator.AcceleratorType == AcceleratorType.CPU
            ? [int.MaxValue + 17L]
            : [int.MaxValue + 17L, (1L << 32) + 16];
        int mismatches = 0;
        long negative = 0;
        foreach (long extent in extents)
        {
            view.MemSetToZero(stream);
            long tailStart = extent - 16;
            stream.Launch(
                new LongIndex1D(extent),
                index => Kernels.HugeTailKernel(index, view, tailStart));
            stream.Synchronize();
            var values = tail.GetAsArray1D();
            for (int i = 0; i < 16; ++i)
            {
                if (values[i] != tailStart + i)
                    ++mismatches;
            }
            if (values[16] != 0)
                negative = values[16];
            Console.Error.WriteLine($"extent {extent} mismatches {mismatches}");
        }
        Console.WriteLine($"mismatches {mismatches} negative {negative}");
    }
}
