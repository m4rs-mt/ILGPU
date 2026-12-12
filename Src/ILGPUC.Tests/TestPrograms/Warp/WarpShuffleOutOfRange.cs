// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpShuffleOutOfRange.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WarpShuffleOutOfRange
// A group of one warp shuffles int, long, float and structure values down and up
// by a constant delta of 1, a delta of 2 passed as a kernel parameter and a delta
// of Warp.Dimension - 1. It then shuffles them by xor with constant masks and
// masks passed as kernel parameters, inside and outside the warp, and from
// constant, uniform and per-lane source lanes inside and outside the warp. Every
// lane is checked: a lane whose source lane lies outside the warp gets its own
// value back.
// Expected output: int, long, float and struct mismatches 0, then xor and lane
// int, long, float and struct mismatches 0.

using System;
using ILGPU;
using ILGPU.Runtime;

struct Pair
{
    public int A;
    public float B;
}

static class Kernels
{
    public const int NumDeltas = 3;

    public static void WarpShuffleOutOfRangeKernel(
        ArrayView1D<int, Stride1D.Dense> ints,
        ArrayView1D<long, Stride1D.Dense> longs,
        ArrayView1D<float, Stride1D.Dense> floats,
        ArrayView1D<Pair, Stride1D.Dense> pairs,
        int delta)
    {
        int lane = Group.Index;
        int value = lane * 3 + 7;
        long longValue = ((long)(lane + 1) << 32) | (long)(lane + 5);
        float floatValue = lane + 0.5f;
        var pair = new Pair { A = lane * 2 + 1, B = lane * 0.25f + 1.0f };
        int last = Warp.Dimension - 1;

        // Results of lane l: [down 1, up 1, down delta, up delta, down last, up last]
        int offset = lane * NumDeltas * 2;
        ints[offset] = Warp.ShuffleDown(value, 1);
        ints[offset + 1] = Warp.ShuffleUp(value, 1);
        ints[offset + 2] = Warp.ShuffleDown(value, delta);
        ints[offset + 3] = Warp.ShuffleUp(value, delta);
        ints[offset + 4] = Warp.ShuffleDown(value, last);
        ints[offset + 5] = Warp.ShuffleUp(value, last);

        longs[offset] = Warp.ShuffleDown(longValue, 1);
        longs[offset + 1] = Warp.ShuffleUp(longValue, 1);
        longs[offset + 2] = Warp.ShuffleDown(longValue, delta);
        longs[offset + 3] = Warp.ShuffleUp(longValue, delta);
        longs[offset + 4] = Warp.ShuffleDown(longValue, last);
        longs[offset + 5] = Warp.ShuffleUp(longValue, last);

        floats[offset] = Warp.ShuffleDown(floatValue, 1);
        floats[offset + 1] = Warp.ShuffleUp(floatValue, 1);
        floats[offset + 2] = Warp.ShuffleDown(floatValue, delta);
        floats[offset + 3] = Warp.ShuffleUp(floatValue, delta);
        floats[offset + 4] = Warp.ShuffleDown(floatValue, last);
        floats[offset + 5] = Warp.ShuffleUp(floatValue, last);

        pairs[offset] = Warp.ShuffleDown(pair, 1);
        pairs[offset + 1] = Warp.ShuffleUp(pair, 1);
        pairs[offset + 2] = Warp.ShuffleDown(pair, delta);
        pairs[offset + 3] = Warp.ShuffleUp(pair, delta);
        pairs[offset + 4] = Warp.ShuffleDown(pair, last);
        pairs[offset + 5] = Warp.ShuffleUp(pair, last);
    }

    public const int NumXorLaneShuffles = 10;

