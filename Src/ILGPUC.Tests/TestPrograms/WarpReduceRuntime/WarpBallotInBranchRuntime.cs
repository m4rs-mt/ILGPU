// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpBallotInBranchRuntime.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WarpBallotInBranchRuntime
// Sums and prefix sums of 0 and 1 and integer sums in one arm of a conditional
// expression combine the values of the lanes taking that arm only: the even lanes
// of a warp count and rank the flags of the even lanes. Runs in groups of 5, 19,
// one warp and one lane more, and two warps (the lanes beyond the group size leave
// a short last warp). Prints the number of wrong values per kind, and the first
// wrong value.
// Expected output: "<kind> wrong 0" in every line.

using System;
using System.Linq;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void CountEvenKernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int flag = (input[index] & 4) != 0 ? 1 : 0;
        output[index] = Warp.LaneIndex % 2 == 0
            ? Warp.AllReduce(flag, (a, b) => a + b)
            : -1;
    }

    public static void InclusiveRankEvenKernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int flag = (input[index] & 4) != 0 ? 1 : 0;
        output[index] = Warp.LaneIndex % 2 == 0
            ? Warp.InclusiveScan(flag, (a, b) => a + b)
            : -1;
    }

    public static void ExclusiveRankEvenKernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int flag = (input[index] & 4) != 0 ? 1 : 0;
        output[index] = Warp.LaneIndex % 2 == 0
            ? Warp.ExclusiveScan(flag, 0, (a, b) => a + b)
            : -1;
    }

    public static void SumEvenKernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        output[index] = Warp.LaneIndex % 2 == 0
            ? Warp.AllReduce(value, (a, b) => a + b)
            : -1;
    }
}

static class Program
{
    const int GridSize = 3;

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        int warpSize = accelerator.WarpSize;
        int[] sizes = [5, 19, warpSize, warpSize + 1, 2 * warpSize];
        // The CPU groups are a warp of up to the warp size
        sizes = sizes.Where(size => size <= accelerator.MaxNumThreadsPerGroup)
            .ToArray();

        Report("count even", Check(
            stream, warpSize, sizes, CountEven,
            even => Enumerable.Repeat(even.Sum(v => Flag(v)), even.Length)
                .ToArray()));
        Report("inclusive rank even", Check(
            stream, warpSize, sizes, InclusiveRankEven,
            even => Prefix(even, inclusive: true)));
        Report("exclusive rank even", Check(
            stream, warpSize, sizes, ExclusiveRankEven,
            even => Prefix(even, inclusive: false)));
        Report("sum even", Check(
            stream, warpSize, sizes, SumEven,
            even => Enumerable.Repeat(even.Sum(), even.Length).ToArray()));
    }

    /// <summary>
    /// A scrambled value with both signs.
    /// </summary>
    static int Next(int i) => (int)((i * 2654435761L) % 100003) - 50000 + i % 3;

    static int Flag(int value) => (value & 4) != 0 ? 1 : 0;

    /// <summary>
    /// The inclusive or exclusive prefix sums of the flags of the even lanes.
    /// </summary>
    static int[] Prefix(int[] even, bool inclusive)
    {
        var result = new int[even.Length];
        int sum = 0;
        for (int i = 0; i < even.Length; ++i)
        {
            if (inclusive)
                sum += Flag(even[i]);
            result[i] = sum;
            if (!inclusive)
                sum += Flag(even[i]);
        }
        return result;
    }

    static void Report(string kind, (int Wrong, string First) result) =>
        Console.WriteLine($"{kind} wrong {result.Wrong}{result.First}");

    /// <summary>
    /// Runs a kernel in groups of all sizes and returns the number of values that
    /// differ from the expected values of the even lanes of their warps (odd lanes
    /// give -1), given the input values of these lanes.
    /// </summary>
    static (int Wrong, string First) Check(
        AcceleratorStream stream,
        int warpSize,
        int[] sizes,
        Func<AcceleratorStream, int[], int, int[]> run,
        Func<int[], int[]> expected)
    {
        int wrong = 0;
        string first = string.Empty;
        foreach (int size in sizes)
        {
            var inputData = Enumerable.Range(0, GridSize * size).Select(Next)
                .ToArray();
            var values = run(stream, inputData, size);
            for (int group = 0; group < GridSize; ++group)
            {
                for (int warp = 0; warp * warpSize < size; ++warp)
                {
                    int start = group * size + warp * warpSize;
                    int lanes = Math.Min(warpSize, size - warp * warpSize);
                    var even = Enumerable.Range(0, lanes)
                        .Where(lane => lane % 2 == 0)
                        .Select(lane => inputData[start + lane])
                        .ToArray();
                    var warpExpected = expected(even);
                    for (int lane = 0; lane < lanes; ++lane)
                    {
                        int expectedValue = lane % 2 == 0
                            ? warpExpected[lane / 2]
                            : -1;
                        if (values[start + lane] != expectedValue && wrong++ == 0)
                        {
                            first = $" (group {size}, thread {start + lane}: " +
                                $"{values[start + lane]}, expected {expectedValue})";
                        }
                    }
                }
            }
        }
        return (wrong, first);
    }

    static int[] CountEven(AcceleratorStream stream, int[] data, int groupSize)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(new KernelConfig(GridSize, groupSize), index =>
            Kernels.CountEvenKernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] InclusiveRankEven(
        AcceleratorStream stream,
        int[] data,
        int groupSize)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(new KernelConfig(GridSize, groupSize), index =>
            Kernels.InclusiveRankEvenKernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] ExclusiveRankEven(
        AcceleratorStream stream,
        int[] data,
        int groupSize)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(new KernelConfig(GridSize, groupSize), index =>
            Kernels.ExclusiveRankEvenKernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] SumEven(AcceleratorStream stream, int[] data, int groupSize)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(new KernelConfig(GridSize, groupSize), index =>
            Kernels.SumEvenKernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }
}
