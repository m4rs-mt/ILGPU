// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpNativeCollectivesRuntime.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WarpNativeCollectivesRuntime
// Warp reductions and scans of runtime values in the forms that CUDA (sm_80 and
// newer) and ROCm reduce and scan natively, and of sums and prefix sums of 0 and 1
// that the CUDA and ROCm targets count with warp ballots: sums, minima, maxima and
// bitwise operations of 32-bit and 64-bit integers, signed and unsigned, and the
// reductions and rank prefix sums of 0/1 flags. Every kind runs in groups of 5, 19,
// one warp, one warp and one lane, and two warps (the lanes beyond the group size
// leave a short last warp) and in groups of several rows, whose lanes continue
// across the rows (if the accelerator supports groups of that size), three groups
// per launch. KernelConfig flattens the dimensions of a group to one size, so every
// accelerator runs a group of several rows as one row of that many threads (CUDA
// launches blockDim = (size, 1, 1)): the lane of a thread is its linear index
// modulo the warp size, and threadIdx.x is that linear index. Prints the number of
// wrong values per kind, and the first wrong value.
// Expected output: "<kind> wrong 0" in every line.

using System;
using System.Collections.Generic;
using System.Linq;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void CountOnesKernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        int flag = (value & 4) != 0 ? 1 : 0;
        output[index] = Warp.AllReduce(flag, (a, b) => a + b);
    }

    public static void CountZerosKernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        int flag = (value & 4) != 0 ? 0 : 1;
        output[index] = Warp.AllReduce(flag, (a, b) => a + b);
    }

    public static void ReduceCountKernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        int flag = (value & 4) != 0 ? 1 : 0;
        output[index] = Warp.Reduce(flag, (a, b) => a + b);
    }

    public static void InclusiveRankKernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        int flag = (value & 4) != 0 ? 1 : 0;
        output[index] = Warp.InclusiveScan(flag, (a, b) => a + b);
    }

    public static void ExclusiveRankKernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        int flag = (value & 4) != 0 ? 1 : 0;
        output[index] = Warp.ExclusiveScan(flag, 0, (a, b) => a + b);
    }

    public static void ExclusiveRankZerosKernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        int flag = (value & 4) != 0 ? 0 : 1;
        output[index] = Warp.ExclusiveScan(flag, 0, (a, b) => a + b);
    }

    public static void InclusiveRankZerosKernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        int flag = (value & 4) != 0 ? 0 : 1;
        output[index] = Warp.InclusiveScan(flag, (a, b) => a + b);
    }

    public static void AllReduceAddInt32Kernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        output[index] = Warp.AllReduce(value, (a, b) => a + b);
    }

    public static void InclusiveScanAddInt32Kernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        output[index] = Warp.InclusiveScan(value, (a, b) => a + b);
    }

    public static void AllReduceMinInt32Kernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        output[index] = Warp.AllReduce(value, (a, b) => Math.Min(a, b));
    }

    public static void InclusiveScanMinInt32Kernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        output[index] = Warp.InclusiveScan(value, (a, b) => Math.Min(a, b));
    }

    public static void AllReduceMaxInt32Kernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        output[index] = Warp.AllReduce(value, (a, b) => Math.Max(a, b));
    }

    public static void InclusiveScanMaxInt32Kernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        output[index] = Warp.InclusiveScan(value, (a, b) => Math.Max(a, b));
    }

    public static void AllReduceXorInt32Kernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        output[index] = Warp.AllReduce(value, (a, b) => a ^ b);
    }

    public static void InclusiveScanXorInt32Kernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        output[index] = Warp.InclusiveScan(value, (a, b) => a ^ b);
    }

    public static void AllReduceAndInt32Kernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        output[index] = Warp.AllReduce(value | 0x7FFFF0F0, (a, b) => a & b);
    }

    public static void AllReduceOrInt32Kernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        output[index] = Warp.AllReduce(value & 0x00FF00FF, (a, b) => a | b);
    }

    public static void InclusiveScanAndInt32Kernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        output[index] = Warp.InclusiveScan(value | 0x7FFFF0F0, (a, b) => a & b);
    }

    public static void ReduceAddInt32Kernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        output[index] = Warp.Reduce(value, (a, b) => a + b);
    }

    public static void ReduceMaxInt32Kernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        output[index] = Warp.Reduce(value, (a, b) => Math.Max(a, b));
    }

    public static void ExclusiveScanAddInt32Kernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        output[index] = Warp.ExclusiveScan(value, 0, (a, b) => a + b);
    }

    public static void ExclusiveScanMaxInt32Kernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        output[index] = Warp.ExclusiveScan(value, int.MinValue, (a, b) => Math.Max(a, b));
    }

    public static void ExclusiveScanMinInt32Kernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int value = input[index];
        output[index] = Warp.ExclusiveScan(value, int.MaxValue, (a, b) => Math.Min(a, b));
    }

    public static void AllReduceMinUInt32Kernel(
        ArrayView1D<uint, Stride1D.Dense> input,
        ArrayView1D<uint, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        uint value = input[index];
        output[index] = Warp.AllReduce(value, (a, b) => Math.Min(a, b));
    }

    public static void AllReduceMaxUInt32Kernel(
        ArrayView1D<uint, Stride1D.Dense> input,
        ArrayView1D<uint, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        uint value = input[index];
        output[index] = Warp.AllReduce(value, (a, b) => Math.Max(a, b));
    }

    public static void InclusiveScanMinUInt32Kernel(
        ArrayView1D<uint, Stride1D.Dense> input,
        ArrayView1D<uint, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        uint value = input[index];
        output[index] = Warp.InclusiveScan(value, (a, b) => Math.Min(a, b));
    }

    public static void ExclusiveScanMinUInt32Kernel(
        ArrayView1D<uint, Stride1D.Dense> input,
        ArrayView1D<uint, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        uint value = input[index];
        output[index] =
            Warp.ExclusiveScan(value, uint.MaxValue, (a, b) => Math.Min(a, b));
    }

    public static void ExclusiveScanMaxUInt32Kernel(
        ArrayView1D<uint, Stride1D.Dense> input,
        ArrayView1D<uint, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        uint value = input[index];
        output[index] = Warp.ExclusiveScan(value, 0u, (a, b) => Math.Max(a, b));
    }

    public static void AllReduceAddInt64Kernel(
        ArrayView1D<long, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        long value = input[index];
        output[index] = Warp.AllReduce(value, (a, b) => a + b);
    }

    public static void AllReduceMinInt64Kernel(
        ArrayView1D<long, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        long value = input[index];
        output[index] = Warp.AllReduce(value, (a, b) => Math.Min(a, b));
    }

    public static void AllReduceMaxInt64Kernel(
        ArrayView1D<long, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        long value = input[index];
        output[index] = Warp.AllReduce(value, (a, b) => Math.Max(a, b));
    }

    public static void InclusiveScanAddInt64Kernel(
        ArrayView1D<long, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        long value = input[index];
        output[index] = Warp.InclusiveScan(value, (a, b) => a + b);
    }

    public static void InclusiveScanMaxInt64Kernel(
        ArrayView1D<long, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        long value = input[index];
        output[index] = Warp.InclusiveScan(value, (a, b) => Math.Max(a, b));
    }

    public static void ExclusiveScanAddInt64Kernel(
        ArrayView1D<long, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        long value = input[index];
        output[index] = Warp.ExclusiveScan(value, 0L, (a, b) => a + b);
    }

    public static void ExclusiveScanMinInt64Kernel(
        ArrayView1D<long, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        long value = input[index];
        output[index] =
            Warp.ExclusiveScan(value, long.MaxValue, (a, b) => Math.Min(a, b));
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
        int maxGroupSize = accelerator.MaxNumThreadsPerGroup;

        // Groups of one row (with a short last warp if the size is not a multiple
        // of the warp size) and of several rows, whose threads continue the lanes
        // of the warp across the rows
        var launches = new List<Launch>();
        foreach (int size in new[]
            { 5, 19, warpSize, warpSize + 1, 2 * warpSize })
        {
            launches.Add(new Launch(
                $"group {size}",
                new KernelConfig(new Index1D(GridSize), new Index1D(size)),
                size));
        }
        foreach (var (columns, rows) in new[] { (4, 2), (4, 9), (3, 13), (8, 12) })
        {
            launches.Add(new Launch(
                $"group {columns}x{rows}",
                new KernelConfig(
                    new Index2D(GridSize, 1),
                    new Index2D(columns, rows)),
                columns * rows));
        }
        // The CPU groups are a warp of up to the warp size
        launches.RemoveAll(launch => launch.GroupSize > maxGroupSize);

        Report("count ones", Check(
            stream, warpSize, launches, Next, CountOnes,
            lanes =>
                AllReduce(Flags(lanes, false), (a, b) => a + b)));
        Report("count zeros", Check(
            stream, warpSize, launches, Next, CountZeros,
            lanes =>
                AllReduce(Flags(lanes, true), (a, b) => a + b)));
        Report("reduce count", Check(
            stream, warpSize, launches, Next, ReduceCount,
            lanes =>
                AllReduce(Flags(lanes, false), (a, b) => a + b), firstLaneOnly: true));
        Report("inclusive rank", Check(
            stream, warpSize, launches, Next, InclusiveRank,
            lanes =>
                InclusiveScan(Flags(lanes, false), (a, b) => a + b)));
        Report("exclusive rank", Check(
            stream, warpSize, launches, Next, ExclusiveRank,
            lanes =>
                ExclusiveScan(Flags(lanes, false), 0, (a, b) => a + b)));
        Report("exclusive rank zeros", Check(
            stream, warpSize, launches, Next, ExclusiveRankZeros,
            lanes =>
                ExclusiveScan(Flags(lanes, true), 0, (a, b) => a + b)));
        Report("inclusive rank zeros", Check(
            stream, warpSize, launches, Next, InclusiveRankZeros,
            lanes =>
                InclusiveScan(Flags(lanes, true), (a, b) => a + b)));
        Report("all reduce add int32", Check(
            stream, warpSize, launches, Next, AllReduceAddInt32,
            lanes =>
                AllReduce(lanes, (a, b) => a + b)));
        Report("inclusive add int32", Check(
            stream, warpSize, launches, Next, InclusiveScanAddInt32,
            lanes =>
                InclusiveScan(lanes, (a, b) => a + b)));
        Report("all reduce min int32", Check(
            stream, warpSize, launches, Next, AllReduceMinInt32,
            lanes =>
                AllReduce(lanes, (a, b) => Math.Min(a, b))));
        Report("inclusive min int32", Check(
            stream, warpSize, launches, Next, InclusiveScanMinInt32,
            lanes =>
                InclusiveScan(lanes, (a, b) => Math.Min(a, b))));
        Report("all reduce max int32", Check(
            stream, warpSize, launches, Next, AllReduceMaxInt32,
            lanes =>
                AllReduce(lanes, (a, b) => Math.Max(a, b))));
        Report("inclusive max int32", Check(
            stream, warpSize, launches, Next, InclusiveScanMaxInt32,
            lanes =>
                InclusiveScan(lanes, (a, b) => Math.Max(a, b))));
        Report("all reduce xor int32", Check(
            stream, warpSize, launches, Next, AllReduceXorInt32,
            lanes =>
                AllReduce(lanes, (a, b) => a ^ b)));
        Report("inclusive xor int32", Check(
            stream, warpSize, launches, Next, InclusiveScanXorInt32,
            lanes =>
                InclusiveScan(lanes, (a, b) => a ^ b)));
        Report("all reduce and int32", Check(
            stream, warpSize, launches, Next, AllReduceAndInt32,
            lanes =>
                AllReduce(SetBits(lanes), (a, b) => a & b)));
        Report("all reduce or int32", Check(
            stream, warpSize, launches, Next, AllReduceOrInt32,
            lanes =>
                AllReduce(lanes.Select(v => v & 0x00FF00FF).ToArray(), (a, b) => a | b)));
        Report("inclusive and int32", Check(
            stream, warpSize, launches, Next, InclusiveScanAndInt32,
            lanes =>
                InclusiveScan(SetBits(lanes), (a, b) => a & b)));
        Report("reduce add int32", Check(
            stream, warpSize, launches, Next, ReduceAddInt32,
            lanes =>
                AllReduce(lanes, (a, b) => a + b), firstLaneOnly: true));
        Report("reduce max int32", Check(
            stream, warpSize, launches, Next, ReduceMaxInt32,
            lanes =>
                AllReduce(lanes, Math.Max), firstLaneOnly: true));
        Report("exclusive add int32", Check(
            stream, warpSize, launches, Next, ExclusiveScanAddInt32,
            lanes =>
                ExclusiveScan(lanes, 0, (a, b) => a + b)));
        Report("exclusive max int32", Check(
            stream, warpSize, launches, Next, ExclusiveScanMaxInt32,
            lanes =>
                ExclusiveScan(lanes, int.MinValue, Math.Max)));
        Report("exclusive min int32", Check(
            stream, warpSize, launches, Next, ExclusiveScanMinInt32,
            lanes =>
                ExclusiveScan(lanes, int.MaxValue, Math.Min)));
        Report("all reduce min uint32", Check(
            stream, warpSize, launches, NextUInt, AllReduceMinUInt32,
            lanes =>
                AllReduce(lanes, Math.Min)));
        Report("all reduce max uint32", Check(
            stream, warpSize, launches, NextUInt, AllReduceMaxUInt32,
            lanes =>
                AllReduce(lanes, Math.Max)));
        Report("inclusive min uint32", Check(
            stream, warpSize, launches, NextUInt, InclusiveScanMinUInt32,
            lanes =>
                InclusiveScan(lanes, Math.Min)));
        Report("exclusive min uint32", Check(
            stream, warpSize, launches, NextUInt, ExclusiveScanMinUInt32,
            lanes =>
                ExclusiveScan(lanes, uint.MaxValue, Math.Min)));
        Report("exclusive max uint32", Check(
            stream, warpSize, launches, NextUInt, ExclusiveScanMaxUInt32,
            lanes =>
                ExclusiveScan(lanes, 0u, Math.Max)));
        Report("all reduce add int64", Check(
            stream, warpSize, launches, NextLong, AllReduceAddInt64,
            lanes =>
                AllReduce(lanes, (a, b) => a + b), fullWarpsOnly: true));
        Report("all reduce min int64", Check(
            stream, warpSize, launches, NextLong, AllReduceMinInt64,
            lanes =>
                AllReduce(lanes, Math.Min), fullWarpsOnly: true));
        Report("all reduce max int64", Check(
            stream, warpSize, launches, NextLong, AllReduceMaxInt64,
            lanes =>
                AllReduce(lanes, Math.Max), fullWarpsOnly: true));
        Report("inclusive add int64", Check(
            stream, warpSize, launches, NextLong, InclusiveScanAddInt64,
            lanes =>
                InclusiveScan(lanes, (a, b) => a + b)));
        Report("inclusive max int64", Check(
            stream, warpSize, launches, NextLong, InclusiveScanMaxInt64,
            lanes =>
                InclusiveScan(lanes, Math.Max)));
        Report("exclusive add int64", Check(
            stream, warpSize, launches, NextLong, ExclusiveScanAddInt64,
            lanes =>
                ExclusiveScan(lanes, 0L, (a, b) => a + b)));
        Report("exclusive min int64", Check(
            stream, warpSize, launches, NextLong, ExclusiveScanMinInt64,
            lanes =>
                ExclusiveScan(lanes, long.MaxValue, Math.Min)));
    }

    readonly record struct Launch(string Name, KernelConfig Config, int GroupSize);

    /// <summary>
    /// A scrambled value with both signs.
    /// </summary>
    static int Next(int i) => (int)((i * 2654435761L) % 100003) - 50000 + i % 3;

    /// <summary>
    /// A scrambled value with all of the bits of 32-bit values.
    /// </summary>
    static uint NextUInt(int i) => unchecked((uint)(i * 2654435761L + 40503) ^ (uint)i);

    /// <summary>
    /// A scrambled 64-bit value with both signs that needs all of the bits.
    /// </summary>
    static long NextLong(int i) => (long)Next(i) * Next(i + 7) * 3037 + Next(i + 3);

    /// <summary>
    /// The flags of the lanes: 1 if bit 2 of the value is set (0 if the flags are
    /// inverted) and 0 otherwise (1 if the flags are inverted).
    /// </summary>
    static int[] Flags(int[] lanes, bool inverted) =>
        lanes.Select(v => (v & 4) != 0 != inverted ? 1 : 0).ToArray();

    /// <summary>
    /// The values with the bits that the AND kernels set.
    /// </summary>
    static int[] SetBits(int[] lanes) =>
        lanes.Select(v => v | 0x7FFFF0F0).ToArray();

    static T[] AllReduce<T>(T[] lanes, Func<T, T, T> operation) =>
        Enumerable.Repeat(lanes.Aggregate(operation), lanes.Length).ToArray();

    static T[] InclusiveScan<T>(T[] lanes, Func<T, T, T> operation)
    {
        var result = new T[lanes.Length];
        for (int lane = 0; lane < lanes.Length; ++lane)
        {
            result[lane] = lane == 0
                ? lanes[0]
                : operation(result[lane - 1], lanes[lane]);
        }
        return result;
    }

    /// <summary>
    /// The first lane receives the identity, the others the scan of the lanes
    /// below them (without the identity).
    /// </summary>
    static T[] ExclusiveScan<T>(T[] lanes, T identity, Func<T, T, T> operation)
    {
        var inclusive = InclusiveScan(lanes, operation);
        var result = new T[lanes.Length];
        result[0] = identity;
        for (int lane = 1; lane < lanes.Length; ++lane)
            result[lane] = inclusive[lane - 1];
        return result;
    }

    static void Report(string kind, (int Wrong, string First) result) =>
        Console.WriteLine($"{kind} wrong {result.Wrong}{result.First}");

    /// <summary>
    /// Runs a kernel in all launches and returns the number of values that differ
    /// from the expected values of the running lanes of their warp, whose warps
    /// start at every multiple of the warp size in every group (and only the first
    /// lane of each warp if the result is valid in the first lane only). The
    /// all-reductions of 64-bit integers run in groups of full warps only on the
    /// targets that reduce them with shuffles: the shuffles of a warp that runs
    /// fewer lanes than the warp size read lanes that do not run.
    /// </summary>
    static (int Wrong, string First) Check<T>(
        AcceleratorStream stream,
        int warpSize,
        List<Launch> launches,
        Func<int, T> generate,
        Func<AcceleratorStream, T[], KernelConfig, T[]> run,
        Func<T[], T[]> expected,
        bool firstLaneOnly = false,
        bool fullWarpsOnly = false)
        where T : unmanaged, IEquatable<T>
    {
        int wrong = 0;
        string first = string.Empty;
        var failing = new List<string>();
        foreach (var launch in launches)
        {
            if (fullWarpsOnly && launch.GroupSize % warpSize != 0)
                continue;
            int before = wrong;
            int count = GridSize * launch.GroupSize;
            var inputData = Enumerable.Range(0, count).Select(generate).ToArray();
            var values = run(stream, inputData, launch.Config);
            for (int group = 0; group < GridSize; ++group)
            {
                for (int warp = 0; warp * warpSize < launch.GroupSize; ++warp)
                {
                    int start = group * launch.GroupSize + warp * warpSize;
                    int lanes = Math.Min(warpSize, launch.GroupSize - warp * warpSize);
                    var warpExpected = expected(
                        inputData.Skip(start).Take(lanes).ToArray());
                    for (int lane = 0; lane < (firstLaneOnly ? 1 : lanes); ++lane)
                    {
                        if (!values[start + lane].Equals(warpExpected[lane]) &&
                            wrong++ == 0)
                        {
                            first = $" ({launch.Name}, thread {start + lane}: " +
                                $"{values[start + lane]}, expected " +
                                $"{warpExpected[lane]})";
                        }
                    }
                }
            }
            if (wrong != before)
                failing.Add(launch.Name);
        }
        return (wrong, wrong > 0
            ? first + " in " + string.Join(", ", failing)
            : first);
    }

    static int[] CountOnes(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.CountOnesKernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] CountZeros(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.CountZerosKernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] ReduceCount(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.ReduceCountKernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] InclusiveRank(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.InclusiveRankKernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] ExclusiveRank(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.ExclusiveRankKernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] ExclusiveRankZeros(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.ExclusiveRankZerosKernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] InclusiveRankZeros(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.InclusiveRankZerosKernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] AllReduceAddInt32(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.AllReduceAddInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] InclusiveScanAddInt32(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.InclusiveScanAddInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] AllReduceMinInt32(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.AllReduceMinInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] InclusiveScanMinInt32(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.InclusiveScanMinInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] AllReduceMaxInt32(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.AllReduceMaxInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] InclusiveScanMaxInt32(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.InclusiveScanMaxInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] AllReduceXorInt32(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.AllReduceXorInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] InclusiveScanXorInt32(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.InclusiveScanXorInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] AllReduceAndInt32(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.AllReduceAndInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] AllReduceOrInt32(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.AllReduceOrInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] InclusiveScanAndInt32(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.InclusiveScanAndInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] ReduceAddInt32(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.ReduceAddInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] ReduceMaxInt32(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.ReduceMaxInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] ExclusiveScanAddInt32(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.ExclusiveScanAddInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] ExclusiveScanMaxInt32(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.ExclusiveScanMaxInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static int[] ExclusiveScanMinInt32(
        AcceleratorStream stream,
        int[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(data.Length);
        stream.Launch(config, index =>
            Kernels.ExclusiveScanMinInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static uint[] AllReduceMinUInt32(
        AcceleratorStream stream,
        uint[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<uint>(data.Length);
        stream.Launch(config, index =>
            Kernels.AllReduceMinUInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static uint[] AllReduceMaxUInt32(
        AcceleratorStream stream,
        uint[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<uint>(data.Length);
        stream.Launch(config, index =>
            Kernels.AllReduceMaxUInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static uint[] InclusiveScanMinUInt32(
        AcceleratorStream stream,
        uint[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<uint>(data.Length);
        stream.Launch(config, index =>
            Kernels.InclusiveScanMinUInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static uint[] ExclusiveScanMinUInt32(
        AcceleratorStream stream,
        uint[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<uint>(data.Length);
        stream.Launch(config, index =>
            Kernels.ExclusiveScanMinUInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static uint[] ExclusiveScanMaxUInt32(
        AcceleratorStream stream,
        uint[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<uint>(data.Length);
        stream.Launch(config, index =>
            Kernels.ExclusiveScanMaxUInt32Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static long[] AllReduceAddInt64(
        AcceleratorStream stream,
        long[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<long>(data.Length);
        stream.Launch(config, index =>
            Kernels.AllReduceAddInt64Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static long[] AllReduceMinInt64(
        AcceleratorStream stream,
        long[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<long>(data.Length);
        stream.Launch(config, index =>
            Kernels.AllReduceMinInt64Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static long[] AllReduceMaxInt64(
        AcceleratorStream stream,
        long[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<long>(data.Length);
        stream.Launch(config, index =>
            Kernels.AllReduceMaxInt64Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static long[] InclusiveScanAddInt64(
        AcceleratorStream stream,
        long[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<long>(data.Length);
        stream.Launch(config, index =>
            Kernels.InclusiveScanAddInt64Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static long[] InclusiveScanMaxInt64(
        AcceleratorStream stream,
        long[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<long>(data.Length);
        stream.Launch(config, index =>
            Kernels.InclusiveScanMaxInt64Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static long[] ExclusiveScanAddInt64(
        AcceleratorStream stream,
        long[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<long>(data.Length);
        stream.Launch(config, index =>
            Kernels.ExclusiveScanAddInt64Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static long[] ExclusiveScanMinInt64(
        AcceleratorStream stream,
        long[] data,
        KernelConfig config)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<long>(data.Length);
        stream.Launch(config, index =>
            Kernels.ExclusiveScanMinInt64Kernel(input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }
}
