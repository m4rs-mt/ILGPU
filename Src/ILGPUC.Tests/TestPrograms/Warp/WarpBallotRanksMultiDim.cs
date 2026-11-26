// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpBallotRanksMultiDim.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WarpBallotRanksMultiDim
// Exclusive and inclusive warp prefix sums of values that are 0 or 1, which count
// the lanes of a warp ballot below the current lane, in implicitly grouped 2D and
// 3D launches. A 10x7 extent runs as one block of 10x7 threads and a 4x2x4 extent
// as one block of 4x2x4 threads, so both blocks have several rows. The warps of a
// block are formed from the linear thread index in the block (X fastest), so the
// lanes below a thread are those with a smaller linear index in its warp, not
// those with a smaller X index.
// Expected output: 2D rank mismatches 0, 3D rank mismatches 0.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static int Bit(int x, int y, int z) => (x * 7 + y * 3 + z * 5) % 5 < 2 ? 1 : 0;

    public static void Ranks2DKernel(
        Index2D index,
        ArrayView1D<int, Stride1D.Dense> exclusive,
        ArrayView1D<int, Stride1D.Dense> inclusive,
        int width)
    {
        int bit = Bit(index.X, index.Y, 0);
        int linear = index.Y * width + index.X;
        exclusive[linear] = Warp.ExclusiveScan(bit, 0, (a, b) => a + b);
        inclusive[linear] = Warp.InclusiveScan(bit, (a, b) => a + b);
    }

    public static void Ranks3DKernel(
        Index3D index,
        ArrayView1D<int, Stride1D.Dense> exclusive,
        ArrayView1D<int, Stride1D.Dense> inclusive,
        int width,
        int height)
    {
        int bit = Bit(index.X, index.Y, index.Z);
        int linear = (index.Z * height + index.Y) * width + index.X;
        exclusive[linear] = Warp.ExclusiveScan(bit, 0, (a, b) => a + b);
        inclusive[linear] = Warp.InclusiveScan(bit, (a, b) => a + b);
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
        int warpSize = accelerator.WarpSize;

        const int Width = 10;
        const int Height = 7;
        using (var exclusive = stream.Allocate1D<int>(Width * Height))
        using (var inclusive = stream.Allocate1D<int>(Width * Height))
        {
            stream.Launch(
                new Index2D(Width, Height),
                index => Kernels.Ranks2DKernel(
                    index,
                    exclusive.View,
                    inclusive.View,
                    Width));
            stream.Synchronize();
            int mismatches = Count(
                exclusive.GetAsArray1D(),
                inclusive.GetAsArray1D(),
                Width,
                Height,
                1,
                warpSize);
            Console.WriteLine($"2D rank mismatches {mismatches}");
        }

        const int Width3D = 4;
        const int Height3D = 2;
        const int Depth3D = 4;
        const int Length3D = Width3D * Height3D * Depth3D;
        using (var exclusive = stream.Allocate1D<int>(Length3D))
        using (var inclusive = stream.Allocate1D<int>(Length3D))
        {
            stream.Launch(
                new Index3D(Width3D, Height3D, Depth3D),
                index => Kernels.Ranks3DKernel(
                    index,
                    exclusive.View,
                    inclusive.View,
                    Width3D,
                    Height3D));
            stream.Synchronize();
            int mismatches = Count(
                exclusive.GetAsArray1D(),
                inclusive.GetAsArray1D(),
                Width3D,
                Height3D,
                Depth3D,
                warpSize);
            Console.WriteLine($"3D rank mismatches {mismatches}");
        }
    }

    /// <summary>
    /// Counts the threads whose prefix sums differ from the number of set bits of
    /// the threads before them in their warp of the single block of the extent.
    /// </summary>
    static int Count(
        int[] exclusive,
        int[] inclusive,
        int width,
        int height,
        int depth,
        int warpSize)
    {
        int mismatches = 0;
        int below = 0;
        for (int linear = 0; linear < width * height * depth; ++linear)
        {
            if (linear % warpSize == 0)
                below = 0;
            int x = linear % width;
            int y = linear / width % height;
            int z = linear / (width * height);
            int bit = Kernels.Bit(x, y, z);
            if (exclusive[linear] != below || inclusive[linear] != below + bit)
                ++mismatches;
            below += bit;
        }
        return mismatches;
    }
}
