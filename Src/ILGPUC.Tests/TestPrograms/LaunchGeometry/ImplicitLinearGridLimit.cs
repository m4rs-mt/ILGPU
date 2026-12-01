// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ImplicitLinearGridLimit.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ImplicitLinearGridLimit
// Implicitly grouped 2D and 3D launches run as a 1D grid over all threads of the
// extent, in chunks that fit the 1D grid of the device. The thread counts of the
// first two extents exceed 2^32, the most a Metal 1D grid holds, so their 32-bit
// products are small; they run in several chunks and reach their first thread.
// The last extent runs its first and last thread.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void Mark2DKernel(Index2D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        if (index.X == 0 && index.Y == 0)
            data[0] = 1;
    }

    public static void Last2DKernel(
        Index2D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> last,
        int width,
        int height)
    {
        if (index.X == 0 && index.Y == 0)
            data[0] = 1;
        if (index.X == width - 1 && index.Y == height - 1)
            last[0] = 1;
    }

    public static void Mark3DKernel(Index3D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        if (index.X == 0 && index.Y == 0 && index.Z == 0)
            data[0] = 1;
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
        using var buffer = stream.Allocate1D<int>(1);
        var view = buffer.View;
        buffer.MemSetToZero(stream);

        try
        {
            stream.Launch(
                new Index2D(65536, 65537),
                index => Kernels.Mark2DKernel(index, view));
            stream.Synchronize();
            Console.WriteLine($"2D launched {buffer.GetAsArray1D()[0]}");
        }
        catch (ArgumentOutOfRangeException e)
        {
            Console.WriteLine($"2D rejected {e.ParamName} {e.ActualValue}");
        }

        buffer.MemSetToZero(stream);
        try
        {
            stream.Launch(
                new Index3D(2048, 2048, 1025),
                index => Kernels.Mark3DKernel(index, view));
            stream.Synchronize();
            Console.WriteLine($"3D launched {buffer.GetAsArray1D()[0]}");
        }
        catch (ArgumentOutOfRangeException e)
        {
            Console.WriteLine($"3D rejected {e.ParamName} {e.ActualValue}");
        }

        buffer.MemSetToZero(stream);
        using var last = stream.Allocate1D<int>(1);
        var lastView = last.View;
        last.MemSetToZero(stream);
        stream.Launch(
            new Index2D(4099, 4093),
            index => Kernels.Last2DKernel(index, view, lastView, 4099, 4093));
        stream.Synchronize();
        Console.WriteLine(
            $"2D within the limit {buffer.GetAsArray1D()[0]} " +
            $"{last.GetAsArray1D()[0]}");
    }
}
