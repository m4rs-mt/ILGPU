// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpRadixSortPartialWarps.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WarpRadixSortPartialWarps
// Warp.RadixSort sorts the values of the lanes of every warp, for 16-, 32- and
// 64-bit keys in both directions and for a sort of the low four bits of the
// values, which has to keep the order of values with the same low bits
// (8-bit keys: WarpRadixSortInt8PartialWarps).
// Every key type runs with groups of whole warps and with groups whose last
// warp has fewer lanes than the warp size; the lanes of such a warp sort the
// values of its lanes only. Prints the number of wrong values per key type,
// for the groups of whole warps and for those with a partial last warp.
// Expected output: 0 in every line.

using System;
using System.Collections.Generic;
using System.Linq;
using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;

/// <summary>
/// Sorts by the low four bits of the value only.
/// </summary>
readonly struct LowBits : IRadixSortOperation<int>
{
    public static int NumBits => 4;

    public static int DefaultValue => 0;

    public static int ExtractRadixBits(int value, int shift, int bitMask) =>
        (value >> shift) & bitMask;
}

static class Kernels
{
    public static void AscendingInt32Kernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        output[global] = Warp.RadixSort<int, AscendingInt32>(input[global]);
    }

    public static void DescendingInt32Kernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        output[global] = Warp.RadixSort<int, DescendingInt32>(input[global]);
    }

    public static void AscendingInt16Kernel(
        ArrayView1D<short, Stride1D.Dense> input,
        ArrayView1D<short, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        output[global] = Warp.RadixSort<short, AscendingInt16>(input[global]);
    }

    public static void AscendingInt64Kernel(
        ArrayView1D<long, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        output[global] = Warp.RadixSort<long, AscendingInt64>(input[global]);
    }

    public static void LowBitsKernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        output[global] = Warp.RadixSort<int, LowBits>(input[global]);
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
        int maxGroupSize = Math.Min(accelerator.MaxNumThreadsPerGroup, 1024);
        var full = new[] { warpSize, 2 * warpSize }
            .Where(size => size <= maxGroupSize).ToArray();
        var partial = new[] { 3, warpSize / 2, warpSize + 1, warpSize + warpSize / 2 }
            .Where(size => size % warpSize != 0 && size <= maxGroupSize)
            .Distinct().ToArray();

        foreach (var (name, sizes) in new[] { ("full", full), ("partial", partial) })
        {
            Console.WriteLine($"int32 ascending {name} " + Run(
                warpSize, sizes, i => Next(i),
                (data, groupSize) => AscendingInt32(stream, data, groupSize),
                chunk => chunk.OrderBy(x => x)));
            Console.WriteLine($"int32 descending {name} " + Run(
                warpSize, sizes, i => Next(i),
                (data, groupSize) => DescendingInt32(stream, data, groupSize),
                chunk => chunk.OrderByDescending(x => x)));
            Console.WriteLine($"int16 ascending {name} " + Run(
                warpSize, sizes, i => (short)Next(i),
                (data, groupSize) => AscendingInt16(stream, data, groupSize),
                chunk => chunk.OrderBy(x => x)));
            Console.WriteLine($"int64 ascending {name} " + Run(
                warpSize, sizes, i => (long)Next(i) * Next(i + 7),
                (data, groupSize) => AscendingInt64(stream, data, groupSize),
                chunk => chunk.OrderBy(x => x)));
            // The index in the upper bits tells whether the order of values with
            // the same low bits is kept (OrderBy is stable)
            Console.WriteLine($"low bits stable {name} " + Run(
                warpSize, sizes, i => (i << 4) | (Next(i) & 15),
                (data, groupSize) => LowBits(stream, data, groupSize),
                chunk => chunk.OrderBy(x => x & 15)));
        }
    }

    /// <summary>
    /// A scrambled value with both signs.
    /// </summary>
    static int Next(int i) => (int)((i * 2654435761L) % 100003) - 50000 + i % 3;

    /// <summary>
    /// Sorts the values of every warp of every group size and returns the
    /// number of values that differ from the expected order of the values of
    /// the warp's lanes.
    /// </summary>
    static string Run<T>(
        int warpSize,
        int[] groupSizes,
        Func<int, T> generate,
        Func<T[], int, T[]> launch,
        Func<IEnumerable<T>, IEnumerable<T>> sort)
        where T : unmanaged, IEquatable<T>
    {
        // No group size to run is no reason to pass: only a warp of one lane has no
        // partial warps, which is reported explicitly
        if (groupSizes.Length == 0)
        {
            return warpSize > 1
                ? throw new InvalidOperationException(
                    "No group size to run for a warp size of " + warpSize)
                : "skipped";
        }

        int wrong = 0;
        foreach (int groupSize in groupSizes)
        {
            var inputData = Enumerable.Range(0, GridSize * groupSize)
                .Select(generate).ToArray();
            var values = launch(inputData, groupSize);
            for (int group = 0; group < GridSize; ++group)
            {
                for (int warp = 0; warp * warpSize < groupSize; ++warp)
                {
                    int start = group * groupSize + warp * warpSize;
                    int lanes = Math.Min(warpSize, groupSize - warp * warpSize);
                    var expected = sort(inputData.Skip(start).Take(lanes)).ToArray();
                    for (int lane = 0; lane < lanes; ++lane)
                    {
                        if (!values[start + lane].Equals(expected[lane]))
                            ++wrong;
                    }
                }
            }
        }
        return wrong.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    static int[] AscendingInt32(AcceleratorStream stream, int[] data, int groupSize)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(new KernelConfig(GridSize, groupSize), index =>
            Kernels.AscendingInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] DescendingInt32(AcceleratorStream stream, int[] data, int groupSize)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(new KernelConfig(GridSize, groupSize), index =>
            Kernels.DescendingInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static short[] AscendingInt16(AcceleratorStream stream, short[] data, int groupSize)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<short>(data.Length);
        stream.Launch(new KernelConfig(GridSize, groupSize), index =>
            Kernels.AscendingInt16Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static long[] AscendingInt64(AcceleratorStream stream, long[] data, int groupSize)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<long>(data.Length);
        stream.Launch(new KernelConfig(GridSize, groupSize), index =>
            Kernels.AscendingInt64Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] LowBits(AcceleratorStream stream, int[] data, int groupSize)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(new KernelConfig(GridSize, groupSize), index =>
            Kernels.LowBitsKernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }
}
