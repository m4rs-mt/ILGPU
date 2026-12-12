// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ImplicitLinearGroups.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ImplicitLinearGroups
// Implicitly grouped 2D and 3D launches run as a 1D grid over all threads of the
// extent: thread (x, y, z) has the linear id lin = (z * dimY + y) * dimX + x, and
// its group consists of the G consecutive linear ids of lin / G, where G is the
// group size of a 1D launch of the same number of threads. Every thread stores
// its group, grid and warp values at lin, which the host compares with this model
// and with a 1D launch of the same number of threads. A wrong index rebuild
// shows up as a thread that is hit more or less than once.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    const int Columns = 8;

    static void Store(ArrayView1D<int, Stride1D.Dense> o, int n, int lin)
    {
        o[lin] = Group.AllReduce(1, 0, (a, b) => a + b);
        o[n + lin] = Group.Broadcast(lin, 0);
        o[2 * n + lin] = Group.Index;
        o[3 * n + lin] = Group.Dimension;
        o[4 * n + lin] = (int)Grid.Index;
        o[5 * n + lin] = Warp.LaneIndex;
        o[6 * n + lin] = Warp.Index;
        Atomic.Add(ref o[(Columns - 1) * n + lin], 1);
    }

    public static void Linear1DKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> o, int n)
    {
        Store(o, n, index);
    }

    public static void Linear2DKernel(
        Index2D index, ArrayView1D<int, Stride1D.Dense> o, int width, int n)
    {
        Store(o, n, index.Y * width + index.X);
    }

    public static void Linear3DKernel(
        Index3D index,
        ArrayView1D<int, Stride1D.Dense> o,
        int width,
        int height,
        int n)
    {
        Store(o, n, (index.Z * height + index.Y) * width + index.X);
    }
}

static class Program
{
    const int Columns = 8;

    static readonly string[] Names =
    [
        "AllReduce", "Broadcast", "GroupIndex", "GroupDimension", "GridIndex",
        "LaneIndex", "WarpIndex", "Hits",
    ];

    static int[] Run(AcceleratorStream stream, int[] shape)
    {
        int n = 1;
        foreach (var dimension in shape)
            n *= dimension;
        using var buffer = stream.Allocate1D<int>((long)Columns * n);
        buffer.MemSetToZero(stream);
        var o = buffer.View;
        switch (shape.Length)
        {
            case 1:
                stream.Launch(
                    new Index1D(n),
                    index => Kernels.Linear1DKernel(index, o, n));
                break;
            case 2:
                int width2D = shape[0];
                stream.Launch(
                    new Index2D(shape[0], shape[1]),
                    index => Kernels.Linear2DKernel(index, o, width2D, n));
                break;
            default:
                int width3D = shape[0];
                int height3D = shape[1];
                stream.Launch(
                    new Index3D(shape[0], shape[1], shape[2]),
                    index => Kernels.Linear3DKernel(index, o, width3D, height3D, n));
                break;
        }
        stream.Synchronize();
        return buffer.GetAsArray1D();
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        int warpSize = accelerator.WarpSize;

        int[][] shapes =
        [
            [10, 7], [3, 100], [17, 17], [10, 7, 3], [100, 30], [1025, 1000], [5, 7, 40],
        ];
        foreach (var shape in shapes)
        {
            int n = 1;
            foreach (var dimension in shape)
                n *= dimension;
            var reference = Run(stream, [n]);
            var values = Run(stream, shape);
            int groupSize = reference[3 * n];

            // The all-reduce of a group whose last warp has fewer lanes than the
            // group has warps is wrong on some backends in 1D launches too, so it
            // is only compared with the 1D launch. Group.Dimension of the last
            // group is either the group size or its number of threads.
            var model = new int[Columns];
            var differences = new int[Columns];
            for (int lin = 0; lin < n; ++lin)
            {
                int group = lin / groupSize;
                int local = lin % groupSize;
                int[] expected =
                [
                    Math.Min(groupSize, n - group * groupSize), group * groupSize,
                    local, groupSize, group, local % warpSize, local / warpSize, 1,
                ];
                for (int column = 0; column < Columns; ++column)
                {
                    int value = values[column * n + lin];
                    if (column != 0 && value != expected[column] &&
                        !(column == 3 && value == expected[0]))
                    {
                        model[column]++;
                    }
                    if (value != reference[column * n + lin])
                        differences[column]++;
                }
            }

            var wrong = "";
            for (int column = 0; column < Columns; ++column)
            {
                if (model[column] + differences[column] > 0)
                {
                    wrong += $" {Names[column]}={model[column]}/{differences[column]}";
                }
            }
            Console.WriteLine(
                $"{string.Join("x", shape)} " +
                (wrong.Length == 0 ? "linear groups" : "wrong" + wrong));
        }
    }
}
