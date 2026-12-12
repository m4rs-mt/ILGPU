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
// Implicitly grouped launches over LongIndex2D and LongIndex3D extents beyond the
// range of int. Launchers take the extent of every dimension as an int, so an
// extent above int.MaxValue in one dimension is rejected before any thread
// runs instead of being truncated. Extents whose dimensions fit into an int
// while their number of threads does not run on accelerators that dispatch
// 64-bit thread counts and are rejected by the CPU accelerator, whose lane
// indices are 32-bit. The kernels count the threads that ran at the far end
// of the extent and the rows that ran.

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

    public static void Range1DKernel(
        LongIndex1D index, ArrayView1D<int, Stride1D.Dense> rows)
    {
        if (index.X == 0)
            rows[0] = 1;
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

        // A single dimension beyond int.MaxValue; truncated to 3 threads in X
        const long Beyond = (1L << 32) + 3;
        using var buffer = stream.Allocate1D<long>(65536);
        using var counter = stream.Allocate1D<int>(1);
        var view = buffer.View;
        var rows = counter.View;
        buffer.MemSetToZero(stream);
        counter.MemSetToZero(stream);
        Try(
            "2D X",
            stream,
            () =>
            {
                stream.Launch(
                    new LongIndex2D(Beyond, 1),
                    index => Kernels.Range2DKernel(index, view, rows, 1));
            });
        Try(
            "2D Y",
            stream,
            () =>
            {
                stream.Launch(
                    new LongIndex2D(1, Beyond),
                    index => Kernels.Range2DKernel(index, view, rows, Beyond));
            });
        Try(
            "3D Z",
            stream,
            () =>
            {
                stream.Launch(
                    new LongIndex3D(1, 1, Beyond),
                    index => Kernels.Range3DKernel(index, view, rows, 1, Beyond));
            });
        Try(
            "Launch2D X",
            stream,
            () =>
            {
                stream.Launch2D(
                    new LongIndex2D(Beyond, 1),
                    index => Kernels.Range2DKernel(index, view, rows, 1));
            });
        Try(
            "Launch3D Y",
            stream,
            () =>
            {
                stream.Launch3D(
                    new LongIndex3D(1, Beyond, 1),
                    index => Kernels.Range3DKernel(index, view, rows, Beyond, 1));
            });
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

        // The CPU accelerator also rejects 1D launches beyond int.MaxValue
        if (isCPU)
        {
            Try(
                "1D large",
                stream,
                () =>
                {
                    stream.Launch(
                        new LongIndex1D(Beyond),
                        index => Kernels.Range1DKernel(index, rows));
                });
        }
    }
}
