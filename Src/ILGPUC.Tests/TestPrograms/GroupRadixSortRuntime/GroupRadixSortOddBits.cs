// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupRadixSortOddBits.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: GroupRadixSortOddBits
// Group radix sorts by an odd number of key bits (31 and 7), whose last pass sorts by
// one bit, and by 2 bits, in groups of one thread, one warp, a short last warp and the
// largest group. Group sizes are clamped to the maximum group size of the device.
// Expected output: one "group N: bits31 0 bits7 0 bits2 0" line per group size.

using System;
using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;

/// <summary>
/// Sorts by the given number of low bits of non-negative ints, ascending.
/// </summary>
readonly struct Low31 : IRadixSortOperation<int>
{
    public static int NumBits => 31;
    public static int DefaultValue => 0;
    public static int ExtractRadixBits(int value, int shift, int bitMask) =>
        (value >> shift) & bitMask;
}

readonly struct Low7 : IRadixSortOperation<int>
{
    public static int NumBits => 7;
    public static int DefaultValue => 0;
    public static int ExtractRadixBits(int value, int shift, int bitMask) =>
        (value >> shift) & bitMask;
}

readonly struct Low2 : IRadixSortOperation<int>
{
    public static int NumBits => 2;
    public static int DefaultValue => 0;
    public static int ExtractRadixBits(int value, int shift, int bitMask) =>
        (value >> shift) & bitMask;
}

static class Kernels
{
    public static void GroupRadixSortOddBitsKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = (int)index.GridIndex * Group.Dimension + index.GroupIndex;
        int v = input[g];
        output[g * 3] = Group.RadixSort<int, Low31>(v);
        output[g * 3 + 1] = Group.RadixSort<int, Low7>(v & 0x7F);
        output[g * 3 + 2] = Group.RadixSort<int, Low2>(v & 3);
    }
}

static class Program
{
    static void Run(AcceleratorStream stream, int requestedGroupDim)
    {
        const int GridDim = 4;
        int groupDim = Math.Min(requestedGroupDim, stream.Accelerator!.MaxNumThreadsPerGroup);
        int total = GridDim * groupDim;
        var rng = new Random(77 + groupDim);
        var inputData = new int[total];
        for (int i = 0; i < total; ++i)
            inputData[i] = rng.Next(0, int.MaxValue);

        using var input = stream.Allocate1D(inputData);
        using var output = stream.Allocate1D<int>(total * 3);
        stream.Launch(new KernelConfig(GridDim, groupDim), index =>
            Kernels.GroupRadixSortOddBitsKernel(index, input.View, output.View));
        stream.Synchronize();
        var r = output.GetAsArray1D();

        var wrong = new int[3];
        for (int grid = 0; grid < GridDim; ++grid)
        {
            var group = inputData.AsSpan(grid * groupDim, groupDim);
            var bits31 = group.ToArray();
            var bits7 = Array.ConvertAll(bits31, v => v & 0x7F);
            var bits2 = Array.ConvertAll(bits31, v => v & 3);
            Array.Sort(bits31);
            Array.Sort(bits7);
            Array.Sort(bits2);
            for (int t = 0; t < groupDim; ++t)
            {
                int o = (grid * groupDim + t) * 3;
                if (r[o] != bits31[t]) ++wrong[0];
                if (r[o + 1] != bits7[t]) ++wrong[1];
                if (r[o + 2] != bits2[t]) ++wrong[2];
            }
        }
        Console.WriteLine($"group {requestedGroupDim}: bits31 {wrong[0]} bits7 {wrong[1]} bits2 {wrong[2]}");
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        foreach (int groupDim in new[] { 1, 5, 8, 32, 33, 100, 257, 1024 })
            Run(stream, groupDim);
    }
}
