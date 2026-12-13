// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ThirtyTwoBitLaunches.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ThirtyTwoBitLaunches
// Kernels compiled with 32-bit launch indices (--launch-indices 32) run every
// launch once: an implicitly grouped 1D launch, a LongIndex2D launch and a
// grouped launch reading the Grid intrinsics. With MaxThreadsPerLaunch lowered
// below their threads, the launchers reject the launches instead of splitting
// or truncating them.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void Int1DKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int bias)
    {
        data[index] = index * 3 + bias;
    }

    public static void Long2DKernel(
        LongIndex2D index, ArrayView1D<long, Stride1D.Dense> data, long width)
    {
        data[index.Y * width + index.X] = index.Y * 100 + index.X;
    }

    public static void GroupedGridKernel(ArrayView1D<long, Stride1D.Dense> data)
    {
        data[Grid.GlobalThreadIndex] = Grid.Index * 100 + Group.Index;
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

        const int Length = 19;
        using var bufferInt = stream.Allocate1D<int>(Length);
        var viewInt = bufferInt.View;
        stream.Launch(
            (Index1D)Length, index => Kernels.Int1DKernel(index, viewInt, 7));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", bufferInt.GetAsArray1D()));

        const long Width = 5;
        const long Height = 3;
        using var buffer2D = stream.Allocate1D<long>(Width * Height);
        var view2D = buffer2D.View;
        stream.Launch2D(
            new LongIndex2D(Width, Height),
            index => Kernels.Long2DKernel(index, view2D, Width));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", buffer2D.GetAsArray1D()));

        const int GroupSize = 4;
        using var bufferGrouped = stream.Allocate1D<long>(5 * GroupSize);
        var viewGrouped = bufferGrouped.View;
        var config = new KernelConfig(5, GroupSize);
        stream.Launch(in config, _ => Kernels.GroupedGridKernel(viewGrouped));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", bufferGrouped.GetAsArray1D()));

        // Launches beyond the threads of a single launch are rejected
        stream.MaxThreadsPerLaunch = 8;
        try
        {
            stream.Launch(
                (Index1D)Length, index => Kernels.Int1DKernel(index, viewInt, 7));
            Console.WriteLine("implicit launched");
        }
        catch (ArgumentOutOfRangeException e)
        {
            Console.WriteLine(
                $"implicit rejected {e.Message.Contains("--launch-indices 32")}");
        }
        try
        {
            stream.Launch(in config, _ => Kernels.GroupedGridKernel(viewGrouped));
            Console.WriteLine("grouped launched");
        }
        catch (ArgumentOutOfRangeException e)
        {
            Console.WriteLine(
                $"grouped rejected {e.Message.Contains("'Kernels.GroupedGridKernel'")}");
        }
    }
}
