// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupBroadcastFirstLast.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: GroupBroadcastFirstLast
// Group.Broadcast of a FirstThreadValue returns the value of the first thread of each
// group, and of a LastThreadValue the value of the last thread. Runs several group
// sizes, of several warps where the device allows, so that the last thread can sit in
// another warp than the first.
// Expected output: first mismatches 0, last mismatches 0

using System;
using System.Collections.Generic;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void GroupBroadcastFirstLastKernel(
        ArrayView1D<int, Stride1D.Dense> first,
        ArrayView1D<int, Stride1D.Dense> last)
    {
        int global = (int)Grid.GlobalThreadIndex;
        int value = 10000 * (int)Grid.Index + Group.Index;
        first[global] = Group.Broadcast(new FirstThreadValue<int>(value));
        last[global] = Group.Broadcast(new LastThreadValue<int>(value));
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

        int warpSize = accelerator.WarpSize;
        int maxGroupSize = Math.Min(accelerator.MaxNumThreadsPerGroup, 1024);
        var groupSizes = new SortedSet<int>();
        foreach (int size in new[] { warpSize, warpSize * 4, maxGroupSize })
        {
            if (size <= maxGroupSize)
                groupSizes.Add(size);
        }

        const int GridSize = 4;
        int firstMismatches = 0;
        int lastMismatches = 0;
        foreach (int groupSize in groupSizes)
        {
            int total = GridSize * groupSize;
            using var first = stream.Allocate1D<int>(total);
            using var last = stream.Allocate1D<int>(total);
            stream.Launch(new KernelConfig(GridSize, groupSize), index =>
                Kernels.GroupBroadcastFirstLastKernel(first.View, last.View));
            stream.Synchronize();

            var f = first.GetAsArray1D();
            var l = last.GetAsArray1D();
            for (int group = 0; group < GridSize; ++group)
            {
                for (int thread = 0; thread < groupSize; ++thread)
                {
                    int i = group * groupSize + thread;
                    if (f[i] != 10000 * group)
                        ++firstMismatches;
                    if (l[i] != 10000 * group + groupSize - 1)
                        ++lastMismatches;
                }
            }
        }

        Console.WriteLine($"first mismatches {firstMismatches}");
        Console.WriteLine($"last mismatches {lastMismatches}");
    }
}
