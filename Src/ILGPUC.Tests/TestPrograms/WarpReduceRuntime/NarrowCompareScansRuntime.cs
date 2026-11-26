// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NarrowCompareScansRuntime.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: NarrowCompareScansRuntime
// Warp and group exclusive scans and a warp sum of 0 or 1 from a compare of a
// signed 8-bit or 16-bit value with a constant, which the Metal compiler gets wrong
// in a SIMD-group vote (simd_ballot) of the compare. The warp kernels and the
// first group kernels run in groups of one warp, and the group scans also run in
// groups of two warps, which the CPU skips because its groups are one warp. The
// host recomputes every result and prints the number of wrong threads per kernel.
// Expected output: "<kernel> 0" for every kernel.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    static int Add(int a, int b) => a + b;

    public static void ShortExclusiveScan(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        short value = (short)input[global];
        output[global] = Warp.ExclusiveScan(value < 100 ? 1 : 0, 0, Add);
    }

    public static void ShortAllReduce(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        short value = (short)input[global];
        output[global] = Warp.AllReduce(value < 100 ? 1 : 0, Add);
    }

    public static void ShortGroupExclusiveScan(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        short value = (short)input[global];
        output[global] = Group.ExclusiveScan(value < 100 ? 1 : 0, 0, Add);
    }

    public static void SByteExclusiveScan(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        sbyte value = (sbyte)input[global];
        output[global] = Warp.ExclusiveScan(value < 100 ? 1 : 0, 0, Add);
    }

    public static void SByteAllReduce(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        sbyte value = (sbyte)input[global];
        output[global] = Warp.AllReduce(value < 100 ? 1 : 0, Add);
    }

    public static void SByteGroupExclusiveScan(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        sbyte value = (sbyte)input[global];
        output[global] = Group.ExclusiveScan(value < 100 ? 1 : 0, 0, Add);
    }
}

static class Program
{
    const int GridSize = 128;

    static void Launch(
        AcceleratorStream stream,
        KernelConfig config,
        string name,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        switch (name)
        {
            case "ShortExclusiveScan":
                stream.Launch(config, index =>
                    Kernels.ShortExclusiveScan(input, output));
                break;
            case "ShortAllReduce":
                stream.Launch(config, index =>
                    Kernels.ShortAllReduce(input, output));
                break;
            case "SByteExclusiveScan":
                stream.Launch(config, index =>
                    Kernels.SByteExclusiveScan(input, output));
                break;
            case "SByteAllReduce":
                stream.Launch(config, index =>
                    Kernels.SByteAllReduce(input, output));
                break;
            case "SByteGroupExclusiveScan":
                stream.Launch(config, index =>
                    Kernels.SByteGroupExclusiveScan(input, output));
                break;
            default:
                stream.Launch(config, index =>
                    Kernels.ShortGroupExclusiveScan(input, output));
                break;
        }
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        int warpSize = accelerator.WarpSize;
        int n = GridSize * 2 * warpSize;
        var data = new int[n];
        for (int i = 0; i < n; ++i)
        {
            // Mixed signs; the first warp is all negative, the second all positive
            long v = i * 2654435761L % 100003L - 50000L;
            data[i] = i < warpSize ? -(int)(Math.Abs(v) % 30000) - 1
                : i < 2 * warpSize ? (int)(Math.Abs(v) % 30000) + 200
                : (int)v;
        }

        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(n);

        void Check(
            string name,
            int groupSize,
            Func<int, bool> isBelow,
            Func<bool[], int, int> expected)
        {
            string label =
                $"{name}{(groupSize > warpSize ? " 2 warps" : string.Empty)}";
            if (groupSize > accelerator.MaxNumThreadsPerGroup)
            {
                // The CPU runs groups of one warp only
                Console.WriteLine($"{label} skipped");
                return;
            }

            // The grid covers the data with groups of this size
            int numGroups = n / groupSize;
            var config = new KernelConfig(numGroups, groupSize);
            output.MemSetToZero(stream);
            Launch(stream, config, name, input.View, output.View);
            stream.Synchronize();
            var result = output.GetAsArray1D();
            int wrong = 0;
            for (int group = 0; group < numGroups; ++group)
            {
                var p = new bool[groupSize];
                for (int lane = 0; lane < groupSize; ++lane)
                    p[lane] = isBelow(data[group * groupSize + lane]);
                for (int lane = 0; lane < groupSize; ++lane)
                {
                    if (result[group * groupSize + lane] != expected(p, lane))
                        ++wrong;
                }
            }
            Console.WriteLine($"{label} {wrong}");
        }

        int Below(bool[] p, int lane)
        {
            int count = 0;
            for (int j = 0; j < lane; ++j)
                count += p[j] ? 1 : 0;
            return count;
        }

        bool IsShortBelow(int value) => (short)value < 100;
        bool IsSByteBelow(int value) => (sbyte)value < 100;

        Check("ShortExclusiveScan", warpSize, IsShortBelow, Below);
        Check("ShortAllReduce", warpSize, IsShortBelow, (p, lane) => Below(p, p.Length));
        Check("ShortGroupExclusiveScan", warpSize, IsShortBelow, Below);
        Check("SByteExclusiveScan", warpSize, IsSByteBelow, Below);
        Check("SByteAllReduce", warpSize, IsSByteBelow, (p, lane) => Below(p, p.Length));
        Check("SByteGroupExclusiveScan", warpSize, IsSByteBelow, Below);
        Check("ShortGroupExclusiveScan", 2 * warpSize, IsShortBelow, Below);
        Check("SByteGroupExclusiveScan", 2 * warpSize, IsSByteBelow, Below);
    }
}
