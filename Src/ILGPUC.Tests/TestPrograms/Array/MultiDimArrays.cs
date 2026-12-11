// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MultiDimArrays.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: MultiDimArrays
// Kernels create local 2D and 3D arrays with new T[,] and new T[,,], fill them in
// loops bounded by GetLength, read their lengths (also with a length index that is
// not a constant), hold structures, are created inside a loop and report their
// bounds. A further kernel allocates empty multi-dimensional arrays of which
// only some dimensions are zero, which keep their non-zero dimension lengths.
// Expected output: one line per lane and kernel.

using System;
using ILGPU;
using ILGPU.Runtime;

struct Pair
{
    public int First;
    public int Second;
}

static class Kernels
{
    public static void GridKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        var grid = new int[2, 3];
        for (int row = 0; row < grid.GetLength(0); ++row)
        {
            for (int column = 0; column < grid.GetLength(1); ++column)
                grid[row, column] = row * 10 + column + index;
        }
        output[index] = grid[1, 2] * 100 + grid.Length + grid.GetLength(1);
    }

    public static void CubeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        var cube = new long[2, 2, 2];
        cube[1, 0, 1] = index + 5;
        output[index] = (int)(cube[1, 0, 1] + cube.GetLength(2) + cube[0, 0, 0]);
    }

    public static void DynamicLengthKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        var grid = new int[2, 3];
        output[index] = grid.GetLength(index % 2) * 10 + grid.GetLength(1 - index % 2);
    }

    public static void StructKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        var pairs = new Pair[2, 2];
        pairs[index % 2, 1] = new Pair { First = index, Second = index * 2 };
        var pair = pairs[index % 2, 1];
        output[index] = pair.First + pair.Second + pairs[0, 0].First;
    }

    public static void LoopKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int sum = 0;
        for (int i = 0; i < 3; ++i)
        {
            var scratch = new int[2, 2];
            scratch[0, 1] = i + index;
            scratch[1, 0] = scratch[0, 1] * 2;
            sum += scratch[1, 0] + scratch[0, 0];
        }
        output[index] = sum;
    }

    public static void BoundsKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        var grid = new int[2, 3];
        output[index] = grid.GetLowerBound(1) * 100 + grid.GetUpperBound(index % 2);
    }

    public static void EmptyKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        var empty = new int[0, 5];
        var cube = new long[3, 0, 4];
        output[index] =
            empty.GetLength(0) * 10000 + empty.GetLength(1) * 1000 +
            cube.GetLength(0) * 100 + cube.GetLength(1) * 10 +
            cube.GetLength(2) + empty.Length + cube.Length + index;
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

        using var output = stream.Allocate1D<int>(4);
        var view = output.View;

        stream.Launch((Index1D)4, i => Kernels.GridKernel(i, view));
        stream.Synchronize();
        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);

        stream.Launch((Index1D)4, i => Kernels.CubeKernel(i, view));
        stream.Synchronize();
        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);

        stream.Launch((Index1D)4, i => Kernels.DynamicLengthKernel(i, view));
        stream.Synchronize();
        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);

        stream.Launch((Index1D)4, i => Kernels.StructKernel(i, view));
        stream.Synchronize();
        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);

        stream.Launch((Index1D)4, i => Kernels.LoopKernel(i, view));
        stream.Synchronize();
        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);

        stream.Launch((Index1D)4, i => Kernels.BoundsKernel(i, view));
        stream.Synchronize();
        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);

        stream.Launch((Index1D)4, i => Kernels.EmptyKernel(i, view));
        stream.Synchronize();
        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}
