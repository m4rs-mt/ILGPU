// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupedKernelIndexInvariants.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: GroupedKernelIndexInvariants
// Explicitly grouped launches (KernelConfig) of a kernel that takes a KernelIndex,
// with 13 groups of g threads, where g is the requested group size clamped to
// accelerator.MaxNumThreadsPerGroup. Every thread records its thread-index values;
// the host checks them and sets one error bit per violated invariant:
//   1: Group.Dimension != g or Grid.Dimension != 13
//   2: Group.Index or Grid.Index out of range
//   4: Warp.LaneIndex outside [0, Warp.Dimension)
//   8: Warp.Index * Warp.Dimension + Warp.LaneIndex != Group.Index
//  16: index.GridIndex != Grid.Index or index.GroupIndex != Group.Index
//  32: Grid.GlobalThreadIndex != Grid.Index * g + Group.Index
// Each line prints the requested group size, the number of threads that were not
// recorded and the OR of all error bits.
// Expected output: 6 0 0, 48 0 0

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    // Record layout: written, lane, warp index, warp dimension, group index,
    // group dimension, grid index, grid dimension, global thread index,
    // index.GridIndex, index.GroupIndex.
    public const int Fields = 11;

    public static void KernelIndexInvariantsKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> values,
        int groupSize)
    {
        int global = (int)index.GridIndex * groupSize + index.GroupIndex;
        int offset = global * Fields;
        values[offset] = 1;
        values[offset + 1] = Warp.LaneIndex;
        values[offset + 2] = Warp.Index;
        values[offset + 3] = Warp.Dimension;
        values[offset + 4] = Group.Index;
        values[offset + 5] = Group.Dimension;
        values[offset + 6] = (int)Grid.Index;
        values[offset + 7] = (int)Grid.Dimension;
        values[offset + 8] = (int)Grid.GlobalThreadIndex;
        values[offset + 9] = (int)index.GridIndex;
        values[offset + 10] = index.GroupIndex;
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
            if (v[o + 9] != gridIdx || v[o + 10] != groupIdx)
                bits |= 16;
            if (v[o + 8] != gridIdx * g + groupIdx)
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
            stream.Launch(in config, index => Kernels.KernelIndexInvariantsKernel(
                index, values.View, g));
            stream.Synchronize();
            Check(requested, g, values.GetAsArray1D());
        }
    }
}
