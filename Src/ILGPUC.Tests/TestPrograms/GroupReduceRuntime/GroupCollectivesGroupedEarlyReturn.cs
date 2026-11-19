// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupCollectivesGroupedEarlyReturn.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: GroupCollectivesGroupedEarlyReturn
// Group reductions, all-reduces (sum and minimum), scans, broadcasts and
// predicate barriers in an explicitly grouped launch of 3 groups of 256
// threads (fewer if the device has smaller groups), whose threads beyond a
// count return before the collectives, so that whole warps of the last group,
// and the last lanes of one of its warps, reach no collective. The collectives
// combine the threads that reach them.
// Expected output: one "CASE: reduce 0 all 0 min 0 inclusive 0 exclusive 0
// broadcast 0 popcount 0 loop 0" line per case.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Count = 8;

    static int Add(int first, int second) => first + second;

    public static void GroupCollectivesEarlyReturnKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output,
        int count)
    {
        int g = (int)index.GridIndex * Group.Dimension + index.GroupIndex;
        if (g >= count)
            return;

        int v = input[g];
        int o = g * Count;
        int reduce = Group.Reduce(v, 0, Add);
        output[o] = index.GroupIndex == 0 ? reduce : 0;
        output[o + 1] = Group.AllReduce(v, 0, Add);
        output[o + 2] = Group.AllReduce(v + 100, int.MaxValue, XMath.Min);
        output[o + 3] = Group.InclusiveScan(v, 0, Add);
        output[o + 4] = Group.ExclusiveScan(v, 0, Add);
        output[o + 5] = Group.Broadcast(v, 0);
        output[o + 6] = Group.BarrierPopCount((v & 3) == 0);
        int x = v;
        for (int i = 0; i < 8; ++i)
            x = Group.AllReduce(x, 0, Add) % 1000 + i;
        output[o + 7] = x;
    }
}

static class Program
{
    const int GridDim = 3;

    static int GroupDim;

    static void Run(AcceleratorStream stream, string name, int count)
    {
        int total = GridDim * GroupDim;
        var inputData = new int[total];
        for (int i = 0; i < total; ++i)
            inputData[i] = (i * 37 + i / 7) % 101 - 50;

        using var input = stream.Allocate1D(inputData);
        using var output = stream.Allocate1D<int>(total * Kernels.Count);
        output.MemSetToZero(stream);
        stream.Launch(new KernelConfig(GridDim, GroupDim), index =>
            Kernels.GroupCollectivesEarlyReturnKernel(index, input.View, output.View, count));
        stream.Synchronize();
        var r = output.GetAsArray1D();

        int reduce = 0, all = 0, minimum = 0, inclusive = 0, exclusive = 0;
        int broadcast = 0, popCount = 0, loop = 0;
        for (int start = 0; start < count; start += GroupDim)
        {
            int end = Math.Min(start + GroupDim, count);
            int sum = 0, min = int.MaxValue, matches = 0;
            for (int i = start; i < end; ++i)
            {
                sum += inputData[i];
                min = Math.Min(min, inputData[i] + 100);
                if ((inputData[i] & 3) == 0) ++matches;
            }
            var x = new int[end - start];
            for (int i = start; i < end; ++i) x[i - start] = inputData[i];
            for (int k = 0; k < 8; ++k)
            {
                int s = 0;
                foreach (int v in x) s += v;
                for (int i = 0; i < x.Length; ++i) x[i] = s % 1000 + k;
            }

            int prefix = 0;
            for (int i = start; i < end; ++i)
            {
                int o = i * Kernels.Count;
                if (r[o] != (i == start ? sum : 0)) ++reduce;
                if (r[o + 1] != sum) ++all;
                if (r[o + 2] != min) ++minimum;
                if (r[o + 4] != prefix) ++exclusive;
                prefix += inputData[i];
                if (r[o + 3] != prefix) ++inclusive;
                if (r[o + 5] != inputData[start]) ++broadcast;
                if (r[o + 6] != matches) ++popCount;
                if (r[o + 7] != x[i - start]) ++loop;
            }
        }
        Console.WriteLine($"{name}: reduce {reduce} all {all} min {minimum} inclusive {inclusive} exclusive {exclusive} broadcast {broadcast} popcount {popCount} loop {loop}");
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        GroupDim = Math.Min(256, accelerator.MaxNumThreadsPerGroup);
        int quarter = GroupDim / 4;

        // With groups of 256 threads in warps of 32 lanes: 6 warps of the last
        // group return, 2 warps reach the collectives
        Run(stream, "whole warps", 2 * GroupDim + quarter);
        // One warp of the last group returns
        Run(stream, "one warp", 3 * GroupDim - GroupDim / 8);
        // 5 warps and the last 26 lanes of a warp of the last group return
        Run(stream, "partial warp", 2 * GroupDim + quarter + Math.Min(6, quarter - 1));
        // No thread returns
        Run(stream, "no return", 3 * GroupDim);
    }
}
