// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NarrowCompareVotes.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: NarrowCompareVotes
// Warp and group votes, sums and scans of signed 16-bit and 8-bit compares with
// constants, with and without warp shuffles of the narrow values, and of a
// 32-bit compare for reference. Every group is one warp. Group 0 holds negative
// values only, group 1 positive values only, the others mixed signs. The host
// recomputes every result and prints the number of mismatching threads per
// kernel.
// Expected output: "<kernel> 0" for every kernel

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    static int Add(int a, int b) => a + b;

    static int Global(KernelIndex index) =>
        (int)index.GridIndex * Group.Dimension + index.GroupIndex;

    public static void ShortOr(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = Global(index);
        short s = (short)input[g];
        output[g] = Warp.BarrierOr(s < 100) ? 1 : 0;
    }

    public static void ShortAnd(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = Global(index);
        short s = (short)input[g];
        output[g] = Warp.BarrierAnd(s > -30000) ? 1 : 0;
    }

    public static void ShortPopCount(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = Global(index);
        short s = (short)input[g];
        output[g] = Warp.BarrierPopCount(s < 100);
    }

    public static void SByteOr(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = Global(index);
        sbyte b = (sbyte)input[g];
        output[g] = Warp.BarrierOr(b < 10) ? 1 : 0;
    }

    public static void IntOr(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = Global(index);
        int x = input[g] % 1000;
        output[g] = Warp.BarrierOr(x < -900) ? 1 : 0;
    }

    // Warp.Shuffle<short> shuffles a 32-bit value, Warp.Shuffle<Half> a 16-bit one
    public static void ShuffledShortOr(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = Global(index);
        short s = Warp.Shuffle((short)input[g], Warp.LaneIndex ^ 1);
        output[g] = Warp.BarrierOr(s < 100) ? 1 : 0;
    }

    public static void ShuffledHalfBitsOr(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = Global(index);
        Half h = BitConverter.Int16BitsToHalf((short)input[g]);
        Half x = Warp.Shuffle(h, Warp.LaneIndex ^ 1);
        output[g] = Warp.BarrierOr(BitConverter.HalfToInt16Bits(x) < 100) ? 1 : 0;
    }

    public static void ShuffledHalfNegativeOr(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = Global(index);
        Half h = BitConverter.Int16BitsToHalf((short)input[g]);
        Half x = Warp.Shuffle(h, Warp.LaneIndex ^ 1);
        output[g] = Warp.BarrierOr(BitConverter.HalfToInt16Bits(x) < 0) ? 1 : 0;
    }

    public static void ShortExclusiveScan(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = Global(index);
        short s = (short)input[g];
        output[g] = Warp.ExclusiveScan(s < 100 ? 1 : 0, 0, Add);
    }

    public static void ShortAllReduce(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = Global(index);
        short s = (short)input[g];
        output[g] = Warp.AllReduce(s < 100 ? 1 : 0, Add);
    }

    public static void ShortGroupOr(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = Global(index);
        short s = (short)input[g];
        output[g] = Group.BarrierOr(s < 100) ? 1 : 0;
    }

    public static void ShortGroupAnd(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = Global(index);
        short s = (short)input[g];
        output[g] = Group.BarrierAnd(s > -30000) ? 1 : 0;
    }

    public static void ShortGroupExclusiveScan(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int g = Global(index);
        short s = (short)input[g];
        output[g] = Group.ExclusiveScan(s < 100 ? 1 : 0, 0, Add);
    }
}

static class Program
{
    const int Length = 4096;

