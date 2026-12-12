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
// Checks that an unused Group.BarrierOr, Group.BarrierAnd or Group.BarrierPopCount
// publishes the
// shared-memory writes of a group to all its threads, as Group.Barrier does:
// every thread writes its value to shared memory, calls the predicate barrier and
// reads the value of the thread one warp further on in the same group, which is
// a lane of another warp when the group has several warps. A launch of 4096 threads
// and a launch of 4101 threads, whose last group is partially filled (a launch that
// is not partial counts as a mismatch), are checked. A missing fence is a
// memory-ordering race and need not show up on every device, so the barrier
// scopes emitted for the predicate barriers are pinned by the backend source
// tests; this test adds the observable behavior. Every line is a mismatch
// count, so the output is the same for every warp size and group size.
// Expected output: 0 0 0 0 0 0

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
        // The group dimension of every thread: it is that of the last group as well
        dimensions[2 + index.X] = groupDimension;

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
        // The group dimension of every thread: it is that of the last group as well
        dimensions[2 + index.X] = groupDimension;

        shared[groupIndex] = index.X * 3 + 1;
        Group.BarrierPopCount(false);

        int partner = (groupIndex + Warp.Dimension) % groupDimension;
        if (index.X - groupIndex + partner >= output.IntLength)
            partner = groupIndex;
        output[index] = shared[partner];
    }

    public static void GroupPredicateBarrierAndExchangeKernel(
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
        // The group dimension of every thread: it is that of the last group as well
        dimensions[2 + index.X] = groupDimension;

        shared[groupIndex] = index.X * 3 + 1;
        Group.BarrierAnd(true);

        int partner = (groupIndex + Warp.Dimension) % groupDimension;
        if (index.X - groupIndex + partner >= output.IntLength)
            partner = groupIndex;
        output[index] = shared[partner];
    }
}

static class Program
{
    static int Mismatches(int[] result, int[] dimensions)
    {
        int groupSize = dimensions[0];
        int warpSize = dimensions[1];
        int mismatches = 0;
        for (int i = 0; i < result.Length; ++i)
        {
            // The group dimension that a thread reports is that of its own group,
            // which a partially filled last group may report differently
            int groupDimension = dimensions[2 + i];
            int groupStart = i / groupSize * groupSize;
            int partner = groupStart + (i - groupStart + warpSize) % groupDimension;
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

        const int FullLaunch = 4096;

        foreach (int kind in new[] { 0, 1, 2 })
        {
            for (int s = 0; s < 2; ++s)
            {
                int n = s == 0 ? FullLaunch : FullLaunch + 5;
                using var output = stream.Allocate1D(new int[n]);
                using var dimensions = stream.Allocate1D(new int[n + 2]);
                if (kind == 0)
                {
                    stream.Launch((Index1D)n, index =>
                        Kernels.GroupPredicateBarrierOrExchangeKernel(
                            index, output.View, dimensions.View));
                }
                else if (kind == 1)
                {
                    stream.Launch((Index1D)n, index =>
                        Kernels.GroupPredicateBarrierPopCountExchangeKernel(
                            index, output.View, dimensions.View));
                }
                else
                {
                    stream.Launch((Index1D)n, index =>
                        Kernels.GroupPredicateBarrierAndExchangeKernel(
                            index, output.View, dimensions.View));
                }
                stream.Synchronize();
                // Group.Dimension of a launch is the group size of its first thread
                var dims = dimensions.GetAsArray1D();
                int mismatches = Mismatches(output.GetAsArray1D(), dims);
                // The second launch must not fill its last group
                if (s == 1 && n % dims[0] == 0)
                    ++mismatches;
                Console.WriteLine(mismatches);
            }
        }
    }
}
