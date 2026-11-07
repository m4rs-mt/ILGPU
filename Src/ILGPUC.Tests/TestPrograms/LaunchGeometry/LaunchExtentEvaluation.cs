// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LaunchExtentEvaluation.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: LaunchExtentEvaluation
// Implicitly grouped launches whose stream and extent expressions have side
// effects. Each launch evaluates them once, stream first, as the call would.
// Each evaluation of an extent returns a larger extent, so a launch that
// evaluated its extent more than once would also mix up the extents of its
// dimensions. Every thread counts its own element, so each element of the
// extent counts 1 and the elements past it 0. The kernel over long indices
// counts at int element indices, as the CPU backend does not compile atomics at
// long element indices of int views yet.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void Count1DKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> counts)
    {
        Atomic.Add(ref counts[index], 1);
    }

    public static void Count2DKernel(
        Index2D index, ArrayView1D<int, Stride1D.Dense> counts, int width)
    {
        Atomic.Add(ref counts[index.Y * width + index.X], 1);
    }

    public static void Count3DKernel(
        Index3D index,
        ArrayView1D<int, Stride1D.Dense> counts,
        int width,
        int height)
    {
        Atomic.Add(ref counts[(index.Z * height + index.Y) * width + index.X], 1);
    }

    public static void CountLong2DKernel(
        LongIndex2D index, ArrayView1D<int, Stride1D.Dense> counts, long width)
    {
        Atomic.Add(ref counts[(int)(index.Y * width + index.X)], 1);
    }
}

static class Program
{
    const int Padding = 4096;

    static AcceleratorStream s_stream = null!;
    static int s_size = 30;
    static string s_order = "";

    static AcceleratorStream NextStream()
    {
        s_order += "s";
        return s_stream;
    }

    static int NextSize()
    {
        s_order += "e";
        return ++s_size;
    }

    static Index2D NextExtent2D()
    {
        s_order += "e";
        ++s_size;
        return new Index2D(s_size, s_size + 1);
    }

    static Index3D NextExtent3D()
    {
        s_order += "e";
        ++s_size;
        return new Index3D(s_size, s_size + 1, 3);
    }

    static LongIndex2D NextLongExtent2D()
    {
        s_order += "e";
        ++s_size;
        return new LongIndex2D(s_size, s_size + 1);
    }

    static void Report(
        string name,
        MemoryBuffer1D<int, Stride1D.Dense> buffer,
        int length)
    {
        s_stream.Synchronize();
        var counts = buffer.GetAsArray1D();
        int mismatches = 0;
        for (int i = 0; i < counts.Length; ++i)
        {
            if (counts[i] != (i < length ? 1 : 0))
                ++mismatches;
        }
        Console.WriteLine($"{name} evaluated {s_order} mismatches {mismatches}");
        s_order = "";
        buffer.MemSetToZero(s_stream);
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        s_stream = accelerator.DefaultStream;

        using var buffer = s_stream.Allocate1D<int>(64 * 64 * 4 + Padding);
        buffer.MemSetToZero(s_stream);
        var view = buffer.View;

        // The extents the next launches expect
        int n = s_size + 1;
        NextStream().Launch(
            NextSize(),
            index => Kernels.Count1DKernel(index, view));
        Report("1D", buffer, n);

        int w2 = s_size + 1;
        NextStream().Launch(
            NextExtent2D(),
            (Index2D index) => Kernels.Count2DKernel(index, view, w2));
        Report("2D", buffer, w2 * (w2 + 1));

        int w3 = s_size + 1;
        NextStream().Launch(
            NextExtent3D(),
            (Index3D index) => Kernels.Count3DKernel(index, view, w3, w3 + 1));
        Report("3D", buffer, w3 * (w3 + 1) * 3);

        int wl = s_size + 1;
        NextStream().Launch(
            NextLongExtent2D(),
            (LongIndex2D index) => Kernels.CountLong2DKernel(index, view, wl));
        Report("long 2D", buffer, wl * (wl + 1));

        int ws = s_size + 1;
        NextStream().Launch2D<Stride2D.DenseX>(
            NextExtent2D(),
            index => Kernels.Count2DKernel(index, view, ws));
        Report("Launch2D", buffer, ws * (ws + 1));
    }
}
