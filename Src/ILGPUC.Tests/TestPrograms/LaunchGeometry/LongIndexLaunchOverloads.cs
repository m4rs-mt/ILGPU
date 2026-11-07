// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LongIndexLaunchOverloads.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: LongIndexLaunchOverloads
// Implicitly grouped launches through the Launch overloads for LongIndex2D and
// LongIndex3D extents, also with Index2D and Index3D extents for kernels taking
// long indices. The extents are odd in every dimension, so they are not
// multiples of any block shape. Every thread writes a value derived from its
// own index into a sub-view of a larger buffer; threads running past an extent
// either overwrite another element (mismatch) or the canary tail (clobbered).

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void Long2DOverloadKernel(
        LongIndex2D index, ArrayView1D<long, Stride1D.Dense> data, long width)
    {
        data[index.Y * width + index.X] = index.Y * 10000 + index.X;
    }

    public static void Long3DOverloadKernel(
        LongIndex3D index,
        ArrayView1D<long, Stride1D.Dense> data,
        long width,
        long height)
    {
        data[(index.Z * height + index.Y) * width + index.X] =
            index.Z * 1000000 + index.Y * 1000 + index.X;
    }
}

static class Program
{
    const long Canary = -1;
    const int Padding = 4096;

    static MemoryBuffer1D<long, Stride1D.Dense> Allocate(
        AcceleratorStream stream,
        long length)
    {
        var initial = new long[length + Padding];
        Array.Fill(initial, Canary);
        return stream.Allocate1D(initial);
    }

    static void Report(
        string name,
        MemoryBuffer1D<long, Stride1D.Dense> buffer,
        long width,
        long height,
        long depth)
    {
        var values = buffer.GetAsArray1D();
        int mismatches = 0;
        for (long z = 0; z < depth; ++z)
        {
            for (long y = 0; y < height; ++y)
            {
                for (long x = 0; x < width; ++x)
                {
                    long expected = depth > 1
                        ? z * 1000000 + y * 1000 + x
                        : y * 10000 + x;
                    if (values[(z * height + y) * width + x] != expected)
                        ++mismatches;
                }
            }
        }
        int clobbered = 0;
        for (long i = width * height * depth; i < values.Length; ++i)
        {
            if (values[i] != Canary)
                ++clobbered;
        }
        Console.WriteLine($"{name} mismatches {mismatches} clobbered {clobbered}");
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        const long Width = 37;
        const long Height = 29;
        const long Depth = 5;

        // LongIndex2D extent
        using (var buffer = Allocate(stream, Width * Height))
        {
            var view = buffer.View.SubView(0, Width * Height);
            stream.Launch(
                new LongIndex2D(Width, Height),
                index => Kernels.Long2DOverloadKernel(index, view, Width));
            stream.Synchronize();
            Report("long 2D", buffer, Width, Height, 1);
        }

        // An Index2D extent widens to LongIndex2D for a LongIndex2D kernel
        using (var buffer = Allocate(stream, Width * Height))
        {
            var view = buffer.View.SubView(0, Width * Height);
            stream.Launch(
                new Index2D((int)Width, (int)Height),
                (LongIndex2D index) =>
                    Kernels.Long2DOverloadKernel(index, view, Width));
            stream.Synchronize();
            Report("long 2D widened", buffer, Width, Height, 1);
        }

        // LongIndex3D extent
        using (var buffer = Allocate(stream, Width * Height * Depth))
        {
            var view = buffer.View.SubView(0, Width * Height * Depth);
            stream.Launch(
                new LongIndex3D(Width, Height, Depth),
                index => Kernels.Long3DOverloadKernel(index, view, Width, Height));
            stream.Synchronize();
            Report("long 3D", buffer, Width, Height, Depth);
        }

        // An Index3D extent widens to LongIndex3D for a LongIndex3D kernel
        using (var buffer = Allocate(stream, Width * Height * Depth))
        {
            var view = buffer.View.SubView(0, Width * Height * Depth);
            var extent = new Index3D((int)Width, (int)Height, (int)Depth);
            stream.Launch(
                extent,
                (LongIndex3D index) =>
                    Kernels.Long3DOverloadKernel(index, view, Width, Height));
            stream.Synchronize();
            Report("long 3D widened", buffer, Width, Height, Depth);
        }
    }
}
