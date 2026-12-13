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
// size. Every thread reports the 32-bit and the 64-bit warp all-reduce, reduce,
// inclusive scan and exclusive scan of the same values (the 64-bit forms are lowered
// on some backends): the count of the running lanes, the sum of their linear indices,
// the rank of the lane and the sum of the linear indices of the lanes below it.
// The kernels also report the grid index, the warp index and the lane index of
// every thread, so the host groups the threads into the warps the accelerator has
// formed, checks that the lanes of every warp are exactly the lanes 0 to n - 1 of at
// most a warp, that no thread is reported twice or not at all, and checks both
// results of every thread against the values of its warp.

using System;
using System.Collections.Generic;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    // The number of values that a thread writes: the pairs of the 32-bit and the
    // 64-bit results, then the grid index, the warp index and the lane index
    public const int Count = 13;

    public static void Lanes2DKernel(
        Index2D index,
        ArrayView1D<long, Stride1D.Dense> output,
        int width) =>
        WriteLanes(output, index.X + index.Y * width);

    public static void Lanes3DKernel(
        Index3D index,
        ArrayView1D<long, Stride1D.Dense> output,
        int width,
        int height) =>
        WriteLanes(output, index.X + index.Y * width + index.Z * width * height);

    private static void WriteLanes(ArrayView1D<long, Stride1D.Dense> output, int linear)
    {
        int offset = linear * Count;
        output[offset] = Warp.AllReduce(1, (x, y) => x + y);
        output[offset + 1] = Warp.AllReduce(1L, (x, y) => x + y);
        output[offset + 2] = Warp.AllReduce(linear, (x, y) => x + y);
        output[offset + 3] = Warp.AllReduce((long)linear, (x, y) => x + y);
        output[offset + 4] = Warp.InclusiveScan(1, (x, y) => x + y);
        output[offset + 5] = Warp.InclusiveScan(1L, (x, y) => x + y);
        output[offset + 6] = Warp.Reduce(linear, (x, y) => x + y);
        output[offset + 7] = Warp.Reduce((long)linear, (x, y) => x + y);
        output[offset + 8] = Warp.ExclusiveScan(linear, 0, (x, y) => x + y);
        output[offset + 9] = Warp.ExclusiveScan((long)linear, 0L, (x, y) => x + y);
        output[offset + 10] = Grid.Index;
        output[offset + 11] = Warp.Index;
        output[offset + 12] = Warp.LaneIndex;
    }
}

static class Program
{
    /// <summary>
    /// Checks the 32-bit and 64-bit results of every thread against the values of
    /// its warp: the number of its lanes, the sum of their linear indices, the
    /// rank of the lane and the sum of the lanes below it, and that the warps,
    /// which the reported grid and warp indices form, consist of the lanes 0 to
    /// n - 1 with n at most the warp size, each lane reported by one thread.
    /// </summary>
    static int Check(
        long[] values,
        int threads,
        int warpSize,
        ref int partial,
        ref string first,
        string shape)
    {
        int mismatches = 0;
        string firstMismatch = first;
        void Report(string message)
        {
            if (mismatches == 0 && firstMismatch.Length == 0)
                firstMismatch = $" ({shape} {message})";
            mismatches++;
        }

        var warps = new Dictionary<(long, long), SortedDictionary<long, int>>();
        for (int t = 0; t < threads; t++)
        {
            int o = t * Kernels.Count;
            if (values[o + 10] < 0)
            {
                Report($"thread {t} reported nothing");
                continue;
            }
            var key = (values[o + 10], values[o + 11]);
            if (!warps.TryGetValue(key, out var lanes))
                warps.Add(key, lanes = new SortedDictionary<long, int>());
            long lane = values[o + 12];
            if (!lanes.TryAdd(lane, t))
                Report($"thread {t} reports lane {lane} of warp {key} again");
        }

        foreach (var (key, lanes) in warps)
        {
            long count = lanes.Count;
            long sum = 0;
            foreach (int t in lanes.Values)
                sum += t;
            if (count < warpSize)
                partial++;
            if (count > warpSize)
                Report($"warp {key} has {count} lanes");
            long nextLane = 0;
            bool contiguous = true;
            foreach (long lane in lanes.Keys)
                contiguous &= lane == nextLane++;
            if (!contiguous)
                Report($"the lanes of warp {key} are not 0 to {count - 1}");

            long rank = 0;
            long below = 0;
            foreach (int t in lanes.Values)
            {
                rank++;
                int o = t * Kernels.Count;
                long[] expected = [count, count, sum, sum, rank, rank, sum, sum, below, below];
                for (int k = 0; k < 10; k++)
                {
                    // A reduction is only valid in the first lane of a warp
                    if (k is 6 or 7 && rank != 1)
                        continue;
                    if (values[o + k] != expected[k])
                    {
                        Report($"thread {t} value {k / 2} {(k % 2 == 0 ? "32-bit" : "64-bit")}: " +
                            $"expected {expected[k]}, got {values[o + k]}");
                    }
                }
                below += t;
            }
        }

        first = firstMismatch;
        return mismatches;
    }

    // A buffer in which every value is -1, so that a thread that does not run is found
    static MemoryBuffer1D<long, Stride1D.Dense> Allocate(AcceleratorStream stream, int threads)
    {
        var values = new long[threads * Kernels.Count];
        Array.Fill(values, -1L);
        return stream.Allocate1D(values);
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
            using var output = Allocate(stream, threads);
            stream.Launch(new Index2D(s[0], s[1]), index => Kernels.Lanes2DKernel(index, output.View, width));
            stream.Synchronize();
            mismatches += Check(output.GetAsArray1D(), threads, warpSize, ref partial, ref first, $"{s[0]}x{s[1]}");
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
            using var output = Allocate(stream, threads);
            stream.Launch(new Index3D(s[0], s[1], s[2]), index => Kernels.Lanes3DKernel(index, output.View, width, height));
            stream.Synchronize();
            mismatches += Check(output.GetAsArray1D(), threads, warpSize, ref partial, ref first, $"{s[0]}x{s[1]}x{s[2]}");
        }
        Console.WriteLine($"3D mismatches {mismatches}{first}");
        Console.WriteLine($"3D partial warps {partial > 0}");
    }
}
