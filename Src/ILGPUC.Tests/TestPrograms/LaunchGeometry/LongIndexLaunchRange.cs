// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LongIndexLaunchRange.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: LongIndexLaunchRange
// Implicitly grouped launches over LongIndex2D and LongIndex3D extents. Launchers
// take the extent of every dimension as a long and run the launch in chunks, so
// launches without threads and negative dimensions are the only extents that are
// rejected before any thread runs. Extents whose dimensions fit into an int while
// their number of threads does not run on the GPU accelerators; the CPU
// accelerator, which runs them as well, skips them, as they take minutes there
// (see HugeLongIndex2D for extents beyond the range of int in one dimension).
// The kernels count the threads that ran at the far end of the extent and the
// rows that ran.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void Range2DKernel(
        LongIndex2D index,
        ArrayView1D<long, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> rows,
        long height)
    {
        if (index.X == 0)
            Atomic.Add(ref rows[0], 1);
        if (index.Y == height - 1 && index.X < data.Length)
            data[index.X] = index.Y * 65536 + index.X;
    }

    public static void Range3DKernel(
        LongIndex3D index,
        ArrayView1D<long, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> rows,
        long height,
        long depth)
    {
        if (index.X == 0 && index.Y == 0)
            Atomic.Add(ref rows[0], 1);
        if (index.Z == depth - 1
            && index.Y == height - 1
            && index.X < data.Length)
        {
            data[index.X] = (index.Z * height + index.Y) * 1024 + index.X;
        }
    }
}

static class Program
{
    static void Try(string name, AcceleratorStream stream, Action launch)
    {
        try
        {
            launch();
            stream.Synchronize();
            Console.WriteLine($"{name} launched");
        }
        catch (ArgumentOutOfRangeException e)
        {
            Console.WriteLine($"{name} rejected {e.ParamName}");
        }
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        bool isCPU = accelerator.AcceleratorType == AcceleratorType.CPU;

        using var buffer = stream.Allocate1D<long>(65536);
        using var counter = stream.Allocate1D<int>(1);
        var view = buffer.View;
        var rows = counter.View;
        buffer.MemSetToZero(stream);
        counter.MemSetToZero(stream);

        // Launches without threads are rejected by the kernel configuration of
        // the launch, and negative dimensions with a positive product by the
        // dimension check
        Try(
            "2D zero",
            stream,
            () =>
            {
                stream.Launch(
                    new LongIndex2D(0, 5),
                    index => Kernels.Range2DKernel(index, view, rows, 5));
            });
        Try(
            "3D negative",
            stream,
            () =>
            {
                stream.Launch(
                    new LongIndex3D(-1, -1, 4),
                    index => Kernels.Range3DKernel(index, view, rows, -1, 4));
            });
        Console.WriteLine($"rows {counter.GetAsArray1D()[0]}");
        if (isCPU)
            return;

        // More threads than int.MaxValue with every dimension in range
        const long Width = 65536;
        const long Height = 32769;
        buffer.MemSetToZero(stream);
        counter.MemSetToZero(stream);
        Try(
            "2D large",
            stream,
            () =>
            {
                stream.Launch(
                    new LongIndex2D(Width, Height),
                    index => Kernels.Range2DKernel(index, view, rows, Height));
            });
        var values = buffer.GetAsArray1D();
        int mismatches = 0;
        for (long x = 0; x < Width; ++x)
        {
            if (values[x] != (Height - 1) * Width + x)
                ++mismatches;
        }
        Console.WriteLine(
            $"2D large rows {counter.GetAsArray1D()[0]} mismatches {mismatches}");

        const long Side = 1024;
        const long Depth = 2049;
        buffer.MemSetToZero(stream);
        counter.MemSetToZero(stream);
        Try(
            "3D large",
            stream,
            () =>
            {
                stream.Launch(
                    new LongIndex3D(Side, Side, Depth),
                    index => Kernels.Range3DKernel(index, view, rows, Side, Depth));
            });
        values = buffer.GetAsArray1D();
        mismatches = 0;
        for (long x = 0; x < Side; ++x)
        {
            if (values[x] != ((Depth - 1) * Side + Side - 1) * Side + x)
                ++mismatches;
        }
        Console.WriteLine(
            $"3D large rows {counter.GetAsArray1D()[0]} mismatches {mismatches}");
    }
}
