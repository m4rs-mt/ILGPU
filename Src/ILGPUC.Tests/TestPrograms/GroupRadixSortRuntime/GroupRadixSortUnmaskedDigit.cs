// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupRadixSortUnmaskedDigit.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: GroupRadixSortUnmaskedDigit
// A group radix sort whose operation returns the shifted key without applying the bit
// mask that it is given, so that its digits have bits beyond the mask (all the higher
// bits of the key). The sort masks the digits, so the keys of 8 bits are sorted as with
// a masking operation, in groups of one thread, one warp, a short last warp and the
// largest group. Group sizes are clamped to the maximum group size of the device.
// Expected output: one "group N: unmasked 0" line per group size.

using System;
using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;

readonly struct Unmasked8 : IRadixSortOperation<int>
{
    public static int NumBits => 8;
    public static int DefaultValue => 0;
    public static int ExtractRadixBits(int value, int shift, int bitMask) =>
        value >> shift;
}

static class Kernels
{
    public static void GroupRadixSortUnmaskedDigitKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = (int)index.GridIndex * Group.Dimension + index.GroupIndex;
        output[g] = Group.RadixSort<int, Unmasked8>(input[g]);
    }
}

static class Program
{
    static void Run(AcceleratorStream stream, int requestedGroupDim)
    {
        const int GridDim = 4;
        int groupDim = Math.Min(requestedGroupDim, stream.Accelerator!.MaxNumThreadsPerGroup);
        int total = GridDim * groupDim;
        var rng = new Random(91 + groupDim);
        var inputData = new int[total];
        for (int i = 0; i < total; ++i)
            inputData[i] = rng.Next(0, 256);

        using var input = stream.Allocate1D(inputData);
        using var output = stream.Allocate1D<int>(total);
        stream.Launch(new KernelConfig(GridDim, groupDim), index =>
            Kernels.GroupRadixSortUnmaskedDigitKernel(index, input.View, output.View));
        stream.Synchronize();
        var r = output.GetAsArray1D();

        int wrong = 0;
        for (int grid = 0; grid < GridDim; ++grid)
        {
            var expected = inputData.AsSpan(grid * groupDim, groupDim).ToArray();
            Array.Sort(expected);
            for (int t = 0; t < groupDim; ++t)
            {
                if (r[grid * groupDim + t] != expected[t])
                    ++wrong;
            }
        }
        Console.WriteLine($"group {requestedGroupDim}: unmasked {wrong}");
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
