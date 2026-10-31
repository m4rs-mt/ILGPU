// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ImplicitIndexInvariants.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ImplicitIndexInvariants
// Implicitly grouped Index1D, Index2D and Index3D launches whose sizes are not
// multiples of the CPU vector width and span several CPU groups. Every thread
// records its thread-index values; the host checks the invariants that hold on
// every backend and sets one error bit per violated invariant:
//   1: Grid.Index * Group.Dimension + Group.Index != index
//   2: Warp.LaneIndex outside [0, Warp.Dimension)
//   4: Warp.Index * Warp.Dimension + Warp.LaneIndex != Group.Index
//   8: Grid.Dimension * Group.Dimension < n
//  16: Group.Index or Grid.Index outside [0, Group.Dimension) or [0, Grid.Dimension)
//  32: Group.AllReduce(1) of a full group != Group.Dimension, or a recorded
//      count != 0 for the partial last group (which does not run it)
// Each line prints the size, the number of elements that were not written and
// the OR of all error bits. Multi-dimensional launches check bits 2, 4 and 16
// only, because the GPU backends report the group and grid indices of the X
// axis. The last line compares accelerator.WarpSize with Warp.Dimension.
// Expected output: 1 0 0, 20 0 0, 37 0 0, 100 0 0, 300 0 0, 7x5 0 0, 3x4x5 0 0, True

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    // Record layout: written, lane, warp index, warp dimension, group index,
    // group dimension, grid index, grid dimension, all-reduce count.
    public const int Fields = 9;

    public static void Index1DInvariantsKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> values,
        int n)
    {
        // CUDA and OpenCL kernels return early for the threads that fill the
        // last group beyond the launch extent, and a group collective needs
        // every thread of its warps to take part (the butterfly shuffles read
        // the lanes of exited threads otherwise). Therefore only groups that
        // lie completely inside the extent run the collective. The condition
        // depends on group-uniform values only, so all threads of a group
        // agree on it. The partial last group records 0.
        int count = 0;
        if ((Grid.Index + 1) * Group.Dimension <= n)
            count = Group.AllReduce(1, 0, (a, b) => a + b);

        if (index.X < n)
        {
            int offset = index.X * Fields;
            values[offset] = 1;
            values[offset + 1] = Warp.LaneIndex;
            values[offset + 2] = Warp.Index;
            values[offset + 3] = Warp.Dimension;
            values[offset + 4] = Group.Index;
            values[offset + 5] = Group.Dimension;
            values[offset + 6] = (int)Grid.Index;
            values[offset + 7] = (int)Grid.Dimension;
            values[offset + 8] = count;
        }
    }

    public static void Index2DInvariantsKernel(
        Index2D index,
        ArrayView1D<int, Stride1D.Dense> values,
        int width,
        int n)
    {
        int linear = index.Y * width + index.X;
        if (linear < n)
            Record(values, linear * Fields);
    }

    public static void Index3DInvariantsKernel(
        Index3D index,
        ArrayView1D<int, Stride1D.Dense> values,
        int width,
        int height,
        int n)
    {
        int linear = (index.Z * height + index.Y) * width + index.X;
        if (linear < n)
            Record(values, linear * Fields);
    }

    static void Record(ArrayView1D<int, Stride1D.Dense> values, int offset)
    {
        values[offset] = 1;
        values[offset + 1] = Warp.LaneIndex;
        values[offset + 2] = Warp.Index;
        values[offset + 3] = Warp.Dimension;
        values[offset + 4] = Group.Index;
        values[offset + 5] = Group.Dimension;
        values[offset + 6] = (int)Grid.Index;
        values[offset + 7] = (int)Grid.Dimension;
    }
}

static class Program
{
    static int CheckLocal(int[] v, int o)
    {
        int lane = v[o + 1], warpIdx = v[o + 2], warpDim = v[o + 3];
        int groupIdx = v[o + 4], groupDim = v[o + 5];
        int gridIdx = v[o + 6], gridDim = v[o + 7];

        int bits = 0;
        if (lane < 0 || lane >= warpDim)
            bits |= 2;
        if (warpIdx * warpDim + lane != groupIdx)
            bits |= 4;
        if (groupIdx < 0 || groupIdx >= groupDim || gridIdx < 0 || gridIdx >= gridDim)
            bits |= 16;
        return bits;
    }

    static void Check1D(int n, int[] v)
    {
        int unwritten = 0;
        int bits = 0;
        for (int i = 0; i < n; ++i)
        {
            int o = i * Kernels.Fields;
            if (v[o] != 1)
            {
                ++unwritten;
                continue;
            }
            int groupIdx = v[o + 4], groupDim = v[o + 5];
            int gridIdx = v[o + 6], gridDim = v[o + 7];
            bits |= CheckLocal(v, o);
            if (gridIdx * groupDim + groupIdx != i)
                bits |= 1;
            if ((long)gridDim * groupDim < n)
                bits |= 8;
            bool fullGroup = (long)(gridIdx + 1) * groupDim <= n;
            if (v[o + 8] != (fullGroup ? groupDim : 0))
                bits |= 32;
        }
        Console.WriteLine($"{n} {unwritten} {bits}");
    }

    static void CheckLocalOnly(string label, int n, int[] v)
    {
        int unwritten = 0;
        int bits = 0;
        for (int i = 0; i < n; ++i)
        {
            int o = i * Kernels.Fields;
            if (v[o] != 1)
                ++unwritten;
            else
                bits |= CheckLocal(v, o);
        }
        Console.WriteLine($"{label} {unwritten} {bits}");
    }

    static int[] NewRecords(int n)
    {
        var data = new int[n * Kernels.Fields];
        Array.Fill(data, -1);
        return data;
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        int warpDim = -1;
        int[] sizes = [1, 20, 37, 100, 300];
        foreach (int n in sizes)
        {
            using var values = stream.Allocate1D(NewRecords(n));
            stream.Launch((Index1D)n, index => Kernels.Index1DInvariantsKernel(
                index, values.View, n));
            stream.Synchronize();
            var data = values.GetAsArray1D();
            Check1D(n, data);
            warpDim = data[3];
        }

        {
            const int X = 7, Y = 5;
            using var values = stream.Allocate1D(NewRecords(X * Y));
            stream.Launch(new Index2D(X, Y), index => Kernels.Index2DInvariantsKernel(
                index, values.View, X, X * Y));
            stream.Synchronize();
            CheckLocalOnly($"{X}x{Y}", X * Y, values.GetAsArray1D());
        }

        {
            const int X = 3, Y = 4, Z = 5;
            using var values = stream.Allocate1D(NewRecords(X * Y * Z));
            stream.Launch(new Index3D(X, Y, Z), index => Kernels.Index3DInvariantsKernel(
                index, values.View, X, Y, X * Y * Z));
            stream.Synchronize();
            CheckLocalOnly($"{X}x{Y}x{Z}", X * Y * Z, values.GetAsArray1D());
        }

        Console.WriteLine(accelerator.WarpSize == warpDim);
    }
}
