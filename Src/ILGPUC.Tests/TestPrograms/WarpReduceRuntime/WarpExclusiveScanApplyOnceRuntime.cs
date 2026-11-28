// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpExclusiveScanApplyOnceRuntime.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: WarpExclusiveScanApplyOnceRuntime
// Exclusive warp scans with identities that are and are not the neutral element of
// the operation (int additions from 5 and 0, an int maximum from 0, an int
// exclusive or from 90, an int product from 2, an int and from -2, a long
// addition from 5, an int addition from a runtime identity of 7, a float addition
// from 0.5 and a float maximum from 3.5), in explicitly grouped launches of 5, 8,
// 32, 33, 45, 64 and 70 threads (clamped to the maximum group size of the device),
// so with full warps and a short last warp. A scan applies its identity exactly
// once: lane 0 of a warp gets the identity and lane i > 0 identity op x[0] op ...
// op x[i - 1], where x[j] is the value of lane j of the warp.
// Expected output: one "group N: five 0 zero 0 max 0 xor 0 mul 0 and 0 long 0
// runtime 0 float 0 float max 0" line per requested group size, which counts the
// mismatches.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Count = 10;

    static int GetIndex(KernelIndex index) =>
        (int)index.GridIndex * Group.Dimension + index.GroupIndex;

    public static void AddFiveKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count] = Warp.ExclusiveScan(input[g], 5, (a, b) => a + b);
    }

    public static void AddZeroKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 1] = Warp.ExclusiveScan(input[g], 0, (a, b) => a + b);
    }

    public static void MaxZeroKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 2] = Warp.ExclusiveScan(input[g], 0, XMath.Max);
    }

    public static void XorNinetyKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 3] = Warp.ExclusiveScan(input[g], 90, (a, b) => a ^ b);
    }

    public static void MulTwoKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        int factor = (input[g] & 1) == 0 ? 1 : -1;
        output[g * Count + 4] = Warp.ExclusiveScan(factor, 2, (a, b) => a * b);
    }

    public static void AndMinusTwoKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 5] = Warp.ExclusiveScan(input[g], -2, (a, b) => a & b);
    }

    public static void LongAddFiveKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        long scan = Warp.ExclusiveScan((long)input[g], 5L, (a, b) => a + b);
        output[g * Count + 6] = (int)scan;
    }

    public static void AddRuntimeIdentityKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output,
        int identity)
    {
        int g = GetIndex(index);
        output[g * Count + 7] = Warp.ExclusiveScan(input[g], identity, (a, b) => a + b);
    }

    public static void FloatAddHalfKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        float scan = Warp.ExclusiveScan((float)input[g], 0.5f, (a, b) => a + b);
        output[g * Count + 8] = (int)(scan * 2.0f);
    }

    public static void FloatMaxKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        float scan = Warp.ExclusiveScan((float)input[g], 3.5f, XMath.Max);
        output[g * Count + 9] = (int)(scan * 2.0f);
    }
}

static class Program
{
    static readonly string[] Names =
    [
        "five", "zero", "max", "xor", "mul", "and", "long", "runtime", "float",
        "float max",
    ];

    // The value of a thread and the identity and operation of a kernel
    static (int Identity, Func<int, int> Value, Func<int, int, int> Op) Describe(
        int kernel) =>
        kernel switch
        {
            0 => (5, x => x, (a, b) => a + b),
            1 => (0, x => x, (a, b) => a + b),
            2 => (0, x => x, Math.Max),
            3 => (90, x => x, (a, b) => a ^ b),
            4 => (2, x => (x & 1) == 0 ? 1 : -1, (a, b) => a * b),
            5 => (-2, x => x, (a, b) => a & b),
            6 => (5, x => x, (a, b) => a + b),
            7 => (7, x => x, (a, b) => a + b),
            // Float additions from 0.5, scaled by 2 (exact for these values)
            8 => (1, x => x, (a, b) => a + 2 * b),
            // Float maximum from 3.5, scaled by 2
            _ => (7, x => x, (a, b) => Math.Max(a, 2 * b)),
        };

    static void Run(AcceleratorStream stream, int requestedGroupDim)
    {
        const int GridDim = 3;
        var accelerator = stream.Accelerator!;
        int groupDim = Math.Min(requestedGroupDim, accelerator.MaxNumThreadsPerGroup);
        int warpSize = accelerator.WarpSize;
        int total = GridDim * groupDim;
        var inputData = new int[total];
        for (int i = 0; i < total; ++i)
            inputData[i] = (i * 37 + i / 7) % 101 - 50;

        using var input = stream.Allocate1D(inputData);
        using var output = stream.Allocate1D<int>(total * Kernels.Count);
        var config = new KernelConfig(GridDim, groupDim);
        stream.Launch(config, index => Kernels.AddFiveKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.AddZeroKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.MaxZeroKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.XorNinetyKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.MulTwoKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.AndMinusTwoKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.LongAddFiveKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.AddRuntimeIdentityKernel(index, input.View, output.View, 7));
        stream.Launch(config, index => Kernels.FloatAddHalfKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.FloatMaxKernel(index, input.View, output.View));
        stream.Synchronize();
        var r = output.GetAsArray1D();

        var mismatches = new int[Kernels.Count];
        for (int kernel = 0; kernel < Kernels.Count; ++kernel)
        {
            var (identity, value, op) = Describe(kernel);
            for (int grid = 0; grid < GridDim; ++grid)
            {
                for (int warp = 0; warp < groupDim; warp += warpSize)
                {
                    int prefix = identity;
                    int end = Math.Min(warp + warpSize, groupDim);
                    for (int t = warp; t < end; ++t)
                    {
                        int g = grid * groupDim + t;
                        if (r[g * Kernels.Count + kernel] != prefix)
                            ++mismatches[kernel];
                        prefix = op(prefix, value(inputData[g]));
                    }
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

        foreach (int groupDim in new[] { 5, 8, 32, 33, 45, 64, 70 })
            Run(stream, groupDim);
    }
}
