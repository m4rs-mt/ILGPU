// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupedSharedMemoryInvariants.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: GroupedSharedMemoryInvariants
// Explicitly grouped launches (KernelConfig) of a kernel without an index
// parameter, with 13 groups of g threads, where g is the requested group size
// clamped to accelerator.MaxNumThreadsPerGroup. Every launch has more than 64
// threads, so a shared-memory slot indexed by a global thread index would overrun
// the 64-element shared array. Each thread stores its global index into
// shared[Group.Index], passes Group.Barrier, reads the slot of the next thread of
// its group and computes Group.AllReduce(1). The host checks the recorded values
// and sets one error bit per violated invariant:
//   1: Group.Dimension != g or Grid.Dimension != 13
//   2: Group.Index or Grid.Index out of range
//   4: Warp.LaneIndex outside [0, Warp.Dimension)
//   8: Warp.Index * Warp.Dimension + Warp.LaneIndex != Group.Index
//  16: the neighbour read from shared memory is wrong
//  32: Group.AllReduce(1) != g
// Each line prints the requested group size, the number of threads that were not
// recorded and the OR of all error bits.
// Expected output: 6 0 0, 48 0 0

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    // Record layout: written, lane, warp index, warp dimension, group index,
    // group dimension, grid index, grid dimension, neighbour, all-reduce count.
    public const int Fields = 10;

    public static void SharedMemoryInvariantsKernel(
        ArrayView1D<int, Stride1D.Dense> values,
        int groupSize)
    {
        var shared = Group.GetSharedMemory<int>(64);

        int groupIdx = Group.Index;
        int global = (int)Grid.Index * groupSize + groupIdx;
        shared[groupIdx] = global;
        Group.Barrier();
        int neighbour = shared[(groupIdx + 1) % groupSize];
        int count = Group.AllReduce(1, 0, (a, b) => a + b);

        int offset = global * Fields;
        values[offset] = 1;
        values[offset + 1] = Warp.LaneIndex;
        values[offset + 2] = Warp.Index;
        values[offset + 3] = Warp.Dimension;
        values[offset + 4] = groupIdx;
        values[offset + 5] = Group.Dimension;
        values[offset + 6] = (int)Grid.Index;
        values[offset + 7] = (int)Grid.Dimension;
        values[offset + 8] = neighbour;
        values[offset + 9] = count;
    }
}

static class Program
{
    const int GridSize = 13;

    static void Check(int requested, int g, int[] v)
    {
        int unwritten = 0;
        int bits = 0;
        for (int t = 0; t < GridSize * g; ++t)
        {
            int o = t * Kernels.Fields;
            if (v[o] != 1)
            {
                ++unwritten;
                continue;
            }
            int lane = v[o + 1], warpIdx = v[o + 2], warpDim = v[o + 3];
            int groupIdx = v[o + 4], groupDim = v[o + 5];
            int gridIdx = v[o + 6], gridDim = v[o + 7];

            if (groupDim != g || gridDim != GridSize)
                bits |= 1;
            if (groupIdx < 0 || groupIdx >= g || gridIdx < 0 || gridIdx >= GridSize)
                bits |= 2;
            if (lane < 0 || lane >= warpDim)
                bits |= 4;
            if (warpIdx * warpDim + lane != groupIdx)
                bits |= 8;
            if (v[o + 8] != gridIdx * g + (groupIdx + 1) % g)
                bits |= 16;
            if (v[o + 9] != g)
                bits |= 32;
        }
        Console.WriteLine($"{requested} {unwritten} {bits}");
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        int[] requestedSizes = [6, 48];
        foreach (int requested in requestedSizes)
        {
            int g = Math.Min(requested, accelerator.MaxNumThreadsPerGroup);
            var config = new KernelConfig(gridDim: GridSize, groupDim: g);
            var records = new int[GridSize * g * Kernels.Fields];
            Array.Fill(records, -1);
            using var values = stream.Allocate1D(records);
            stream.Launch(in config, index => Kernels.SharedMemoryInvariantsKernel(
                values.View, g));
            stream.Synchronize();
            Check(requested, g, values.GetAsArray1D());
        }
    }
}