    public static void WarpShuffleXorLaneOutOfRangeKernel(
        ArrayView1D<int, Stride1D.Dense> ints,
        ArrayView1D<long, Stride1D.Dense> longs,
        ArrayView1D<float, Stride1D.Dense> floats,
        ArrayView1D<Pair, Stride1D.Dense> pairs,
        int three,
        int outside,
        int negative)
    {
        int lane = Group.Index;
        int value = lane * 3 + 7;
        long longValue = ((long)(lane + 1) << 32) | (long)(lane + 5);
        float floatValue = lane + 0.5f;
        var pair = new Pair { A = lane * 2 + 1, B = lane * 0.25f + 1.0f };

        // Results of lane l: [xor 1, xor dimension, xor three, xor outside,
        // xor negative, from l + 1, from l - 2, from outside, from 0, from -1]
        int offset = lane * NumXorLaneShuffles;
        ints[offset] = Warp.ShuffleXor(value, 1);
        ints[offset + 1] = Warp.ShuffleXor(value, Warp.Dimension);
        ints[offset + 2] = Warp.ShuffleXor(value, three);
        ints[offset + 3] = Warp.ShuffleXor(value, outside);
        ints[offset + 4] = Warp.ShuffleXor(value, negative);
        ints[offset + 5] = Warp.Shuffle(value, lane + 1);
        ints[offset + 6] = Warp.Shuffle(value, lane - 2);
        ints[offset + 7] = Warp.Shuffle(value, outside);
        ints[offset + 8] = Warp.Shuffle(value, 0);
        ints[offset + 9] = Warp.Shuffle(value, -1);

        longs[offset] = Warp.ShuffleXor(longValue, 1);
        longs[offset + 1] = Warp.ShuffleXor(longValue, Warp.Dimension);
        longs[offset + 2] = Warp.ShuffleXor(longValue, three);
        longs[offset + 3] = Warp.ShuffleXor(longValue, outside);
        longs[offset + 4] = Warp.ShuffleXor(longValue, negative);
        longs[offset + 5] = Warp.Shuffle(longValue, lane + 1);
        longs[offset + 6] = Warp.Shuffle(longValue, lane - 2);
        longs[offset + 7] = Warp.Shuffle(longValue, outside);
        longs[offset + 8] = Warp.Shuffle(longValue, 0);
        longs[offset + 9] = Warp.Shuffle(longValue, -1);

        floats[offset] = Warp.ShuffleXor(floatValue, 1);
        floats[offset + 1] = Warp.ShuffleXor(floatValue, Warp.Dimension);
        floats[offset + 2] = Warp.ShuffleXor(floatValue, three);
        floats[offset + 3] = Warp.ShuffleXor(floatValue, outside);
        floats[offset + 4] = Warp.ShuffleXor(floatValue, negative);
        floats[offset + 5] = Warp.Shuffle(floatValue, lane + 1);
        floats[offset + 6] = Warp.Shuffle(floatValue, lane - 2);
        floats[offset + 7] = Warp.Shuffle(floatValue, outside);
        floats[offset + 8] = Warp.Shuffle(floatValue, 0);
        floats[offset + 9] = Warp.Shuffle(floatValue, -1);

        pairs[offset] = Warp.ShuffleXor(pair, 1);
        pairs[offset + 1] = Warp.ShuffleXor(pair, Warp.Dimension);
        pairs[offset + 2] = Warp.ShuffleXor(pair, three);
        pairs[offset + 3] = Warp.ShuffleXor(pair, outside);
        pairs[offset + 4] = Warp.ShuffleXor(pair, negative);
        pairs[offset + 5] = Warp.Shuffle(pair, lane + 1);
        pairs[offset + 6] = Warp.Shuffle(pair, lane - 2);
        pairs[offset + 7] = Warp.Shuffle(pair, outside);
        pairs[offset + 8] = Warp.Shuffle(pair, 0);
        pairs[offset + 9] = Warp.Shuffle(pair, -1);
    }
}

static class Program
{
    static int IntValue(int lane) => lane * 3 + 7;

    static long LongValue(int lane) => ((long)(lane + 1) << 32) | (long)(lane + 5);

    static float FloatValue(int lane) => lane + 0.5f;

    static Pair PairValue(int lane) =>
        new Pair { A = lane * 2 + 1, B = lane * 0.25f + 1.0f };

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        int warpSize = accelerator.WarpSize;
        const int Delta = 2;
        int length = warpSize * Kernels.NumDeltas * 2;

        using var ints = stream.Allocate1D<int>(length);
        using var longs = stream.Allocate1D<long>(length);
        using var floats = stream.Allocate1D<float>(length);
        using var pairs = stream.Allocate1D<Pair>(length);
        stream.Launch(new KernelConfig(1, warpSize), index =>
            Kernels.WarpShuffleOutOfRangeKernel(
                ints.View,
                longs.View,
                floats.View,
                pairs.View,
                Delta));
        stream.Synchronize();