    static void Launch(
        AcceleratorStream stream,
        KernelConfig config,
        string name,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        switch (name)
        {
            case "ShortOr":
                stream.Launch(in config, i => Kernels.ShortOr(i, input, output));
                break;
            case "ShortAnd":
                stream.Launch(in config, i => Kernels.ShortAnd(i, input, output));
                break;
            case "ShortPopCount":
                stream.Launch(in config, i => Kernels.ShortPopCount(i, input, output));
                break;
            case "SByteOr":
                stream.Launch(in config, i => Kernels.SByteOr(i, input, output));
                break;
            case "IntOr":
                stream.Launch(in config, i => Kernels.IntOr(i, input, output));
                break;
            case "ShuffledShortOr":
                stream.Launch(
                    in config,
                    i => Kernels.ShuffledShortOr(i, input, output));
                break;
            case "ShuffledHalfBitsOr":
                stream.Launch(
                    in config,
                    i => Kernels.ShuffledHalfBitsOr(i, input, output));
                break;
            case "ShuffledHalfNegativeOr":
                stream.Launch(
                    in config,
                    i => Kernels.ShuffledHalfNegativeOr(i, input, output));
                break;
            case "ShortExclusiveScan":
                stream.Launch(
                    in config,
                    i => Kernels.ShortExclusiveScan(i, input, output));
                break;
            case "ShortAllReduce":
                stream.Launch(in config, i => Kernels.ShortAllReduce(i, input, output));
                break;
            case "ShortGroupOr":
                stream.Launch(in config, i => Kernels.ShortGroupOr(i, input, output));
                break;
            case "ShortGroupAnd":
                stream.Launch(in config, i => Kernels.ShortGroupAnd(i, input, output));
                break;
            case "ShortGroupExclusiveScan":
                stream.Launch(
                    in config,
                    i => Kernels.ShortGroupExclusiveScan(i, input, output));
                break;
        }
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        // One warp per group
        int groupSize = accelerator.WarpSize;
        int gridSize = Length / groupSize;
        var data = new int[Length];
        for (int i = 0; i < Length; ++i)
        {
            long v = (long)i * 2654435761L % 100003L - 50000L;
            data[i] = i < groupSize ? -(int)(Math.Abs(v) % 30000) - 1
                : i < 2 * groupSize ? (int)(Math.Abs(v) % 30000) + 200
                : (int)v;
        }

        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(Length);
        var config = new KernelConfig(gridSize, groupSize);

        void Check(
            string name,
            Func<int, short> value,
            Func<short, bool> predicate,
            Func<bool[], int, int> vote)
        {
            output.MemSetToZero(stream);
            Launch(stream, config, name, input.View, output.View);
            stream.Synchronize();
            var result = output.GetAsArray1D();
            int wrong = 0;
            for (int w = 0; w < gridSize; ++w)
            {
                var p = new bool[groupSize];
                for (int l = 0; l < groupSize; ++l)
                    p[l] = predicate(value(w * groupSize + l));
                for (int l = 0; l < groupSize; ++l)
                    wrong += result[w * groupSize + l] != vote(p, l) ? 1 : 0;
            }
            Console.WriteLine($"{name} {wrong}");
        }

        int Any(bool[] p, int l) => Array.IndexOf(p, true) >= 0 ? 1 : 0;
        int All(bool[] p, int l) => Array.IndexOf(p, false) < 0 ? 1 : 0;
        int Count(bool[] p, int l) => Below(p, p.Length);
        int Below(bool[] p, int l)
        {
            int c = 0;
            for (int j = 0; j < l; ++j)
                c += p[j] ? 1 : 0;
            return c;
        }
        short Own(int i) => (short)data[i];
        short Neighbour(int i) => (short)data[i ^ 1];
        short OwnByte(int i) => (sbyte)data[i];

        Check("ShortOr", Own, s => s < 100, Any);
        Check("ShortAnd", Own, s => s > -30000, All);
        Check("ShortPopCount", Own, s => s < 100, Count);
        Check("SByteOr", OwnByte, s => s < 10, Any);
        Check("IntOr", i => (short)(data[i] % 1000), s => s < -900, Any);
        Check("ShuffledShortOr", Neighbour, s => s < 100, Any);
        Check("ShuffledHalfBitsOr", Neighbour, s => s < 100, Any);
        Check("ShuffledHalfNegativeOr", Neighbour, s => s < 0, Any);
        Check("ShortExclusiveScan", Own, s => s < 100, Below);
        Check("ShortAllReduce", Own, s => s < 100, Count);
        Check("ShortGroupOr", Own, s => s < 100, Any);
        Check("ShortGroupAnd", Own, s => s > -30000, All);
        Check("ShortGroupExclusiveScan", Own, s => s < 100, Below);
    }
}
