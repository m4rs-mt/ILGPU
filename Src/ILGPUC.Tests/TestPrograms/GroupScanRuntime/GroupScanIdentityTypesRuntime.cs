// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupScanIdentityTypesRuntime.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: GroupScanIdentityTypesRuntime
// Group scans with identities that are not the neutral element of the operation, of
// the narrow, unsigned, 64-bit and half types, whose neutral elements a lowered group
// scan scans its warps from (byte, short, ushort, ulong, long and Half minimums and
// maximums, with values above the largest signed value for the ushort, byte and ulong
// minimums), in explicitly grouped launches of 8, 32, 33, 64, 65 and 256 threads
// (clamped to the maximum group size of the device). A scan applies its identity
// exactly once:
// thread i of an inclusive scan gets identity op x[0] op ... op x[i], the first
// thread of an exclusive scan the identity and thread i > 0 identity op x[0] op ...
// op x[i - 1].
// Expected output: one "group N: short max 0 short min 0 ushort min 0 ulong min 0
// ulong max 0 long max 0 long min 0 half max 0 half min 0 byte min 0" line per
// requested group size, which counts the mismatches.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Count = 10;

    // Values of an unsigned 64-bit minimum that are negative as a signed value
    public const ulong UnsignedBase = 1ul << 63;

    static int GetIndex(KernelIndex index) =>
        (int)index.GridIndex * Group.Dimension + index.GroupIndex;

    public static void ShortMaxKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count] = Group.ExclusiveScan((short)input[g], (short)0, XMath.Max);
    }

    public static void ShortMinKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 1] = Group.InclusiveScan(
            (short)input[g],
            (short)5,
            XMath.Min);
    }

    public static void UShortMinKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 2] = Group.ExclusiveScan(
            (ushort)(input[g] + 50 + 60000),
            (ushort)60020,
            XMath.Min);
    }

    public static void ULongMinKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 3] = (long)Group.ExclusiveScan(
            (ulong)(input[g] + 50) + UnsignedBase,
            UnsignedBase + 30ul,
            XMath.Min);
    }

    public static void ULongMaxKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 4] = (long)Group.InclusiveScan(
            (ulong)(input[g] + 50),
            40ul,
            XMath.Max);
    }

    public static void LongMaxKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 5] = Group.ExclusiveScan(
            (long)input[g] * 3,
            -7L,
            XMath.Max);
    }

    public static void LongMinKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 6] = Group.InclusiveScan(
            (long)input[g] * 3,
            10L,
            XMath.Min);
    }

    public static void HalfMaxKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        Half scan = Group.ExclusiveScan((Half)input[g], Half.One, XMath.Max);
        output[g * Count + 7] = (long)(float)scan;
    }

    public static void HalfMinKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        Half scan = Group.InclusiveScan((Half)input[g], (Half)(-3.0f), XMath.Min);
        output[g * Count + 8] = (long)(float)scan;
    }

    public static void ByteMinKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int g = GetIndex(index);
        output[g * Count + 9] = Group.InclusiveScan(
            (byte)(input[g] + 50 + 150),
            (byte)200,
            XMath.Min);
    }
}

static class Program
{
    static readonly string[] Names =
    [
        "short max", "short min", "ushort min", "ulong min", "ulong max", "long max",
        "long min", "half max", "half min", "byte min",
    ];

    // The identity, whether the scan is inclusive, the operation and the value of a
    // thread of a kernel
    static (long Identity, bool Inclusive, Func<long, long, long> Op, Func<int, long> Value)
        Describe(int kernel) =>
        kernel switch
        {
            0 => (0, false, Math.Max, x => x),
            1 => (5, true, Math.Min, x => x),
            2 => (60020, false, Math.Min, x => x + 50 + 60000),
            // Compared as unsigned values
            3 => (
                long.MinValue + 30,
                false,
                (a, b) => (ulong)a < (ulong)b ? a : b,
                x => long.MinValue + x + 50),
            4 => (40, true, Math.Max, x => x + 50),
            5 => (-7, false, Math.Max, x => x * 3L),
            6 => (10, true, Math.Min, x => x * 3L),
            7 => (1, false, Math.Max, x => x),
            8 => (-3, true, Math.Min, x => x),
            _ => (200, true, Math.Min, x => x + 50 + 150),
        };

    static long[] Expect(int[] x, int kernel)
    {
        var (identity, inclusive, op, value) = Describe(kernel);
        var result = new long[x.Length];
        long prefix = identity;
        for (int t = 0; t < x.Length; ++t)
        {
            long next = op(prefix, value(x[t]));
            result[t] = inclusive ? next : prefix;
            prefix = next;
        }
        return result;
    }

    static void Run(AcceleratorStream stream, int requestedGroupDim)
    {
        const int GridDim = 3;
        int groupDim = Math.Min(requestedGroupDim, stream.Accelerator!.MaxNumThreadsPerGroup);
        int total = GridDim * groupDim;
        var inputData = new int[total];
        for (int i = 0; i < total; ++i)
            inputData[i] = (i * 37 + i / 7) % 101 - 50;

        using var input = stream.Allocate1D(inputData);
        using var output = stream.Allocate1D<long>(total * Kernels.Count);
        var config = new KernelConfig(GridDim, groupDim);
        stream.Launch(config, index => Kernels.ShortMaxKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.ShortMinKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.UShortMinKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.ULongMinKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.ULongMaxKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.LongMaxKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.LongMinKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.HalfMaxKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.HalfMinKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.ByteMinKernel(index, input.View, output.View));
        stream.Synchronize();
        var r = output.GetAsArray1D();

        var mismatches = new int[Kernels.Count];
        for (int grid = 0; grid < GridDim; ++grid)
        {
            int start = grid * groupDim;
            var values = inputData.AsSpan(start, groupDim).ToArray();
            for (int kernel = 0; kernel < Kernels.Count; ++kernel)
            {
                var expected = Expect(values, kernel);
                for (int t = 0; t < groupDim; ++t)
                {
                    if (r[(start + t) * Kernels.Count + kernel] != expected[t])
                        ++mismatches[kernel];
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

        foreach (int groupDim in new[] { 8, 32, 33, 64, 65, 256 })
            Run(stream, groupDim);
    }
}
