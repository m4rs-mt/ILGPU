// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: IntLaunchThreadCount.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: IntLaunchThreadCount
// Implicitly grouped launches over Index2D and Index3D extents whose number of
// threads exceeds int.MaxValue while every dimension fits into an int. They run
// on accelerators that dispatch 64-bit thread counts and are rejected by the
// CPU accelerator, whose lane indices are 32-bit. 65537 x 65537 threads are
// 131073 modulo 2^32, so a thread count computed in int would run 131073 lanes
// on the CPU. The kernels count the rows that ran and the threads that ran in
// the last row. The GPU accelerators run 2D and 3D launches as a 1D grid of all
// their threads: 65537 x 65537 threads run on CUDA and OpenCL and are rejected on
// ROCm and Metal, whose 1D grids hold at most 2^32 - 1 threads.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void Rows2DKernel(
        Index2D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> rows,
        int height)
    {
        if (index.X == 0)
            Atomic.Add(ref rows[0], 1);
        if (index.Y == height - 1 && index.X < data.Length)
            data[index.X] = index.X + 1;
    }

    public static void Rows3DKernel(
        Index3D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> rows,
        int height,
        int depth)
    {
        if (index.X == 0 && index.Y == 0)
            Atomic.Add(ref rows[0], 1);
        if (index.Z == depth - 1
            && index.Y == height - 1
            && index.X < data.Length)
        {
            data[index.X] = index.X + 1;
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
        catch (Exception e)
        {
            // Report other failures, such as launches the driver rejects, as a
            // mismatching line instead of ending the program
            Console.WriteLine($"{name} failed {e.GetType().Name}");
        }
    }

    static void Report(
        string name,
        MemoryBuffer1D<int, Stride1D.Dense> buffer,
        MemoryBuffer1D<int, Stride1D.Dense> counter,
        int width)
    {
        var values = buffer.GetAsArray1D();
        int mismatches = 0;
        for (int x = 0; x < width; ++x)
        {
            if (values[x] != x + 1)
                ++mismatches;
        }
        Console.WriteLine(
            $"{name} rows {counter.GetAsArray1D()[0]} mismatches {mismatches}");
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        bool isCPU = accelerator.AcceleratorType == AcceleratorType.CPU;

        using var buffer = stream.Allocate1D<int>(65537);
        using var counter = stream.Allocate1D<int>(1);
        var view = buffer.View;
        var rows = counter.View;

        // 65536 x 32769 = 2^31 + 65536 threads
        const int Width = 65536;
        const int Height = 32769;
        buffer.MemSetToZero(stream);
        counter.MemSetToZero(stream);
        Try(
            "2D large",
            stream,
            () =>
            {
                stream.Launch(
                    new Index2D(Width, Height),
                    index => Kernels.Rows2DKernel(index, view, rows, Height));
            });
        Report("2D large", buffer, counter, Width);

        // 1024 x 1024 x 2049 = 2^31 + 2^20 threads
        const int Side = 1024;
        const int Depth = 2049;
        buffer.MemSetToZero(stream);
        counter.MemSetToZero(stream);
        Try(
            "3D large",
            stream,
            () =>
            {
                stream.Launch(
                    new Index3D(Side, Side, Depth),
                    index => Kernels.Rows3DKernel(index, view, rows, Side, Depth));
            });
        Report("3D large", buffer, counter, Side);

        // 65537 x 65537 = 2^32 + 131073 threads
        const int Wrap = 65537;
        buffer.MemSetToZero(stream);
        counter.MemSetToZero(stream);
        Try(
            "2D wrap",
            stream,
            () =>
            {
                stream.Launch(
                    new Index2D(Wrap, Wrap),
                    index => Kernels.Rows2DKernel(index, view, rows, Wrap));
            });
        Report("2D wrap", buffer, counter, Wrap);

        // The same number of threads in 3D; run on the CPU accelerator only,
        // which rejects it
        if (isCPU)
        {
            buffer.MemSetToZero(stream);
            counter.MemSetToZero(stream);
            Try(
                "3D wrap",
                stream,
                () =>
                {
                    stream.Launch(
                        new Index3D(Wrap, 1, Wrap),
                        index => Kernels.Rows3DKernel(index, view, rows, 1, Wrap));
                });
            Report("3D wrap", buffer, counter, Wrap);
        }
    }
}
