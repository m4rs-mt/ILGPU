// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpCollectivesMultiDimLaunches.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: WarpCollectivesMultiDimLaunches
// Implicitly grouped 2D and 3D launches whose extents are not multiples of the warp
// size. Every thread reports the 32-bit and the 64-bit warp all-reduce and inclusive
// scan of the same values (the 64-bit forms are lowered on some backends): the count
// of the running lanes, the sum of their linear indices and the rank of the lane.
// The kernels also report the grid index, the warp index and the lane index of
// every thread, so the host groups the threads into the warps the accelerator has
// formed and checks both results of every thread against the count of the lanes of
// its warp, the sum of their linear indices and the rank of the lane in its warp.

using System;
using System.Collections.Generic;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Count = 9;

    public static void Lanes2DKernel(
        Index2D index,
        ArrayView1D<long, Stride1D.Dense> output,
        int width)
    {
        int linear = index.X + index.Y * width;
        int offset = linear * Kernels.Count;
        output[offset] = Warp.AllReduce(1, (x, y) => x + y);
        output[offset + 1] = Warp.AllReduce(1L, (x, y) => x + y);
        output[offset + 2] = Warp.AllReduce(linear, (x, y) => x + y);
        output[offset + 3] = Warp.AllReduce((long)linear, (x, y) => x + y);
        output[offset + 4] = Warp.InclusiveScan(1, (x, y) => x + y);
        output[offset + 5] = Warp.InclusiveScan(1L, (x, y) => x + y);
        output[offset + 6] = Grid.Index;
        output[offset + 7] = Warp.Index;
        output[offset + 8] = Warp.LaneIndex;
    }

    public static void Lanes3DKernel(
        Index3D index,
        ArrayView1D<long, Stride1D.Dense> output,
        int width,
        int height)
    {
        int linear = index.X + index.Y * width + index.Z * width * height;
        int offset = linear * Kernels.Count;
        output[offset] = Warp.AllReduce(1, (x, y) => x + y);
        output[offset + 1] = Warp.AllReduce(1L, (x, y) => x + y);
        output[offset + 2] = Warp.AllReduce(linear, (x, y) => x + y);
        output[offset + 3] = Warp.AllReduce((long)linear, (x, y) => x + y);
        output[offset + 4] = Warp.InclusiveScan(1, (x, y) => x + y);
        output[offset + 5] = Warp.InclusiveScan(1L, (x, y) => x + y);
        output[offset + 6] = Grid.Index;
        output[offset + 7] = Warp.Index;
        output[offset + 8] = Warp.LaneIndex;
    }
}

static class Program
{
    /// <summary>
    /// Checks the 32-bit and 64-bit results of every thread against the values of
    /// its warp: the number of its lanes, the sum of their linear indices and the
    /// rank of the lane. <paramref name="width"/> is the number of threads of a row
    /// of the launch, which separates the warps of different rows if two warps of
    /// different rows report the same grid, warp and lane indices.
    /// </summary>
    static int Check(
        long[] values,
        int threads,
        int width,
        int warpSize,
        ref int partial,
        ref string first,
        string shape)
    {
        var positions = new HashSet<(long, long, long)>();
        for (int t = 0; t < threads; t++)
        {
            int o = t * Kernels.Count;
            positions.Add((values[o + 6], values[o + 7], values[o + 8]));
        }
        bool rows = positions.Count < threads;

        var warps = new Dictionary<(long, long, long), SortedDictionary<long, int>>();
        for (int t = 0; t < threads; t++)
        {
            int o = t * Kernels.Count;
            var key = (rows ? t / width : 0, values[o + 6], values[o + 7]);
            if (!warps.TryGetValue(key, out var lanes))
                warps.Add(key, lanes = new SortedDictionary<long, int>());
            lanes[values[o + 8]] = t;
        }

        int mismatches = 0;
        foreach (var lanes in warps.Values)
        {
            long count = lanes.Count;
            long sum = 0;
            foreach (int t in lanes.Values)
                sum += t;
            if (count < warpSize)
                partial++;

            long rank = 0;
            foreach (int t in lanes.Values)
            {
                rank++;
                int o = t * Kernels.Count;
                long[] expected = [count, count, sum, sum, rank, rank];
                for (int k = 0; k < 6; k++)
                {
                    if (values[o + k] != expected[k] && mismatches++ == 0 && first.Length == 0)
                    {
                        first = $" ({shape} thread {t} value {k / 2} {(k % 2 == 0 ? "32-bit" : "64-bit")}: " +
                            $"expected {expected[k]}, got {values[o + k]})";
                    }
                }
            }
        }
        return mismatches;
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        int warpSize = accelerator.WarpSize;

        int[][] shapes2D =
        [
            [10, 7], [33, 5], [100, 9], [300, 3], [1000, 2], [1500, 2], [31, 40], [17, 17], [1025, 3],
        ];
        int mismatches = 0, partial = 0;
        string first = string.Empty;
        foreach (var s in shapes2D)
        {
            int width = s[0];
            int threads = s[0] * s[1];
            using var output = stream.Allocate1D<long>(threads * Kernels.Count);
            stream.Launch(new Index2D(s[0], s[1]), index => Kernels.Lanes2DKernel(index, output.View, width));
            stream.Synchronize();
            mismatches += Check(output.GetAsArray1D(), threads, width, warpSize, ref partial, ref first, $"{s[0]}x{s[1]}");
        }
        Console.WriteLine($"2D mismatches {mismatches}{first}");
        Console.WriteLine($"2D partial warps {partial > 0}");

        int[][] shapes3D =
        [
            [10, 7, 3], [5, 5, 9], [33, 2, 7], [300, 2, 2], [3, 3, 100], [1025, 2, 2], [17, 31, 3],
        ];
        mismatches = 0;
        partial = 0;
        first = string.Empty;
        foreach (var s in shapes3D)
        {
            int width = s[0];
            int height = s[1];
            int threads = s[0] * s[1] * s[2];
            using var output = stream.Allocate1D<long>(threads * Kernels.Count);
            stream.Launch(new Index3D(s[0], s[1], s[2]), index => Kernels.Lanes3DKernel(index, output.View, width, height));
            stream.Synchronize();
            mismatches += Check(output.GetAsArray1D(), threads, width, warpSize, ref partial, ref first, $"{s[0]}x{s[1]}x{s[2]}");
        }
        Console.WriteLine($"3D mismatches {mismatches}{first}");
        Console.WriteLine($"3D partial warps {partial > 0}");
    }
}
