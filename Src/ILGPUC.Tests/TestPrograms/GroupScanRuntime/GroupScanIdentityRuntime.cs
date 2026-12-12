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
// Group scans with identities that are and are not the neutral element of the
// operation (int additions from 5 and 0, int maximums from 0 and 30, int
// exclusive ors from 6, ors from 16 and ands from -2, float additions from 0.5
// and a float minimum from 100, and a maximum from 300 of the group size, which
// is the same in every thread), in explicitly grouped launches of 8, 32, 33,
// 64, 65 and 256 threads (clamped to the maximum group size of the device). A
// scan applies its identity exactly once: thread i of an inclusive scan gets
// identity op x[0] op ... op x[i], the first thread of an exclusive scan the
// identity and thread i > 0 identity op x[0] op ... op x[i - 1].
// Expected output: one "group N: exclusive five 0 inclusive five 0 exclusive
// zero 0 inclusive zero 0 max 0 float 0 float min 0 inclusive max 0 inclusive
// float 0 xor 0 or 0 and 0 uniform max 0" line per requested group size, which
// counts the mismatches.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Count = 13;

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

    public static void InclusiveMaxThirtyKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 7] = Group.InclusiveScan(input[g], 30, XMath.Max);
    }

    public static void InclusiveFloatAddHalfKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        float scan = Group.InclusiveScan((float)input[g], 0.5f, (a, b) => a + b);
        output[g * Count + 8] = (int)(scan * 2.0f);
    }

    public static void InclusiveXorSixKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 9] = Group.InclusiveScan(input[g], 6, (a, b) => a ^ b);
    }

    public static void ExclusiveOrSixteenKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 10] = Group.ExclusiveScan(input[g], 16, (a, b) => a | b);
    }

    public static void InclusiveAndMinusTwoKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 11] = Group.InclusiveScan(input[g], -2, (a, b) => a & b);
    }

    // The same value in every thread of the group
    public static void InclusiveMaxUniformKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 12] = Group.InclusiveScan(Group.Dimension, 300, XMath.Max);
    }
}

static class Program
{
    static readonly string[] Names =
    [
        "exclusive five", "inclusive five", "exclusive zero", "inclusive zero", "max",
        "float", "float min", "inclusive max", "inclusive float", "xor", "or", "and",
        "uniform max",
    ];

    // The identity, whether the scan is inclusive, and the operation of a kernel
    static (int Identity, bool Inclusive, Func<int, int, int> Op) Describe(
        int[] x,
        int kernel) =>
        kernel switch
        {
            0 => (5, false, (a, b) => a + b),
            1 => (5, true, (a, b) => a + b),
            2 => (0, false, (a, b) => a + b),
            3 => (0, true, (a, b) => a + b),
            4 => (0, false, Math.Max),
            // Float additions from 0.5, scaled by 2 (exact for these values)
            5 => (1, false, (a, b) => a + 2 * b),
            6 => (100, false, Math.Min),
            7 => (30, true, Math.Max),
            8 => (1, true, (a, b) => a + 2 * b),
            9 => (6, true, (a, b) => a ^ b),
            10 => (16, false, (a, b) => a | b),
            11 => (-2, true, (a, b) => a & b),
            // The value of every thread is the group size
            _ => (300, true, (a, b) => Math.Max(a, x.Length)),
        };

    static int[] Expect(int[] x, int kernel)
    {
        var (identity, inclusive, op) = Describe(x, kernel);
        var result = new int[x.Length];
        int prefix = identity;
        for (int t = 0; t < x.Length; ++t)
        {
            int next = op(prefix, x[t]);
            result[t] = inclusive ? next : prefix;
            prefix = next;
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
        stream.Launch(config, index => Kernels.InclusiveMaxThirtyKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.InclusiveFloatAddHalfKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.InclusiveXorSixKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.ExclusiveOrSixteenKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.InclusiveAndMinusTwoKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.InclusiveMaxUniformKernel(index, input.View, output.View));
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
        var counts = new string[Kernels.Count];
        for (int kernel = 0; kernel < Kernels.Count; ++kernel)
            counts[kernel] = $"{Names[kernel]} {mismatches[kernel]}";
        Console.WriteLine($"group {requestedGroupDim}: {string.Join(" ", counts)}");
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
