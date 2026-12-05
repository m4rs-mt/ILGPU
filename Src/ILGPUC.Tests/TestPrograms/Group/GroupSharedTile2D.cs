// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupSharedTile2D.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: GroupSharedTile2D
// One group of 8 threads exchanges values through a 4x2 tile of 2D shared
// memory across a barrier. Thread t writes tile[t % 4, t / 4] = 10 * t + 1,
// waits at the barrier and reads tile[3 - t % 4, 1 - t / 4], the value of
// thread 7 - t.
// Expected output: 71 61 51 41 31 21 11 1

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void Tile2DKernel(ArrayView1D<int, Stride1D.Dense> output)
    {
        var tile = Group.GetSharedMemory2D<int, Stride2D.DenseX>(new Index2D(4, 2));
        int t = Group.Index;
        tile[t % 4, t / 4] = 10 * t + 1;
        Group.Barrier();
        output[t] = tile[3 - t % 4, 1 - t / 4];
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

        using var buffer = stream.Allocate1D<int>(8);
        var config = new KernelConfig(1, 8);
        stream.Launch(in config, _ => Kernels.Tile2DKernel(buffer.View));
        stream.Synchronize();
        foreach (var v in buffer.GetAsArray1D())
            Console.WriteLine(v);
    }
}
