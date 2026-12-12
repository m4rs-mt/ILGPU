// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupCollectivesLoopGroupSizes.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: GroupCollectivesLoopGroupSizes
// Group reductions, all-reduces, scans, predicate barriers and broadcasts,
// each alone in a loop of 32 calls from one call site whose next input
// depends on the result of the previous call, in groups of one thread, of a
// single warp, of a full and a short last warp, and of as many threads as the
// device allows. Group sizes are clamped to the maximum group size of the
// device.
// Expected output: a line "sizes N1 N2 ..." with the requested group sizes, then one
// "group N: reduce 0 all 0 inclusive 0 exclusive 0 popcount 0 and 0 or 0 broadcast 0"
// line per requested group size.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Iterations = 32;
    public const int Count = 8;

    /// <summary>
    /// The requested group sizes, which the program prints first.
    /// </summary>
    public static readonly int[] GroupSizes = [1, 5, 8, 32, 33, 64, 100, 256, 1000, 1024];

    static int Add(int first, int second) => first + second;

    public static void GroupReduceLoopKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int t = index.GroupIndex;
        int g = (int)index.GridIndex * Group.Dimension + t;
        int x = input[g];
        int result = 0;
        for (int i = 0; i < Iterations; ++i)
            result += Group.Reduce(x * (i + 1) + i, int.MinValue, XMath.Max);
        output[g * Count] = result;
    }

    public static void GroupAllReduceLoopKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int t = index.GroupIndex;
        int g = (int)index.GridIndex * Group.Dimension + t;
        int x = input[g];
        for (int i = 0; i < Iterations; ++i)
            x = Group.AllReduce(x, 0, Add) % 1000 + t * 7 + i;
        output[g * Count + 1] = x;
    }

    public static void GroupInclusiveScanLoopKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int t = index.GroupIndex;
        int g = (int)index.GridIndex * Group.Dimension + t;
        int x = input[g];
        for (int i = 0; i < Iterations; ++i)
            x = Group.InclusiveScan(x, 0, Add) % 1000 + (t ^ i);
        output[g * Count + 2] = x;
    }

    public static void GroupExclusiveScanLoopKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int t = index.GroupIndex;
        int g = (int)index.GridIndex * Group.Dimension + t;
        int x = input[g];
        for (int i = 0; i < Iterations; ++i)
            x = Group.ExclusiveScan(x, int.MinValue, XMath.Max) - (t ^ i) % 5;
        output[g * Count + 3] = x;
    }

    public static void GroupBarrierPopCountLoopKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int t = index.GroupIndex;
        int g = (int)index.GridIndex * Group.Dimension + t;
        int x = input[g];
        for (int i = 0; i < Iterations; ++i)
            x = Group.BarrierPopCount(((x + t) & 3) == 0) + t * 3 + i;
        output[g * Count + 4] = x;
    }

    public static void GroupBarrierAndLoopKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int t = index.GroupIndex;
        int g = (int)index.GridIndex * Group.Dimension + t;
        int x = input[g];
        for (int i = 0; i < Iterations; ++i)
            x = (Group.BarrierAnd(((x ^ t) & 15) != 3) ? 2 : 1) + x + t + i;
        output[g * Count + 5] = x;
    }

    public static void GroupBarrierOrLoopKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int t = index.GroupIndex;
        int g = (int)index.GridIndex * Group.Dimension + t;
        int x = input[g];
        for (int i = 0; i < Iterations; ++i)
            x = (Group.BarrierOr(((x + i) & 31) == t % 64) ? 3 : 1) + x % 1000 + i;
        output[g * Count + 6] = x;
    }

    public static void GroupBroadcastLoopKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int t = index.GroupIndex;
        int g = (int)index.GridIndex * Group.Dimension + t;
        int x = input[g];
        for (int i = 0; i < Iterations; ++i)
            x = Group.Broadcast(x, (i * 7 + 3) % Group.Dimension) + t + i;
        output[g * Count + 7] = x;
    }
}

