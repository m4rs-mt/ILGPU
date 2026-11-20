// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupScanIdentityRuntime.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: GroupScanIdentityRuntime
// Group scans with the identities 5 and 0 of an addition, 0 of a maximum, 0.5
// of a float addition and 100 of a float minimum, in explicitly grouped
// launches of 8, 32, 33, 64, 65 and 256 threads (clamped to the maximum group size of the device). An
// exclusive scan gives the identity to the first thread of a group only, and
// every other thread the combination of the values of the threads before it;
// an inclusive scan does not use its identity.
// Expected output: one "group N: exclusive five 0 inclusive five 0 exclusive
// zero 0 inclusive zero 0 max 0 float 0 float min 0" line per requested group
// size, which counts the mismatches.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Count = 7;

    static int Add(int first, int second) => first + second;

    static int GetIndex(KernelIndex index) =>
        (int)index.GridIndex * Group.Dimension + index.GroupIndex;

    public static void ExclusiveAddFiveKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count] = Group.ExclusiveScan(input[g], 5, Add);
    }

    public static void InclusiveAddFiveKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 1] = Group.InclusiveScan(input[g], 5, Add);
    }

    public static void ExclusiveAddZeroKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 2] = Group.ExclusiveScan(input[g], 0, Add);
    }

    public static void InclusiveAddZeroKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 3] = Group.InclusiveScan(input[g], 0, Add);
    }

    public static void ExclusiveMaxZeroKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 4] = Group.ExclusiveScan(input[g], 0, XMath.Max);
    }

    public static void ExclusiveFloatAddHalfKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        float scan = Group.ExclusiveScan((float)input[g], 0.5f, (a, b) => a + b);
        output[g * Count + 5] = (int)(scan * 2.0f);
    }

    public static void ExclusiveFloatMinKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        float scan = Group.ExclusiveScan((float)input[g], 100.0f, XMath.Min);
        output[g * Count + 6] = (int)scan;
    }
}

static class Program
{
    static int[] Expect(int[] x, int kernel)
    {
        int n = x.Length;
        var result = new int[n];
        int prefix = kernel switch { 4 => int.MinValue, 6 => int.MaxValue, _ => 0 };
        for (int t = 0; t < n; ++t)
        {
            int inclusive = kernel switch
            {
                4 => Math.Max(prefix, x[t]),
                6 => Math.Min(prefix, x[t]),
                _ => prefix + x[t],
            };
            result[t] = kernel switch
            {
                0 => t == 0 ? 5 : prefix,
                1 or 3 => inclusive,
                2 => prefix,
                4 => t == 0 ? 0 : prefix,
                5 => t == 0 ? 1 : 2 * prefix,
                _ => t == 0 ? 100 : prefix,
            };
            prefix = inclusive;
        }
        return result;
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
        var config = new KernelConfig(GridDim, groupDim);
        stream.Launch(config, index => Kernels.ExclusiveAddFiveKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.InclusiveAddFiveKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.ExclusiveAddZeroKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.InclusiveAddZeroKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.ExclusiveMaxZeroKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.ExclusiveFloatAddHalfKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.ExclusiveFloatMinKernel(index, input.View, output.View));
        stream.Synchronize();
        var r = output.GetAsArray1D();

        var mismatches = new int[Kernels.Count];
        for (int grid = 0; grid < GridDim; ++grid)
        {
            int start = grid * groupDim;
            var values = inputData.AsSpan(start, groupDim).ToArray();
            for (int kernel = 0; kernel < Kernels.Count; ++kernel)
            {
                var expected = Expect(values, kernel);
                for (int t = 0; t < groupDim; ++t)
                {
                    if (r[(start + t) * Kernels.Count + kernel] != expected[t])
                        ++mismatches[kernel];
                }
            }
        }
        Console.WriteLine(
            $"group {requestedGroupDim}: exclusive five {mismatches[0]} " +
            $"inclusive five {mismatches[1]} exclusive zero {mismatches[2]} " +
            $"inclusive zero {mismatches[3]} max {mismatches[4]} float {mismatches[5]} " +
            $"float min {mismatches[6]}");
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
