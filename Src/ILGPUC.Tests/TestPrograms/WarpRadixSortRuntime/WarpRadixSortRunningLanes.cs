// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpRadixSortRunningLanes.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WarpRadixSortRunningLanes
// Warp.RadixSort sorts the values of the lanes of a warp that run. A warp runs
// fewer lanes than the warp size when it is the last warp of an implicitly
// grouped launch whose extent is not a multiple of the warp size (its lanes
// beyond the extent return) or the last warp of a group whose size is not a
// multiple of the warp size. Runs 32-bit keys in both directions and 64-bit
// keys with 5, 19 and 33 threads and with one and two full warps, implicitly
// grouped and in three groups of that size (if the accelerator supports groups of
// that size). Prints the number of wrong values
// per kind and launch, and the first wrong value.
// Expected output: "<kind> <launch> <threads> wrong 0" in every line.

using System;
using System.Linq;
using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;

static class Kernels
{
    public static void ImplicitAscendingInt32Kernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output) =>
        output[index] = Warp.RadixSort<int, AscendingInt32>(input[index]);

    public static void ImplicitDescendingInt32Kernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output) =>
        output[index] = Warp.RadixSort<int, DescendingInt32>(input[index]);

    public static void ImplicitAscendingInt64Kernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output) =>
        output[index] = Warp.RadixSort<long, AscendingInt64>(input[index]);

    public static void GroupAscendingInt32Kernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        output[index] = Warp.RadixSort<int, AscendingInt32>(input[index]);
    }

    public static void GroupDescendingInt32Kernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        output[index] = Warp.RadixSort<int, DescendingInt32>(input[index]);
    }

    public static void GroupAscendingInt64Kernel(
        ArrayView1D<long, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        output[index] = Warp.RadixSort<long, AscendingInt64>(input[index]);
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
        (string Name, int Threads)[] sizes =
        [
            ("5", 5), ("19", 19), ("33", 33),
            ("one warp", warpSize), ("two warps", 2 * warpSize)
        ];

        foreach (var (name, threads) in sizes)
        {
            Report("int32 ascending implicit", name, Check(
                warpSize, threads, threads, Next,
                data => ImplicitAscendingInt32(stream, data),
                (x, y) => x.CompareTo(y)));
            Report("int32 descending implicit", name, Check(
                warpSize, threads, threads, Next,
                data => ImplicitDescendingInt32(stream, data),
                (x, y) => y.CompareTo(x)));
            Report("int64 ascending implicit", name, Check(
                warpSize, threads, threads, NextLong,
                data => ImplicitAscendingInt64(stream, data),
                (x, y) => x.CompareTo(y)));
        }

        // The CPU groups are a warp of up to the warp size
        int maxGroupSize = accelerator.MaxNumThreadsPerGroup;
        foreach (var (name, threads) in sizes.Where(size => size.Threads <= maxGroupSize))
        {
            Report("int32 ascending group", name, Check(
                warpSize, threads, GridSize * threads, Next,
                data => GroupAscendingInt32(stream, data, threads),
                (x, y) => x.CompareTo(y)));
            Report("int32 descending group", name, Check(
                warpSize, threads, GridSize * threads, Next,
                data => GroupDescendingInt32(stream, data, threads),
                (x, y) => y.CompareTo(x)));
            Report("int64 ascending group", name, Check(
                warpSize, threads, GridSize * threads, NextLong,
                data => GroupAscendingInt64(stream, data, threads),
                (x, y) => x.CompareTo(y)));
        }
    }

    /// <summary>
    /// A scrambled value with both signs.
    /// </summary>
    static int Next(int i) => (int)((i * 2654435761L) % 100003) - 50000 + i % 3;

    /// <summary>
    /// A scrambled 64-bit value with both signs.
    /// </summary>
    static long NextLong(int i) => (long)Next(i) * Next(i + 7);

    static void Report(string kind, string threads, (int Wrong, string First) result) =>
        Console.WriteLine($"{kind} {threads} wrong {result.Wrong}{result.First}");

    /// <summary>
    /// Sorts generated values and returns the number of values that differ from
    /// the sorted values of the running lanes of their warp, whose warps start at
    /// every multiple of the warp size in every group of the given size.
    /// </summary>
    static (int Wrong, string First) Check<T>(
        int warpSize,
        int groupSize,
        int count,
        Func<int, T> generate,
        Func<T[], T[]> launch,
        Comparison<T> compare)
        where T : unmanaged, IEquatable<T>
    {
        var inputData = Enumerable.Range(0, count).Select(generate).ToArray();
        var values = launch(inputData);
        int wrong = 0;
        string first = string.Empty;
        for (int group = 0; group * groupSize < count; ++group)
        {
            for (int warp = 0; warp * warpSize < groupSize; ++warp)
            {
                int start = group * groupSize + warp * warpSize;
                int lanes = Math.Min(warpSize, groupSize - warp * warpSize);
                var expected = inputData.Skip(start).Take(lanes).ToArray();
                Array.Sort(expected, compare);
                for (int lane = 0; lane < lanes; ++lane)
                {
                    if (!values[start + lane].Equals(expected[lane]) && wrong++ == 0)
                    {
                        first = $" (thread {start + lane}: {values[start + lane]}, " +
                            $"expected {expected[lane]})";
                    }
                }
            }
        }
        return (wrong, first);
    }

    static int[] ImplicitAscendingInt32(AcceleratorStream stream, int[] data)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch((Index1D)data.Length, index =>
            Kernels.ImplicitAscendingInt32Kernel(index, input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] ImplicitDescendingInt32(AcceleratorStream stream, int[] data)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch((Index1D)data.Length, index =>
            Kernels.ImplicitDescendingInt32Kernel(index, input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static long[] ImplicitAscendingInt64(AcceleratorStream stream, long[] data)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<long>(data.Length);
        stream.Launch((Index1D)data.Length, index =>
            Kernels.ImplicitAscendingInt64Kernel(index, input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] GroupAscendingInt32(
        AcceleratorStream stream,
        int[] data,
        int groupSize)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(new KernelConfig(GridSize, groupSize), index =>
            Kernels.GroupAscendingInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] GroupDescendingInt32(
        AcceleratorStream stream,
        int[] data,
        int groupSize)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(new KernelConfig(GridSize, groupSize), index =>
            Kernels.GroupDescendingInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static long[] GroupAscendingInt64(
        AcceleratorStream stream,
        long[] data,
        int groupSize)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<long>(data.Length);
        stream.Launch(new KernelConfig(GridSize, groupSize), index =>
            Kernels.GroupAscendingInt64Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }
}