static class Program
{
    static void Expect(int[] x, int kernel)
    {
        int n = x.Length;
        for (int i = 0; i < Kernels.Iterations; ++i)
        {
            switch (kernel)
            {
                case 1:
                {
                    int sum = 0;
                    foreach (int v in x) sum += v;
                    for (int t = 0; t < n; ++t) x[t] = sum % 1000 + t * 7 + i;
                    break;
                }
                case 2:
                {
                    int sum = 0;
                    for (int t = 0; t < n; ++t)
                    {
                        sum += x[t];
                        x[t] = sum % 1000 + (t ^ i);
                    }
                    break;
                }
                case 3:
                {
                    int max = int.MinValue;
                    for (int t = 0; t < n; ++t)
                    {
                        int v = x[t];
                        x[t] = max - (t ^ i) % 5;
                        max = Math.Max(max, v);
                    }
                    break;
                }
                case 4:
                {
                    int count = 0;
                    for (int t = 0; t < n; ++t) if (((x[t] + t) & 3) == 0) ++count;
                    for (int t = 0; t < n; ++t) x[t] = count + t * 3 + i;
                    break;
                }
                case 5:
                {
                    bool all = true;
                    for (int t = 0; t < n; ++t) all &= ((x[t] ^ t) & 15) != 3;
                    for (int t = 0; t < n; ++t) x[t] = (all ? 2 : 1) + x[t] + t + i;
                    break;
                }
                case 7:
                {
                    int value = x[(i * 7 + 3) % n];
                    for (int t = 0; t < n; ++t) x[t] = value + t + i;
                    break;
                }
                default:
                {
                    bool any = false;
                    for (int t = 0; t < n; ++t) any |= ((x[t] + i) & 31) == t % 64;
                    for (int t = 0; t < n; ++t) x[t] = (any ? 3 : 1) + x[t] % 1000 + i;
                    break;
                }
            }
        }
    }

    static void Run(AcceleratorStream stream, int requestedGroupDim)
    {
        const int GridDim = 5;
        int groupDim = Math.Min(requestedGroupDim, stream.Accelerator!.MaxNumThreadsPerGroup);
        int total = GridDim * groupDim;
        var inputData = new int[total];
        for (int i = 0; i < total; ++i)
            inputData[i] = (i * 37 + i / 7) % 101 - 50;

        using var input = stream.Allocate1D(inputData);
        using var output = stream.Allocate1D<int>(total * Kernels.Count);
        var config = new KernelConfig(GridDim, groupDim);
        stream.Launch(config, index => Kernels.GroupReduceLoopKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.GroupAllReduceLoopKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.GroupInclusiveScanLoopKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.GroupExclusiveScanLoopKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.GroupBarrierPopCountLoopKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.GroupBarrierAndLoopKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.GroupBarrierOrLoopKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.GroupBroadcastLoopKernel(index, input.View, output.View));
        stream.Synchronize();
        var r = output.GetAsArray1D();

        var mismatches = new int[Kernels.Count];
        for (int grid = 0; grid < GridDim; ++grid)
        {
            int start = grid * groupDim;
            var values = inputData.AsSpan(start, groupDim).ToArray();

            // A group reduction is only valid in the first thread
            int reduce = 0;
            for (int i = 0; i < Kernels.Iterations; ++i)
            {
                int max = int.MinValue;
                foreach (int v in values) max = Math.Max(max, v * (i + 1) + i);
                reduce += max;
            }
            if (r[start * Kernels.Count] != reduce) ++mismatches[0];

            for (int kernel = 1; kernel < Kernels.Count; ++kernel)
            {
                var x = (int[])values.Clone();
                Expect(x, kernel);
                for (int t = 0; t < groupDim; ++t)
                {
                    if (r[(start + t) * Kernels.Count + kernel] != x[t])
                        ++mismatches[kernel];
                }
            }
        }
        Console.WriteLine(
            $"group {requestedGroupDim}: reduce {mismatches[0]} all {mismatches[1]} " +
            $"inclusive {mismatches[2]} exclusive {mismatches[3]} " +
            $"popcount {mismatches[4]} and {mismatches[5]} or {mismatches[6]} " +
            $"broadcast {mismatches[7]}");
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        Console.WriteLine($"sizes {string.Join(' ', Kernels.GroupSizes)}");
        foreach (int groupDim in Kernels.GroupSizes)
            Run(stream, groupDim);
    }
}
