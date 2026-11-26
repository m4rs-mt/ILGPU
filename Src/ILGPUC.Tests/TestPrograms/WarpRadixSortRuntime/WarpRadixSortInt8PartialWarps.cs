// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpRadixSortInt8PartialWarps.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WarpRadixSortInt8PartialWarps
// Warp.RadixSort sorts the values of the lanes of every warp for 8-bit keys,
// signed and unsigned, in both directions, with groups of whole warps and with
// groups whose last warp has fewer lanes than the warp size; the lanes of such
// a warp sort the values of its lanes only. Prints the number of wrong values
// per key type, for the groups of whole warps and for those with a partial
// last warp.
// Expected output: 0 in every line.

using System;
using System.Collections.Generic;
using System.Linq;
using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;

static class Kernels
{
    public static void AscendingInt8Kernel(
        ArrayView1D<sbyte, Stride1D.Dense> input,
        ArrayView1D<sbyte, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        output[global] = Warp.RadixSort<sbyte, AscendingInt8>(input[global]);
    }

    public static void AscendingUInt8Kernel(
        ArrayView1D<byte, Stride1D.Dense> input,
        ArrayView1D<byte, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        output[global] = Warp.RadixSort<byte, AscendingUInt8>(input[global]);
    }

    public static void DescendingUInt8Kernel(
        ArrayView1D<byte, Stride1D.Dense> input,
        ArrayView1D<byte, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        output[global] = Warp.RadixSort<byte, DescendingUInt8>(input[global]);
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
            Console.WriteLine($"int8 ascending {name} " + Run(
                warpSize, sizes, i => (sbyte)Next(i),
                (data, groupSize) => AscendingInt8(stream, data, groupSize),
                chunk => chunk.OrderBy(x => x)));
            Console.WriteLine($"uint8 ascending {name} " + Run(
                warpSize, sizes, i => (byte)Next(i),
                (data, groupSize) => AscendingUInt8(stream, data, groupSize),
                chunk => chunk.OrderBy(x => x)));
            Console.WriteLine($"uint8 descending {name} " + Run(
                warpSize, sizes, i => (byte)Next(i),
                (data, groupSize) => DescendingUInt8(stream, data, groupSize),
                chunk => chunk.OrderByDescending(x => x)));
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

    static sbyte[] AscendingInt8(AcceleratorStream stream, sbyte[] data, int groupSize)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<sbyte>(data.Length);
        stream.Launch(new KernelConfig(GridSize, groupSize), index =>
            Kernels.AscendingInt8Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static byte[] AscendingUInt8(AcceleratorStream stream, byte[] data, int groupSize)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<byte>(data.Length);
        stream.Launch(new KernelConfig(GridSize, groupSize), index =>
            Kernels.AscendingUInt8Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static byte[] DescendingUInt8(AcceleratorStream stream, byte[] data, int groupSize)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<byte>(data.Length);
        stream.Launch(new KernelConfig(GridSize, groupSize), index =>
            Kernels.DescendingUInt8Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }
}
