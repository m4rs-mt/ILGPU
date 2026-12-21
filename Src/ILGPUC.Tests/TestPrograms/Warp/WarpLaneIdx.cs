// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpLaneIdx.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WarpLaneIdx
// Kernel stores Warp.LaneIndex into data for 20 threads, which span several CPU
// vector batches, and Warp.Dimension into warpDim. The lanes of a warp hold
// consecutive indices, so Warp.LaneIndex == index % Warp.Dimension on every
// backend. Prints data[0..3] and the number of i with data[i] != i % warpDim.
// Expected output: 0 1 2 3 0

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void WarpLaneIdxKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> warpDim)
    {
        if (index.X < data.IntLength)
        {
            data[index] = Warp.LaneIndex;
            if (index.X == 0)
                warpDim[0] = Warp.Dimension;
        }
    }
}

static class Program
{
    static void Main()
    {
        const int N = 20;

        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var buffer = stream.Allocate1D<int>(N);
        using var warpDim = stream.Allocate1D<int>(1);
        stream.Launch((Index1D)N, index => Kernels.WarpLaneIdxKernel(
            index, buffer.View, warpDim.View));
        stream.Synchronize();

        var data = buffer.GetAsArray1D();
        int ws = warpDim.GetAsArray1D()[0];
        for (int i = 0; i < 4; ++i)
            Console.WriteLine(data[i]);

        int mismatches = 0;
        for (int i = 0; i < N; ++i)
        {
            if (data[i] != i % ws)
                ++mismatches;
        }
        Console.WriteLine(mismatches);
    }
}
