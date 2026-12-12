// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LaunchTupleExtents.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: LaunchTupleExtents
// Implicitly grouped 2D and 3D launches whose extents are value tuples, which
// convert implicitly to Index2D, Index3D, LongIndex2D and LongIndex3D. Every
// thread counts its own element, so each element of the extent counts 1 and
// the elements past it 0. The kernels over long indices count at int element
// indices, as the CPU backend does not compile atomics at long element indices
// of int views yet.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void Tuple2DKernel(
        Index2D index, ArrayView1D<int, Stride1D.Dense> counts, int width)
    {
        Atomic.Add(ref counts[index.Y * width + index.X], 1);
    }

    public static void Tuple3DKernel(
        Index3D index,
        ArrayView1D<int, Stride1D.Dense> counts,
        int width,
        int height)
    {
        Atomic.Add(ref counts[(index.Z * height + index.Y) * width + index.X], 1);
    }

    public static void LongTuple2DKernel(
        LongIndex2D index, ArrayView1D<int, Stride1D.Dense> counts, long width)
    {
        Atomic.Add(ref counts[(int)(index.Y * width + index.X)], 1);
    }

    public static void LongTuple3DKernel(
        LongIndex3D index,
        ArrayView1D<int, Stride1D.Dense> counts,
        long width,
        long height)
    {
        Atomic.Add(
            ref counts[(int)((index.Z * height + index.Y) * width + index.X)],
            1);
    }
}

static class Program
{
    const int Width = 37;
    const int Height = 29;
    const int Depth = 5;
    const int Padding = 4096;

    static void Report(
        string name,
        AcceleratorStream stream,
        MemoryBuffer1D<int, Stride1D.Dense> buffer,
        int length)
    {
        stream.Synchronize();
        var counts = buffer.GetAsArray1D();
        int mismatches = 0;
        for (int i = 0; i < counts.Length; ++i)
        {
            if (counts[i] != (i < length ? 1 : 0))
                ++mismatches;
        }
        Console.WriteLine($"{name} mismatches {mismatches}");
        buffer.MemSetToZero(stream);
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var buffer = stream.Allocate1D<int>(Width * Height * Depth + Padding);
        buffer.MemSetToZero(stream);
        var view = buffer.View;

        stream.Launch(
            (Width, Height),
            (Index2D index) => Kernels.Tuple2DKernel(index, view, Width));
        Report("tuple 2D", stream, buffer, Width * Height);

        stream.Launch(
            (Width, Height, Depth),
            (Index3D index) => Kernels.Tuple3DKernel(index, view, Width, Height));
        Report("tuple 3D", stream, buffer, Width * Height * Depth);

        stream.Launch(
            ((long)Width, (long)Height),
            (LongIndex2D index) => Kernels.LongTuple2DKernel(index, view, Width));
        Report("long tuple 2D", stream, buffer, Width * Height);

        var extent = ((long)Width, (long)Height, (long)Depth);
        stream.Launch(
            extent,
            (LongIndex3D index) =>
                Kernels.LongTuple3DKernel(index, view, Width, Height));
        Report("long tuple 3D", stream, buffer, Width * Height * Depth);

        stream.Launch2D<Stride2D.DenseX>(
            (Width, Height),
            index => Kernels.Tuple2DKernel(index, view, Width));
        Report("tuple Launch2D", stream, buffer, Width * Height);

        stream.Launch3D(
            (Width, Height, Depth),
            (Index3D index) => Kernels.Tuple3DKernel(index, view, Width, Height));
        Report("tuple Launch3D", stream, buffer, Width * Height * Depth);
    }
}
