// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupRadixSortKeyWidths.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: GroupRadixSortKeyWidths
// Group radix sorts of 8-, 16-, 32- and 64-bit keys, signed and unsigned, ascending and
// descending, in groups of one thread, one warp, a short last warp, several warps and the
// largest group. Group sizes are clamped to the maximum group size of the device.
// Expected output: one "group N: int8 0 int16 0 uint32 0 int64 0 uint64 0" line per group
// size.

using System;
using System.Linq;
using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;

static class Kernels
{
    public static void GroupRadixSortInt8Kernel(
        KernelIndex index,
        ArrayView1D<sbyte, Stride1D.Dense> data)
    {
        int g = (int)index.GridIndex * Group.Dimension + index.GroupIndex;
        data[g] = Group.RadixSort<sbyte, AscendingInt8>(data[g]);
    }

    public static void GroupRadixSortInt16Kernel(
        KernelIndex index,
        ArrayView1D<short, Stride1D.Dense> data)
    {
        int g = (int)index.GridIndex * Group.Dimension + index.GroupIndex;
        data[g] = Group.RadixSort<short, DescendingInt16>(data[g]);
    }

    public static void GroupRadixSortUInt32Kernel(
        KernelIndex index,
        ArrayView1D<uint, Stride1D.Dense> data)
    {
        int g = (int)index.GridIndex * Group.Dimension + index.GroupIndex;
        data[g] = Group.RadixSort<uint, AscendingUInt32>(data[g]);
    }

    public static void GroupRadixSortInt64Kernel(
        KernelIndex index,
        ArrayView1D<long, Stride1D.Dense> data)
    {
        int g = (int)index.GridIndex * Group.Dimension + index.GroupIndex;
        data[g] = Group.RadixSort<long, AscendingInt64>(data[g]);
    }

    public static void GroupRadixSortUInt64Kernel(
        KernelIndex index,
        ArrayView1D<ulong, Stride1D.Dense> data)
    {
        int g = (int)index.GridIndex * Group.Dimension + index.GroupIndex;
        data[g] = Group.RadixSort<ulong, DescendingUInt64>(data[g]);
    }
}

static class Program
{
    const int GridDim = 3;

    /// <summary>
    /// Returns the number of elements that are not the sorted elements of their group.
    /// </summary>
    static int CountWrong<T>(T[] input, T[] output, int groupDim, bool descending)
    {
        int wrong = 0;
        for (int grid = 0; grid < GridDim; ++grid)
        {
            var expected = input.AsSpan(grid * groupDim, groupDim).ToArray();
            Array.Sort(expected);
            if (descending)
                Array.Reverse(expected);
            for (int t = 0; t < groupDim; ++t)
            {
                if (!expected[t]!.Equals(output[grid * groupDim + t]))
                    ++wrong;
            }
        }
        return wrong;
    }

    static void Run(AcceleratorStream stream, int requestedGroupDim)
    {
        int groupDim = Math.Min(requestedGroupDim, stream.Accelerator!.MaxNumThreadsPerGroup);
        int total = GridDim * groupDim;
        var rng = new Random(91 + groupDim);
        var bytes = new byte[8 * total];
        rng.NextBytes(bytes);
        var int64 = Enumerable.Range(0, total).Select(i => BitConverter.ToInt64(bytes, 8 * i)).ToArray();

        // Duplicates in the narrow keys
        var int8 = int64.Select(v => (sbyte)(v % 61)).ToArray();
        var int16 = int64.Select(v => (short)(v >> 20)).ToArray();
        var uint32 = int64.Select(v => (uint)(v >> 7)).ToArray();
        var uint64 = int64.Select(v => (ulong)v).ToArray();

        var config = new KernelConfig(GridDim, groupDim);
        using var data8 = stream.Allocate1D(int8);
        using var data16 = stream.Allocate1D(int16);
        using var data32 = stream.Allocate1D(uint32);
        using var data64 = stream.Allocate1D(int64);
        using var dataU64 = stream.Allocate1D(uint64);
        var view8 = data8.View;
        var view16 = data16.View;
        var view32 = data32.View;
        var view64 = data64.View;
        var viewU64 = dataU64.View;
        stream.Launch(config, index => Kernels.GroupRadixSortInt8Kernel(index, view8));
        stream.Launch(config, index => Kernels.GroupRadixSortInt16Kernel(index, view16));
        stream.Launch(config, index => Kernels.GroupRadixSortUInt32Kernel(index, view32));
        stream.Launch(config, index => Kernels.GroupRadixSortInt64Kernel(index, view64));
        stream.Launch(config, index => Kernels.GroupRadixSortUInt64Kernel(index, viewU64));
        stream.Synchronize();

        int wrongInt8 = CountWrong(int8, data8.GetAsArray1D(), groupDim, false);
        int wrongInt16 = CountWrong(int16, data16.GetAsArray1D(), groupDim, true);
        int wrongUInt32 = CountWrong(uint32, data32.GetAsArray1D(), groupDim, false);
        int wrongInt64 = CountWrong(int64, data64.GetAsArray1D(), groupDim, false);
        int wrongUInt64 = CountWrong(uint64, dataU64.GetAsArray1D(), groupDim, true);
        Console.WriteLine(
            $"group {requestedGroupDim}: int8 {wrongInt8} int16 {wrongInt16} " +
            $"uint32 {wrongUInt32} int64 {wrongInt64} uint64 {wrongUInt64}");
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        foreach (int groupDim in new[] { 1, 8, 32, 33, 96, 257, 1024 })
            Run(stream, groupDim);
    }
}
