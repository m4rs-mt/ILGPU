// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpBarrierPopCountNarrowCompare.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WarpBarrierPopCountNarrowCompare
// Warp.BarrierPopCount of compares of signed 16-bit and 8-bit values with
// constants, which the Metal compiler gets wrong in a SIMD-group vote
// (simd_ballot) of the compare, and a warp all-reduce of a 64-bit value, whose
// lowering counts the running lanes. Every group is one warp. The host
// recomputes every result and prints the number of wrong threads per kernel.
// Expected output: "<kernel> 0" for every kernel.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void ShortPopCount(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        short value = (short)input[global];
        output[global] = Warp.BarrierPopCount(value < 100);
    }

    public static void SBytePopCount(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        sbyte value = (sbyte)input[global];
        output[global] = Warp.BarrierPopCount(value < 10);
    }

    public static void LongAllReduce(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        long value = (short)input[global] < 100 ? 1L : 0L;
        output[global] = (int)Warp.AllReduce(value, (a, b) => a + b);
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
            case "ShortPopCount":
                stream.Launch(config, index => Kernels.ShortPopCount(input, output));
                break;
            case "SBytePopCount":
                stream.Launch(config, index => Kernels.SBytePopCount(input, output));
                break;
            default:
                stream.Launch(config, index => Kernels.LongAllReduce(input, output));
                break;
        }
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        int groupSize = accelerator.WarpSize;
        int n = GridSize * groupSize;
        var data = new int[n];
        for (int i = 0; i < n; ++i)
        {
            // Mixed signs; group 0 is all negative, group 1 all positive
            long v = i * 2654435761L % 100003L - 50000L;
            data[i] = i < groupSize ? -(int)(Math.Abs(v) % 30000) - 1
                : i < 2 * groupSize ? (int)(Math.Abs(v) % 30000) + 200
                : (int)v;
        }

        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(n);
        var config = new KernelConfig(GridSize, groupSize);

        void Check(string name, Func<int, bool> predicate)
        {
            output.MemSetToZero(stream);
            Launch(stream, config, name, input.View, output.View);
            stream.Synchronize();
            var result = output.GetAsArray1D();
            int wrong = 0;
            for (int group = 0; group < GridSize; ++group)
            {
                int count = 0;
                for (int lane = 0; lane < groupSize; ++lane)
                    count += predicate(data[group * groupSize + lane]) ? 1 : 0;
                for (int lane = 0; lane < groupSize; ++lane)
                {
                    if (result[group * groupSize + lane] != count)
                        ++wrong;
                }
            }
            Console.WriteLine($"{name} {wrong}");
        }

        Check("ShortPopCount", x => (short)x < 100);
        Check("SBytePopCount", x => (sbyte)x < 10);
        Check("LongAllReduce", x => (short)x < 100);
    }
}
