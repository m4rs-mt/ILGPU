// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpRadixSortCallSites.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WarpRadixSortCallSites
// Warp.RadixSort sorts the values of the lanes of every warp when it runs again
// from the same call site in a loop, when two sorts follow each other, when it
// runs in a helper that is not inlined, when its keys have an odd number of bits,
// and in an implicitly grouped launch whose last warp runs fewer lanes than the
// warp size. Every kind runs in groups of whole warps and in groups with a partial
// last warp (an implicit launch of whole warps and one whose last warp runs five
// lanes). Prints the number of wrong values per kind, for whole warps and then for
// partial warps.
// Expected output: "<kind> full wrong 0" and "<kind> partial wrong 0" lines.

using System;
using System.Linq;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;

/// <summary>
/// Sorts by the low five bits of the value only.
/// </summary>
readonly struct LowFiveBits : IRadixSortOperation<int>
{
    public static int NumBits => 5;

    public static int DefaultValue => 0;

    public static int ExtractRadixBits(int value, int shift, int bitMask) =>
        (value >> shift) & bitMask;
}

static class Kernels
{
    public const int Rounds = 3;

    public static void LoopKernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        int value = input[global];
        for (int round = 0; round < Rounds; ++round)
            value = Warp.RadixSort<int, AscendingInt32>(value) ^ (round * 7919 + 1);
        output[global] = value;
    }

    public static void TwoSortsKernel(
        ArrayView1D<long, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        long first = Warp.RadixSort<long, DescendingInt64>(input[global]);
        output[global] = Warp.RadixSort<long, AscendingInt64>(first ^ 0x5555);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static short SortInHelper(short value) =>
        Warp.RadixSort<short, AscendingInt16>(value);

    public static void HelperKernel(
        ArrayView1D<short, Stride1D.Dense> input,
        ArrayView1D<short, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        output[global] = SortInHelper(input[global]);
    }

    public static void OddBitsKernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        int value = input[global];
        for (int round = 0; round < Rounds; ++round)
            value = Warp.RadixSort<int, LowFiveBits>(value);
        output[global] = value;
    }

    public static void ImplicitKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output) =>
        output[index] = Warp.RadixSort<int, DescendingInt32>(input[index]);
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
        var partial = new[] { 3, warpSize + warpSize / 2 }
            .Where(size => size % warpSize != 0 && size <= maxGroupSize)
            .Distinct().ToArray();

        foreach (var (name, sizes) in new[] { ("full", full), ("partial", partial) })
        {
            Console.WriteLine($"loop {name} " + Run(
                warpSize, sizes, Next,
                (data, groupSize) => Loop(stream, data, groupSize),
                chunk =>
                {
                    for (int round = 0; round < Kernels.Rounds; ++round)
                    {
                        int salt = round * 7919 + 1;
                        chunk = chunk.OrderBy(x => x).Select(x => x ^ salt).ToArray();
                    }
                    return chunk;
                }));
            Console.WriteLine($"two sorts {name} " + Run(
                warpSize, sizes, i => (long)Next(i) * Next(i + 7),
                (data, groupSize) => TwoSorts(stream, data, groupSize),
                chunk => chunk.OrderByDescending(x => x).Select(x => x ^ 0x5555)
                    .OrderBy(x => x).ToArray()));
            Console.WriteLine($"helper {name} " + Run(
                warpSize, sizes, i => (short)Next(i),
                (data, groupSize) => Helper(stream, data, groupSize),
                chunk => chunk.OrderBy(x => x).ToArray()));
            // The index in the upper bits tells whether the order of values with
            // the same low bits is kept (OrderBy is stable)
            Console.WriteLine($"odd bits stable {name} " + Run(
                warpSize, sizes, i => (i << 5) | (Next(i) & 31),
                (data, groupSize) => OddBits(stream, data, groupSize),
                chunk => chunk.OrderBy(x => x & 31).ToArray()));
            Console.WriteLine($"implicit {name} " + Implicit(
                stream, warpSize, name == "full" ? 2 * warpSize : 2 * warpSize + 5));
        }
    }

    /// <summary>
    /// A scrambled value with both signs.
    /// </summary>
    static int Next(int i) => (int)((i * 2654435761L) % 100003) - 50000 + i % 3;

    /// <summary>
    /// Runs a kernel for every group size and returns "wrong n", n being the number
    /// of values that differ from the expected values of the warp's lanes.
    /// </summary>
    static string Run<T>(
        int warpSize,
        int[] groupSizes,
        Func<int, T> generate,
        Func<T[], int, T[]> launch,
        Func<T[], T[]> expect)
        where T : unmanaged, IEquatable<T>
    {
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
                    var expected = expect(inputData.Skip(start).Take(lanes).ToArray());
                    for (int lane = 0; lane < lanes; ++lane)
                    {
                        if (!values[start + lane].Equals(expected[lane]))
                            ++wrong;
                    }
                }
            }
        }
        return $"wrong {wrong}";
    }

    /// <summary>
    /// Sorts the values of an implicitly grouped launch of the given number of
    /// threads and returns "wrong n" as <see cref="Run{T}"/> does.
    /// </summary>
    static string Implicit(AcceleratorStream stream, int warpSize, int threads)
    {
        var data = Enumerable.Range(0, threads).Select(Next).ToArray();
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(threads);
        stream.Launch((Index1D)threads, index =>
            Kernels.ImplicitKernel(index, input.View, output.View));
        stream.Synchronize();
        var values = output.GetAsArray1D();
        int wrong = 0;
        for (int start = 0; start < threads; start += warpSize)
        {
            int lanes = Math.Min(warpSize, threads - start);
            var expected = data.Skip(start).Take(lanes)
                .OrderByDescending(x => x).ToArray();
            for (int lane = 0; lane < lanes; ++lane)
            {
                if (values[start + lane] != expected[lane])
                    ++wrong;
            }
        }
        return $"wrong {wrong}";
    }

    static int[] Loop(AcceleratorStream stream, int[] data, int groupSize)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(new KernelConfig(GridSize, groupSize), index =>
            Kernels.LoopKernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static long[] TwoSorts(AcceleratorStream stream, long[] data, int groupSize)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<long>(data.Length);
        stream.Launch(new KernelConfig(GridSize, groupSize), index =>
            Kernels.TwoSortsKernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static short[] Helper(AcceleratorStream stream, short[] data, int groupSize)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<short>(data.Length);
        stream.Launch(new KernelConfig(GridSize, groupSize), index =>
            Kernels.HelperKernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] OddBits(AcceleratorStream stream, int[] data, int groupSize)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(new KernelConfig(GridSize, groupSize), index =>
            Kernels.OddBitsKernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }
}
