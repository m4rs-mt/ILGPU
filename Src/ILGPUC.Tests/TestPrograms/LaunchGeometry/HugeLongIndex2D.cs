// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: HugeLongIndex2D.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: HugeLongIndex2D
// LongIndex2D launches whose total size exceeds the range of int while each
// axis fits it, and whose X axis alone exceeds it. The threads of the last 16
// linear indices write their linear index into a small buffer, and a thread
// that sees a negative coordinate marks slot 16. The CPU skips the second
// extent, which takes minutes there.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void HugeTail2DKernel(
        LongIndex2D index,
        ArrayView1D<long, Stride1D.Dense> tail,
        long width,
        long tailStart)
    {
        long i = index.Y * width + index.X;
        if (index.X < 0 || index.Y < 0)
            tail[16] = -1;
        else if (i >= tailStart)
            tail[i - tailStart] = i;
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
        LongIndex2D[] extents = accelerator.AcceleratorType == AcceleratorType.CPU
            ? [new LongIndex2D(65536, 32769)]
            : [new LongIndex2D(65536, 32769), new LongIndex2D(3_000_000_000L, 1)];
        int mismatches = 0;
        long negative = 0;
        foreach (var extent in extents)
        {
            view.MemSetToZero(stream);
            long width = extent.X;
            long tailStart = extent.Size - 16;
            stream.Launch2D(
                extent,
                index => Kernels.HugeTail2DKernel(index, view, width, tailStart));
            stream.Synchronize();
            var values = tail.GetAsArray1D();
            for (int i = 0; i < 16; ++i)
            {
                if (values[i] != tailStart + i)
                    ++mismatches;
            }
            if (values[16] != 0)
                negative = values[16];
            Console.Error.WriteLine(
                $"extent {extent.X}x{extent.Y} mismatches {mismatches}");
        }
        Console.WriteLine($"mismatches {mismatches} negative {negative}");
    }
}
