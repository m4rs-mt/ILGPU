// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: EdgeGroupDimensions.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: EdgeGroupDimensions
// Implicitly grouped launches with a single partial group and with a partial last
// group along X. Every thread records its group and grid values at its own element.
// The host checks that the values describe the launched group size in every group,
// including partial ones, and sets one error bit per violated invariant. The launched
// group size is the default group size G, except for a launch of N threads that fits
// in one group on CUDA, ROCm and OpenCL, which launches one group of N threads: then
// it is N, which is at most the maximum group size of the kernel. The kernels of this
// program are small and use no shared memory, so the host expects their limit to be
// that of the accelerator. Metal and the CPU launch groups of G threads and a partial
// last group.
//    1: Group.Dimension differs between threads
//    2: Group.Dimension != the launched group size
//    4: Grid.Index * Group.Dimension + Group.Index != index.X, or
//       Grid.GlobalThreadIndex != index.X
//    8: Grid.Dimension != ceil(X / launched group size), or Grid.Dimension differs
//       between threads
//   16: Group.Index or Grid.Index outside [0, Group.Dimension) or [0, Grid.Dimension)
// Multi-dimensional launches check bits 1, 2 and 16 only, because backends may
// linearize them into one-dimensional grids. Each line prints the extent, the number
// of elements that were not written and the OR of all error bits.
// Expected output: every line is "<extent> 0 0"

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    // Record layout: written, index.X, group index, group dimension, grid index,
    // grid dimension, global thread index.
    public const int Fields = 7;

    public static void EdgeDimensions1DKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> values,
        int n)
    {
        if (index.X < n)
            Record(values, index.X * Fields, index.X);
    }

    public static void EdgeDimensions2DKernel(
        Index2D index,
        ArrayView1D<int, Stride1D.Dense> values,
        int width,
        int height)
    {
        if (index.X < width && index.Y < height)
            Record(values, (index.Y * width + index.X) * Fields, index.X);
    }

    public static void EdgeDimensions3DKernel(
        Index3D index,
        ArrayView1D<int, Stride1D.Dense> values,
        int width,
        int height,
        int depth)
    {
        if (index.X < width && index.Y < height && index.Z < depth)
        {
            int linear = (index.Z * height + index.Y) * width + index.X;
            Record(values, linear * Fields, index.X);
        }
    }

    static void Record(ArrayView1D<int, Stride1D.Dense> values, int offset, int x)
    {
        values[offset] = 1;
        values[offset + 1] = x;
        values[offset + 2] = Group.Index;
        values[offset + 3] = Group.Dimension;
        values[offset + 4] = (int)Grid.Index;
        values[offset + 5] = (int)Grid.Dimension;
        values[offset + 6] = (int)Grid.GlobalThreadIndex;
    }
}

static class Program
{
    static void Check(
        string label,
        int[] v,
        int count,
        int x,
        int groupSize,
        int mask)
    {
        int unwritten = 0;
        int bits = 0;
        int firstGroupDim = -1;
        int firstGridDim = -1;
        int expectedGridDim = (x + groupSize - 1) / groupSize;
        for (int i = 0; i < count; ++i)
        {
            int o = i * Kernels.Fields;
            if (v[o] != 1)
            {
                ++unwritten;
                continue;
            }
            int indexX = v[o + 1];
            int groupIdx = v[o + 2], groupDim = v[o + 3];
            int gridIdx = v[o + 4], gridDim = v[o + 5];
            int global = v[o + 6];

            if (firstGroupDim < 0)
                firstGroupDim = groupDim;
            if (firstGridDim < 0)
                firstGridDim = gridDim;
            if (groupDim != firstGroupDim)
                bits |= 1;
            if (groupDim != groupSize)
                bits |= 2;
            if ((long)gridIdx * groupDim + groupIdx != indexX || global != indexX)
                bits |= 4;
            if (gridDim != expectedGridDim || gridDim != firstGridDim)
                bits |= 8;
            if (groupIdx < 0 || groupIdx >= groupDim ||
                gridIdx < 0 || gridIdx >= gridDim)
            {
                bits |= 16;
            }
        }
        Console.WriteLine($"{label} {unwritten} {bits & mask}");
    }

    static int[] NewRecords(int count)
    {
        var data = new int[count * Kernels.Fields];
        Array.Fill(data, -1);
        return data;
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        int defaultGroupSize = stream.ComputeKernelConfig(1).GroupSize;

        // CUDA, ROCm and OpenCL launch a launch that fits in one group as one
        // group of the size of the launch
        bool singleGroupShortcut = accelerator.AcceleratorType is
            AcceleratorType.Cuda or AcceleratorType.ROCm or AcceleratorType.OpenCL;
        int GroupSizeOf(int threads) =>
            singleGroupShortcut && threads <= accelerator.MaxNumThreadsPerGroup
                ? threads
                : defaultGroupSize;

        int[] sizes = [20, 513, 600, 1000, 1500];
        foreach (int n in sizes)
        {
            using var values = stream.Allocate1D(NewRecords(n));
            stream.Launch((Index1D)n, index => Kernels.EdgeDimensions1DKernel(
                index, values.View, n));
            stream.Synchronize();
            Check($"{n}", values.GetAsArray1D(), n, n, GroupSizeOf(n), 31);
        }

        {
            const int X = 600, Y = 3;
            using var values = stream.Allocate1D(NewRecords(X * Y));
            stream.Launch(new Index2D(X, Y), index => Kernels.EdgeDimensions2DKernel(
                index, values.View, X, Y));
            stream.Synchronize();
            Check($"{X}x{Y}", values.GetAsArray1D(), X * Y, X, GroupSizeOf(X * Y), 19);
        }

        {
            const int X = 600, Y = 2, Z = 3;
            using var values = stream.Allocate1D(NewRecords(X * Y * Z));
            stream.Launch(new Index3D(X, Y, Z), index => Kernels.EdgeDimensions3DKernel(
                index, values.View, X, Y, Z));
            stream.Synchronize();
            Check(
                $"{X}x{Y}x{Z}",
                values.GetAsArray1D(),
                X * Y * Z,
                X,
                GroupSizeOf(X * Y * Z),
                19);
        }
    }
}
