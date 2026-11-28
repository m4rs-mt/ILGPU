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
// size. Every thread compares the lowered 64-bit warp all-reduce, reduce, inclusive
// scan and exclusive scan with the native 32-bit ones (Metal) of the same values:
// the count of the running lanes, the sum of their linear indices and the rank of
// the lane.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    // The number of values that a thread writes, in pairs of the 32-bit and the
    // 64-bit form
    public const int Count = 10;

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
    }
}

static class Program
{
    static int Check(long[] values, int threads, int warpSize, ref int partial, ref string first, string shape)
    {
        int mismatches = 0;
        for (int t = 0; t < threads; t++)
        {
            int o = t * Kernels.Count;
            if (values[o] < warpSize)
                partial++;
            // A reduction is only valid in the first lane of a warp, in which the
            // inclusive scan of 1 is 1
            bool firstLane = values[o + 4] == 1;
            for (int k = 0; k < Kernels.Count; k += 2)
            {
                if (k == 6 && !firstLane)
                    continue;
                if (values[o + k] == values[o + k + 1])
                    continue;
                mismatches++;
                if (first.Length == 0)
                    first = $" ({shape} thread {t} value {k / 2}: native {values[o + k]}, lowered {values[o + k + 1]})";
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
            using var output = stream.Allocate1D<long>(threads * Kernels.Count);
            stream.Launch(new Index3D(s[0], s[1], s[2]), index => Kernels.Lanes3DKernel(index, output.View, width, height));
            stream.Synchronize();
            mismatches += Check(output.GetAsArray1D(), threads, warpSize, ref partial, ref first, $"{s[0]}x{s[1]}x{s[2]}");
        }
        Console.WriteLine($"3D mismatches {mismatches}{first}");
        Console.WriteLine($"3D partial warps {partial > 0}");
    }
}
