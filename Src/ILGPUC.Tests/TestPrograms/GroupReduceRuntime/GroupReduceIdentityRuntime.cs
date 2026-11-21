// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupReduceIdentityRuntime.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: GroupReduceIdentityRuntime
// Group reductions and all-reduces with the identities 5 and 0 of an addition,
// 100 of a maximum, 0.5 of a float addition and -100 of a long minimum, in
// explicitly grouped launches of 8, 32, 33, 64, 65 and 256 threads (clamped to the maximum group size of the device). A
// reduction does not use its identity: its result combines the values of all
// threads of the group.
// Expected output: one "group N: reduce five 0 all five 0 reduce zero 0 all
// zero 0 max 0 float 0 long min 0" line per requested group size, which counts
// the mismatches.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Count = 7;

    static int Add(int first, int second) => first + second;

    static int GetIndex(KernelIndex index) =>
        (int)index.GridIndex * Group.Dimension + index.GroupIndex;

    public static void ReduceAddFiveKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        int result = Group.Reduce(input[g], 5, Add);
        if (index.GroupIndex == 0)
            output[g * Count] = result;
    }

    public static void AllReduceAddFiveKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 1] = Group.AllReduce(input[g], 5, Add);
    }

    public static void ReduceAddZeroKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        int result = Group.Reduce(input[g], 0, Add);
        if (index.GroupIndex == 0)
            output[g * Count + 2] = result;
    }

    public static void AllReduceAddZeroKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 3] = Group.AllReduce(input[g], 0, Add);
    }

    public static void AllReduceMaxHundredKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 4] = Group.AllReduce(input[g], 100, XMath.Max);
    }

    public static void AllReduceFloatAddHalfKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        float sum = Group.AllReduce((float)input[g], 0.5f, (a, b) => a + b);
        output[g * Count + 5] = (int)(sum * 2.0f);
    }

    public static void AllReduceLongMinKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        long min = Group.AllReduce((long)input[g], -100L, XMath.Min);
        output[g * Count + 6] = (int)min;
    }
}

static class Program
{
    static int Expect(int[] x, int kernel)
    {
        int sum = 0, max = int.MinValue, min = int.MaxValue;
        foreach (int value in x)
        {
            sum += value;
            max = Math.Max(max, value);
            min = Math.Min(min, value);
        }
        return kernel switch
        {
            4 => max,
            5 => 2 * sum,
            6 => min,
            _ => sum,
        };
    }

    static void Run(AcceleratorStream stream, int requestedGroupDim)
    {
        const int GridDim = 3;
        int groupDim = Math.Min(requestedGroupDim, stream.Accelerator!.MaxNumThreadsPerGroup);
        int total = GridDim * groupDim;
        var inputData = new int[total];
        for (int i = 0; i < total; ++i)
            inputData[i] = (i * 37 + i / 7) % 101 - 50;

        using var input = stream.Allocate1D(inputData);
        using var output = stream.Allocate1D<int>(total * Kernels.Count);
        output.MemSetToZero(stream);
        var config = new KernelConfig(GridDim, groupDim);
        stream.Launch(config, index => Kernels.ReduceAddFiveKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.AllReduceAddFiveKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.ReduceAddZeroKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.AllReduceAddZeroKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.AllReduceMaxHundredKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.AllReduceFloatAddHalfKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.AllReduceLongMinKernel(index, input.View, output.View));
        stream.Synchronize();
        var r = output.GetAsArray1D();

        var mismatches = new int[Kernels.Count];
        for (int grid = 0; grid < GridDim; ++grid)
        {
            int start = grid * groupDim;
            var values = inputData.AsSpan(start, groupDim).ToArray();
            for (int kernel = 0; kernel < Kernels.Count; ++kernel)
            {
                int expected = Expect(values, kernel);
                // A reduction is valid in the first thread only
                int threads = kernel is 0 or 2 ? 1 : groupDim;
                for (int t = 0; t < threads; ++t)
                {
                    if (r[(start + t) * Kernels.Count + kernel] != expected)
                        ++mismatches[kernel];
                }
            }
        }
        Console.WriteLine(
            $"group {requestedGroupDim}: reduce five {mismatches[0]} " +
            $"all five {mismatches[1]} reduce zero {mismatches[2]} " +
            $"all zero {mismatches[3]} max {mismatches[4]} float {mismatches[5]} " +
            $"long min {mismatches[6]}");
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        foreach (int groupDim in new[] { 8, 32, 33, 64, 65, 256 })
            Run(stream, groupDim);
    }
}
