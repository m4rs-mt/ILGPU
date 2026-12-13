// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SmallIntCastCollectivesRuntime.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: SmallIntCastCollectivesRuntime
// Group and warp reductions and scans over byte, sbyte, short and ushort values with
// the operations +, *, &, | and ^ written as C# lambdas narrow them, such as
// (a, b) => (byte)(a * b), which wrap around in the type of the values. The values
// make sums and products overflow, in groups of several warps where the device
// allows.
// Expected output: one line "<type> <collective> mismatches 0" per collective and
// type.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Count = 8;

    public static void ByteCollectivesKernel(
        ArrayView1D<byte, Stride1D.Dense> input,
        ArrayView1D<byte, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        byte value = input[index];
        int offset = index * Count;
        output[offset] = Group.Reduce(value, (byte)0, (a, b) => (byte)(a + b));
        output[offset + 1] = Group.AllReduce(value, (byte)1, (a, b) => (byte)(a * b));
        output[offset + 2] = Group.InclusiveScan(value, (byte)0, (a, b) => (byte)(a ^ b));
        output[offset + 3] = Group.ExclusiveScan(
            value,
            byte.MaxValue,
            (a, b) => (byte)(a & b));
        output[offset + 4] = Warp.Reduce(value, (a, b) => (byte)(a | b));
        output[offset + 5] = Warp.AllReduce(value, (a, b) => (byte)(a + b));
        output[offset + 6] = Warp.InclusiveScan(value, (a, b) => (byte)(a * b));
        output[offset + 7] = Warp.ExclusiveScan(value, (byte)0, (a, b) => (byte)(a + b));
    }

    public static void SByteCollectivesKernel(
        ArrayView1D<sbyte, Stride1D.Dense> input,
        ArrayView1D<sbyte, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        sbyte value = input[index];
        int offset = index * Count;
        output[offset] = Group.Reduce(value, (sbyte)0, (a, b) => (sbyte)(a + b));
        output[offset + 1] = Group.AllReduce(value, (sbyte)1, (a, b) => (sbyte)(a * b));
        output[offset + 2] = Group.InclusiveScan(
            value,
            (sbyte)0,
            (a, b) => (sbyte)(a ^ b));
        output[offset + 3] = Group.ExclusiveScan(
            value,
            (sbyte)-1,
            (a, b) => (sbyte)(a & b));
        output[offset + 4] = Warp.Reduce(value, (a, b) => (sbyte)(a | b));
        output[offset + 5] = Warp.AllReduce(value, (a, b) => (sbyte)(a + b));
        output[offset + 6] = Warp.InclusiveScan(value, (a, b) => (sbyte)(a * b));
        output[offset + 7] = Warp.ExclusiveScan(
            value,
            (sbyte)0,
            (a, b) => (sbyte)(a + b));
    }

    public static void ShortCollectivesKernel(
        ArrayView1D<short, Stride1D.Dense> input,
        ArrayView1D<short, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        short value = input[index];
        int offset = index * Count;
        output[offset] = Group.Reduce(value, (short)0, (a, b) => (short)(a + b));
        output[offset + 1] = Group.AllReduce(value, (short)1, (a, b) => (short)(a * b));
        output[offset + 2] = Group.InclusiveScan(
            value,
            (short)0,
            (a, b) => (short)(a ^ b));
        output[offset + 3] = Group.ExclusiveScan(
            value,
            (short)-1,
            (a, b) => (short)(a & b));
        output[offset + 4] = Warp.Reduce(value, (a, b) => (short)(a | b));
        output[offset + 5] = Warp.AllReduce(value, (a, b) => (short)(a + b));
        output[offset + 6] = Warp.InclusiveScan(value, (a, b) => (short)(a * b));
        output[offset + 7] = Warp.ExclusiveScan(
            value,
            (short)0,
            (a, b) => (short)(a + b));
    }

    public static void UShortCollectivesKernel(
        ArrayView1D<ushort, Stride1D.Dense> input,
        ArrayView1D<ushort, Stride1D.Dense> output)
    {
        int index = (int)Grid.GlobalThreadIndex;
        ushort value = input[index];
        int offset = index * Count;
        output[offset] = Group.Reduce(value, (ushort)0, (a, b) => (ushort)(a + b));
        output[offset + 1] = Group.AllReduce(
            value,
            (ushort)1,
            (a, b) => (ushort)(a * b));
        output[offset + 2] = Group.InclusiveScan(
            value,
            (ushort)0,
            (a, b) => (ushort)(a ^ b));
        output[offset + 3] = Group.ExclusiveScan(
            value,
            ushort.MaxValue,
            (a, b) => (ushort)(a & b));
        output[offset + 4] = Warp.Reduce(value, (a, b) => (ushort)(a | b));
        output[offset + 5] = Warp.AllReduce(value, (a, b) => (ushort)(a + b));
        output[offset + 6] = Warp.InclusiveScan(value, (a, b) => (ushort)(a * b));
        output[offset + 7] = Warp.ExclusiveScan(
            value,
            (ushort)0,
            (a, b) => (ushort)(a + b));
    }
}

static class Program
{
    static readonly string[] Names =
    [
        "group reduce add",
        "group all reduce mul",
        "group inclusive scan xor",
        "group exclusive scan and",
        "warp reduce or",
        "warp all reduce add",
        "warp inclusive scan mul",
        "warp exclusive scan add",
    ];

