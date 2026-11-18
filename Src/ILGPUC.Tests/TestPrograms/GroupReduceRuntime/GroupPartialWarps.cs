// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupPartialWarps.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: GroupPartialWarps
// Group reductions and scans over groups whose last warp has fewer lanes than
// the group has warps (for example 33 threads with 32-lane warps), once and
// repeated in a loop without a barrier between the iterations. Group sizes
// are clamped to the maximum group size of the device.
// Expected output: one "group N: reduce 0 inclusive 0 exclusive 0 loop 0
// scan loop 0" line per configuration.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void GroupPartialWarpsKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int globalIndex = (int)index.GridIndex * Group.Dimension + index.GroupIndex;
        int v = input[globalIndex];
        int o = globalIndex * 5;
        output[o] = Group.AllReduce(v, 0, (a, b) => a + b);
        output[o + 1] = Group.InclusiveScan(v, 0, (a, b) => a + b);
        output[o + 2] = Group.ExclusiveScan(v, 0, (a, b) => a + b);

        int sum = 0;
        for (int k = 0; k < 8; ++k)
            sum += Group.AllReduce(v + k, 0, (a, b) => a + b) * (k + 1);
        output[o + 3] = sum;

        int scanSum = 0;
        for (int k = 0; k < 8; ++k)
        {
            scanSum += Group.InclusiveScan(v + k, 0, (a, b) => a + b) * (k + 1);
            scanSum += Group.ExclusiveScan(v * k, 0, (a, b) => a + b);
        }
        output[o + 4] = scanSum;
    }
}

static class Program
{
    static void Run(AcceleratorStream stream, int requestedGroupDim)
    {
        const int GridDim = 3;
        int groupDim = Math.Min(requestedGroupDim, stream.Accelerator!.MaxNumThreadsPerGroup);
        int total = GridDim * groupDim;
        var inputData = new int[total];
        for (int i = 0; i < total; ++i)
            inputData[i] = 1 + i % 3;

        using var input = stream.Allocate1D(inputData);
        using var output = stream.Allocate1D<int>(total * 5);
        stream.Launch(new KernelConfig(GridDim, groupDim), index =>
            Kernels.GroupPartialWarpsKernel(index, input.View, output.View));
        stream.Synchronize();
        var r = output.GetAsArray1D();

        int reduce = 0, inclusive = 0, exclusive = 0, loop = 0, scanLoop = 0;
        for (int grid = 0; grid < GridDim; ++grid)
        {
            int start = grid * groupDim;
            int groupTotal = 0;
            for (int i = start; i < start + groupDim; ++i)
                groupTotal += inputData[i];
            int loopTotal = 0;
            for (int k = 0; k < 8; ++k)
                loopTotal += (groupTotal + k * groupDim) * (k + 1);

            int prefix = 0;
            for (int i = start; i < start + groupDim; ++i)
            {
                // The inclusive scan of v + k is prefix + v + (i - start + 1) * k,
                // and the exclusive scan of v * k is prefix * k
                int position = i - start;
                int scanTotal = 0;
                for (int k = 0; k < 8; ++k)
                {
                    scanTotal += (prefix + inputData[i] + (position + 1) * k) * (k + 1);
                    scanTotal += prefix * k;
                }

                if (r[i * 5] != groupTotal) ++reduce;
                if (r[i * 5 + 1] != prefix + inputData[i]) ++inclusive;
                if (r[i * 5 + 2] != prefix) ++exclusive;
                if (r[i * 5 + 3] != loopTotal) ++loop;
                if (r[i * 5 + 4] != scanTotal) ++scanLoop;
                prefix += inputData[i];
            }
        }
        Console.WriteLine($"group {requestedGroupDim}: reduce {reduce} inclusive {inclusive} exclusive {exclusive} loop {loop} scan loop {scanLoop}");
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        Run(stream, 33);
        Run(stream, 65);
        Run(stream, 97);
        Run(stream, 130);
    }
}
