// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ChunkedLaunches.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ChunkedLaunches
// The launchers split launches into chunks of at most MaxThreadsPerLaunch
// threads, which is lowered here so that small extents run in several chunks
// with a ragged last chunk: 1D launches over int and long indices, LongIndex2D
// and LongIndex3D launches, and a grouped launch with a KernelIndex. Every
// thread writes a value derived from its index, so a chunk that does not add
// its offset overwrites the values of the first chunk. Kernels reading the
// Grid intrinsics in implicitly grouped and grouped launches and running a
// grid-stride loop check that Grid.Index and Grid.Dimension describe the whole
// launch rather than its chunk.

using System;
using System.Linq;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void Int1DKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int bias)
    {
        data[index] = index * 3 + bias;
    }

    public static void Long1DKernel(
        LongIndex1D index, ArrayView1D<long, Stride1D.Dense> data, long bias)
    {
        data[index] = index.X * 3 + bias;
    }

    public static void Long2DKernel(
        LongIndex2D index, ArrayView1D<long, Stride1D.Dense> data, long width)
    {
        data[index.Y * width + index.X] = index.Y * 100 + index.X;
    }

    public static void Long3DKernel(
        LongIndex3D index,
        ArrayView1D<long, Stride1D.Dense> data,
        long width,
        long height)
    {
        data[(index.Z * height + index.Y) * width + index.X] =
            index.Z * 10000 + index.Y * 100 + index.X;
    }

    public static void GroupedKernel(
        KernelIndex index, ArrayView1D<long, Stride1D.Dense> data, int groupSize)
    {
        data[index.GridIndex * groupSize + index.GroupIndex] =
            index.GridIndex * 100 + index.GroupIndex;
    }

    public static void ImplicitGridKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> mismatches,
        long length)
    {
        data[index] = Grid.GlobalThreadIndex;
        long groups = (length + Group.Dimension - 1) / Group.Dimension;
        mismatches[index] = Grid.Index == index / Group.Dimension
            && Grid.Dimension == groups ? 0 : 1;
    }

    public static void GroupedGridKernel(
        ArrayView1D<long, Stride1D.Dense> data,
        ArrayView1D<long, Stride1D.Dense> dimensions)
    {
        data[Grid.GlobalThreadIndex] = Grid.Index * 100 + Group.Index;
        dimensions[Grid.GlobalThreadIndex] = Grid.Dimension;
    }

    public static void GridStrideKernel(ArrayView1D<long, Stride1D.Dense> data)
    {
        Grid.GridStrideLoop(3, i => data[i] = i * 2);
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
        stream.MaxThreadsPerLaunch = 8;

        const int Length = 19;
        using var bufferInt = stream.Allocate1D<int>(Length);
        var viewInt = bufferInt.View;
        stream.Launch(
            (Index1D)Length, index => Kernels.Int1DKernel(index, viewInt, 7));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", bufferInt.GetAsArray1D()));

        using var buffer1D = stream.Allocate1D<long>(Length);
        var view1D = buffer1D.View;
        long bias = 7;
        stream.Launch(
            new LongIndex1D(Length),
            index => Kernels.Long1DKernel(index, view1D, bias));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", buffer1D.GetAsArray1D()));

        const long Width = 5;
        const long Height = 3;
        using var buffer2D = stream.Allocate1D<long>(Width * Height);
        var view2D = buffer2D.View;
        stream.Launch2D(
            new LongIndex2D(Width, Height),
            index => Kernels.Long2DKernel(index, view2D, Width));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", buffer2D.GetAsArray1D()));

        const long Depth = 2;
        using var buffer3D = stream.Allocate1D<long>(Width * Height * Depth);
        var view3D = buffer3D.View;
        stream.Launch3D(
            new LongIndex3D(Width, Height, Depth),
            index => Kernels.Long3DKernel(index, view3D, Width, Height));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", buffer3D.GetAsArray1D()));

        // Five groups of four threads run as chunks of two, two and one group
        const int GroupSize = 4;
        using var bufferGrouped = stream.Allocate1D<long>(5 * GroupSize);
        var viewGrouped = bufferGrouped.View;
        var config = new KernelConfig(5, GroupSize);
        stream.Launch(
            in config,
            index => Kernels.GroupedKernel(index, viewGrouped, GroupSize));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", bufferGrouped.GetAsArray1D()));

        // Grid intrinsics of an implicitly grouped launch, which runs in
        // groups of at most eight threads
        using var bufferImplicitGrid = stream.Allocate1D<long>(Length);
        using var bufferMismatches = stream.Allocate1D<int>(Length);
        var viewImplicitGrid = bufferImplicitGrid.View;
        var viewMismatches = bufferMismatches.View;
        stream.Launch(
            (Index1D)Length,
            index => Kernels.ImplicitGridKernel(
                index, viewImplicitGrid, viewMismatches, Length));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", bufferImplicitGrid.GetAsArray1D()));
        Console.WriteLine($"mismatches {bufferMismatches.GetAsArray1D().Sum()}");

        // Grid intrinsics of a grouped launch without a KernelIndex
        using var bufferGroupedGrid = stream.Allocate1D<long>(5 * GroupSize);
        using var bufferDimensions = stream.Allocate1D<long>(5 * GroupSize);
        var viewGroupedGrid = bufferGroupedGrid.View;
        var viewDimensions = bufferDimensions.View;
        stream.Launch(
            in config,
            _ => Kernels.GroupedGridKernel(viewGroupedGrid, viewDimensions));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", bufferGroupedGrid.GetAsArray1D()));
        Console.WriteLine(string.Join(" ", bufferDimensions.GetAsArray1D()));

        // A grid-stride loop of three groups of four threads, which run as
        // chunks of two and one group, over 36 elements
        using var bufferStride = stream.Allocate1D<long>(36);
        var viewStride = bufferStride.View;
        var strideConfig = new KernelConfig(3, GroupSize);
        stream.Launch(
            in strideConfig,
            _ => Kernels.GridStrideKernel(viewStride));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", bufferStride.GetAsArray1D()));
    }
}