    /// <summary>
    /// Returns the expected result of each collective of each thread, computed
    /// over the given values in 64 bits and wrapped around in the type of the
    /// values by the given function.
    /// </summary>
    static long[] Expect(
        long[] values,
        int groupSize,
        int warpSize,
        Func<long, long> wrap)
    {
        var expected = new long[values.Length * Kernels.Count];
        for (int i = 0; i < values.Length; i++)
        {
            int group = i / groupSize * groupSize;
            int warp = group + (i - group) / warpSize * warpSize;
            int warpEnd = Math.Min(warp + warpSize, group + groupSize);
            long groupSum = 0, groupProduct = 1, prefixXor = 0, prefixAnd = -1;
            for (int j = group; j < group + groupSize; j++)
            {
                groupSum += values[j];
                groupProduct *= values[j];
                if (j <= i)
                    prefixXor ^= values[j];
                if (j < i)
                    prefixAnd &= values[j];
            }
            long warpOr = 0, warpSum = 0, warpPrefixProduct = 1, warpPrefixSum = 0;
            for (int j = warp; j < warpEnd; j++)
            {
                warpOr |= values[j];
                warpSum += values[j];
                if (j <= i)
                    warpPrefixProduct *= values[j];
                if (j < i)
                    warpPrefixSum += values[j];
            }

            int offset = i * Kernels.Count;
            expected[offset] = wrap(groupSum);
            expected[offset + 1] = wrap(groupProduct);
            expected[offset + 2] = wrap(prefixXor);
            expected[offset + 3] = wrap(prefixAnd);
            expected[offset + 4] = wrap(warpOr);
            expected[offset + 5] = wrap(warpSum);
            expected[offset + 6] = wrap(warpPrefixProduct);
            expected[offset + 7] = wrap(warpPrefixSum);
        }
        return expected;
    }

    static void Report(
        string type,
        long[] actual,
        long[] expected,
        int groupSize,
        int warpSize)
    {
        for (int k = 0; k < Kernels.Count; k++)
        {
            int mismatches = 0;
            string first = string.Empty;
            for (int i = 0; i < actual.Length / Kernels.Count; i++)
            {
                // A reduction is only valid in the first thread of a group or warp
                if (k == 0 && i % groupSize != 0 ||
                    k == 4 && i % groupSize % warpSize != 0)
                {
                    continue;
                }
                int offset = i * Kernels.Count + k;
                if (actual[offset] == expected[offset])
                    continue;
                if (mismatches++ == 0)
                {
                    first = $" (thread {i}: {actual[offset]}, " +
                        $"expected {expected[offset]})";
                }
            }
            Console.WriteLine($"{type} {Names[k]} mismatches {mismatches}{first}");
        }
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        int warpSize = accelerator.WarpSize;
        int groupSize = Math.Min(accelerator.MaxNumThreadsPerGroup, 4 * warpSize);
        const int GridSize = 3;
        int total = GridSize * groupSize;
        var config = new KernelConfig(GridSize, groupSize);

        // Odd values, so that products do not become zero, with the highest bit set
        // in every other value, so that sums and products overflow
        var values = new long[total];
        for (int i = 0; i < total; i++)
            values[i] = ((i * 37 + i / 5) % 113 * 2 + 1) | (i % 2 == 0 ? 0x80 : 0);

        var bytes = Array.ConvertAll(values, v => (byte)v);
        using (var input = stream.Allocate1D(bytes))
        using (var output = stream.Allocate1D<byte>(total * Kernels.Count))
        {
            stream.Launch(in config, index =>
                Kernels.ByteCollectivesKernel(input.View, output.View));
            stream.Synchronize();
            Report(
                "byte",
                Array.ConvertAll(output.GetAsArray1D(), v => (long)v),
                Expect(
                    Array.ConvertAll(bytes, v => (long)v),
                    groupSize,
                    warpSize,
                    v => (byte)v),
                groupSize,
                warpSize);
        }

        var sbytes = Array.ConvertAll(values, v => (sbyte)v);
        using (var input = stream.Allocate1D(sbytes))
        using (var output = stream.Allocate1D<sbyte>(total * Kernels.Count))
        {
            stream.Launch(in config, index =>
                Kernels.SByteCollectivesKernel(input.View, output.View));
            stream.Synchronize();
            Report(
                "sbyte",
                Array.ConvertAll(output.GetAsArray1D(), v => (long)v),
                Expect(
                    Array.ConvertAll(sbytes, v => (long)v),
                    groupSize,
                    warpSize,
                    v => (sbyte)v),
                groupSize,
                warpSize);
        }

        var shorts = Array.ConvertAll(values, v => (short)(v * 0x101));
        using (var input = stream.Allocate1D(shorts))
        using (var output = stream.Allocate1D<short>(total * Kernels.Count))
        {
            stream.Launch(in config, index =>
                Kernels.ShortCollectivesKernel(input.View, output.View));
            stream.Synchronize();
            Report(
                "short",
                Array.ConvertAll(output.GetAsArray1D(), v => (long)v),
                Expect(
                    Array.ConvertAll(shorts, v => (long)v),
                    groupSize,
                    warpSize,
                    v => (short)v),
                groupSize,
                warpSize);
        }

        var ushorts = Array.ConvertAll(values, v => (ushort)(v * 0x101));
        using (var input = stream.Allocate1D(ushorts))
        using (var output = stream.Allocate1D<ushort>(total * Kernels.Count))
        {
            stream.Launch(in config, index =>
                Kernels.UShortCollectivesKernel(input.View, output.View));
            stream.Synchronize();
            Report(
                "ushort",
                Array.ConvertAll(output.GetAsArray1D(), v => (long)v),
                Expect(
                    Array.ConvertAll(ushorts, v => (long)v),
                    groupSize,
                    warpSize,
                    v => (ushort)v),
                groupSize,
                warpSize);
        }
    }
}