        var intValues = ints.GetAsArray1D();
        var longValues = longs.GetAsArray1D();
        var floatValues = floats.GetAsArray1D();
        var pairValues = pairs.GetAsArray1D();
        int[] deltas = [1, Delta, warpSize - 1];
        int intMismatches = 0;
        int longMismatches = 0;
        int floatMismatches = 0;
        int pairMismatches = 0;
        for (int lane = 0; lane < warpSize; ++lane)
        {
            for (int d = 0; d < deltas.Length; ++d)
            {
                for (int up = 0; up < 2; ++up)
                {
                    int index = lane * Kernels.NumDeltas * 2 + d * 2 + up;
                    int source = up == 0 ? lane + deltas[d] : lane - deltas[d];
                    // A source lane outside the warp returns the own value
                    if (source < 0 || source >= warpSize)
                        source = lane;
                    if (intValues[index] != IntValue(source))
                        ++intMismatches;
                    if (longValues[index] != LongValue(source))
                        ++longMismatches;
                    if (floatValues[index] != FloatValue(source))
                        ++floatMismatches;
                    var expected = PairValue(source);
                    if (pairValues[index].A != expected.A ||
                        pairValues[index].B != expected.B)
                    {
                        ++pairMismatches;
                    }
                }
            }
        }
        Console.WriteLine($"int mismatches {intMismatches}");
        Console.WriteLine($"long mismatches {longMismatches}");
        Console.WriteLine($"float mismatches {floatMismatches}");
        Console.WriteLine($"struct mismatches {pairMismatches}");

        CheckXorLaneShuffles(accelerator, warpSize);
    }

    static void CheckXorLaneShuffles(Accelerator accelerator, int warpSize)
    {
        var stream = accelerator.DefaultStream;
        const int Three = 3;
        int outside = warpSize;
        const int Negative = -1;
        int length = warpSize * Kernels.NumXorLaneShuffles;

        using var ints = stream.Allocate1D<int>(length);
        using var longs = stream.Allocate1D<long>(length);
        using var floats = stream.Allocate1D<float>(length);
        using var pairs = stream.Allocate1D<Pair>(length);
        stream.Launch(new KernelConfig(1, warpSize), index =>
            Kernels.WarpShuffleXorLaneOutOfRangeKernel(
                ints.View,
                longs.View,
                floats.View,
                pairs.View,
                Three,
                outside,
                Negative));
        stream.Synchronize();

        var intValues = ints.GetAsArray1D();
        var longValues = longs.GetAsArray1D();
        var floatValues = floats.GetAsArray1D();
        var pairValues = pairs.GetAsArray1D();
        int[] masks = [1, warpSize, Three, outside, Negative];
        int intMismatches = 0;
        int longMismatches = 0;
        int floatMismatches = 0;
        int pairMismatches = 0;
        for (int lane = 0; lane < warpSize; ++lane)
        {
            int[] sources =
            [
                lane ^ masks[0],
                lane ^ masks[1],
                lane ^ masks[2],
                lane ^ masks[3],
                lane ^ masks[4],
                lane + 1,
                lane - 2,
                outside,
                0,
                -1,
            ];
            for (int i = 0; i < sources.Length; ++i)
            {
                int index = lane * Kernels.NumXorLaneShuffles + i;
                int source = sources[i];
                // A source lane outside the warp returns the own value
                if (source < 0 || source >= warpSize)
                    source = lane;
                if (intValues[index] != IntValue(source))
                    ++intMismatches;
                if (longValues[index] != LongValue(source))
                    ++longMismatches;
                if (floatValues[index] != FloatValue(source))
                    ++floatMismatches;
                var expected = PairValue(source);
                if (pairValues[index].A != expected.A ||
                    pairValues[index].B != expected.B)
                {
                    ++pairMismatches;
                }
            }
        }
        Console.WriteLine($"xor and lane int mismatches {intMismatches}");
        Console.WriteLine($"xor and lane long mismatches {longMismatches}");
        Console.WriteLine($"xor and lane float mismatches {floatMismatches}");
        Console.WriteLine($"xor and lane struct mismatches {pairMismatches}");
    }
}
