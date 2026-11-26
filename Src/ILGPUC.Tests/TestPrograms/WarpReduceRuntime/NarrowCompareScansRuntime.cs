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
// signed 16-bit value with a constant, which the Metal compiler gets wrong in a
// SIMD-group vote (simd_ballot) of the compare. Every group is one warp. The host
// recomputes every result and prints the number of wrong threads per kernel.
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

        void Check(string name, Func<bool[], int, int> expected)
        {
            output.MemSetToZero(stream);
            Launch(stream, config, name, input.View, output.View);
            stream.Synchronize();
            var result = output.GetAsArray1D();
            int wrong = 0;
            for (int group = 0; group < GridSize; ++group)
            {
                var p = new bool[groupSize];
                for (int lane = 0; lane < groupSize; ++lane)
                    p[lane] = (short)data[group * groupSize + lane] < 100;
                for (int lane = 0; lane < groupSize; ++lane)
                {
                    if (result[group * groupSize + lane] != expected(p, lane))
                        ++wrong;
                }
            }
            Console.WriteLine($"{name} {wrong}");
        }

        int Below(bool[] p, int lane)
        {
            int count = 0;
            for (int j = 0; j < lane; ++j)
                count += p[j] ? 1 : 0;
            return count;
        }

        Check("ShortExclusiveScan", Below);
        Check("ShortAllReduce", (p, lane) => Below(p, p.Length));
        Check("ShortGroupExclusiveScan", Below);
    }
}
