// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupPredicateBarrierExchange.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: GroupPredicateBarrierExchange
// Checks that an unused Group.BarrierOr or Group.BarrierPopCount publishes the
// shared-memory writes of a group to all its threads, as Group.Barrier does:
// every thread writes its value to shared memory, calls the predicate barrier and
// reads the value of the thread one warp further on in the same group, which is
// a lane of another warp when the group has several warps. Launches of 4096
// threads and of a partially filled last group are checked. A missing fence is a
// memory-ordering race and need not show up on every device, so the barrier
// scopes emitted for the predicate barriers are pinned by the backend source
// tests; this test adds the observable behavior. Every line is a mismatch
// count, so the output is the same for every warp size and group size.
// Expected output: 0 0 0 0

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void GroupPredicateBarrierOrExchangeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output,
        ArrayView1D<int, Stride1D.Dense> dimensions)
    {
        var shared = Group.GetSharedMemory<int>(1024);
        int groupIndex = Group.Index;
        int groupDimension = Group.Dimension;
        if (index.X == 0)
        {
            dimensions[0] = groupDimension;
            dimensions[1] = Warp.Dimension;
        }

        shared[groupIndex] = index.X * 3 + 1;
        Group.BarrierOr(false);

        int partner = (groupIndex + Warp.Dimension) % groupDimension;
        // The last group of a launch may be partially filled
        if (index.X - groupIndex + partner >= output.IntLength)
            partner = groupIndex;
        output[index] = shared[partner];
    }

    public static void GroupPredicateBarrierPopCountExchangeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output,
        ArrayView1D<int, Stride1D.Dense> dimensions)
    {
        var shared = Group.GetSharedMemory<int>(1024);
        int groupIndex = Group.Index;
        int groupDimension = Group.Dimension;
        if (index.X == 0)
        {
            dimensions[0] = groupDimension;
            dimensions[1] = Warp.Dimension;
        }

        shared[groupIndex] = index.X * 3 + 1;
        Group.BarrierPopCount(false);

        int partner = (groupIndex + Warp.Dimension) % groupDimension;
        if (index.X - groupIndex + partner >= output.IntLength)
            partner = groupIndex;
        output[index] = shared[partner];
    }
}

static class Program
{
    static int Mismatches(int[] result, int groupSize, int warpSize)
    {
        int mismatches = 0;
        for (int i = 0; i < result.Length; ++i)
        {
            int groupStart = i / groupSize * groupSize;
            int partner = groupStart + (i - groupStart + warpSize) % groupSize;
            if (partner >= result.Length)
                partner = i;
            if (result[i] != partner * 3 + 1)
                ++mismatches;
        }
        return mismatches;
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var dimensions = stream.Allocate1D(new int[2]);
        int groupSize = 0;
        int warpSize;
        const int FullLaunch = 4096;

        foreach (bool popCount in new[] { false, true })
        {
            for (int s = 0; s < 2; ++s)
            {
                int n = s == 0 ? FullLaunch : Math.Max(groupSize * 3 / 4 + 5, 20);
                using var output = stream.Allocate1D(new int[n]);
                if (popCount)
                {
                    stream.Launch((Index1D)n, index =>
                        Kernels.GroupPredicateBarrierPopCountExchangeKernel(
                            index, output.View, dimensions.View));
                }
                else
                {
                    stream.Launch((Index1D)n, index =>
                        Kernels.GroupPredicateBarrierOrExchangeKernel(
                            index, output.View, dimensions.View));
                }
                stream.Synchronize();
                // Group.Dimension of a launch is the group size of its first thread
                var dims = dimensions.GetAsArray1D();
                groupSize = dims[0];
                warpSize = dims[1];
                Console.WriteLine(
                    Mismatches(output.GetAsArray1D(), groupSize, warpSize));
            }
        }
    }
}
