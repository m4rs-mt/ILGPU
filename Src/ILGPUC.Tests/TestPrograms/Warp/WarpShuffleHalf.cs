// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpShuffleHalf.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: WarpShuffleHalf
// Warp.Shuffle, Warp.ShuffleXor, Warp.ShuffleDown, Warp.ShuffleUp and
// Warp.Broadcast of System.Half values loaded from memory, among them signed
// zeros, infinities, a NaN with a payload, a subnormal and the largest value.
// Special values also sit on the first lane of every warp (indices 0, 32, 64 and
// 96), because Warp.Broadcast reads lane 0 of the warp on 32 and 64 wide devices,
// in two orders, so that every special value is broadcast on both widths.
// The results are compared bit for bit with the values of the source lanes; a
// lane of ShuffleDown or ShuffleUp whose source lane is outside the warp keeps its
// own value.
// Expected output:
//   shuffle mismatches 0
//   shuffle xor mismatches 0
//   shuffle down mismatches 0
//   shuffle up mismatches 0
//   broadcast mismatches 0

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void WarpShuffleHalfKernel(
        Index1D index,
        ArrayView1D<Half, Stride1D.Dense> input,
        ArrayView1D<Half, Stride1D.Dense> output,
        ArrayView1D<int, Stride1D.Dense> warpSize)
    {
        Half value = input[index];
        output[index * 5] = Warp.Shuffle(value, (Warp.LaneIndex + 1) % Warp.Dimension);
        output[index * 5 + 1] = Warp.ShuffleXor(value, 1);
        output[index * 5 + 2] = Warp.ShuffleDown(value, 1);
        output[index * 5 + 3] = Warp.ShuffleUp(value, 1);
        output[index * 5 + 4] = Warp.Broadcast(value);
        if (index == 0)
            warpSize[0] = Warp.Dimension;
    }
}

static class Program
{
    static ushort Bits(Half value) => BitConverter.HalfToUInt16Bits(value);

    const int N = 128;

    static void Check(
        AcceleratorStream stream,
        Half[] values,
        string[] names,
        int[] mismatches)
    {
        using var input = stream.Allocate1D(values);
        using var output = stream.Allocate1D<Half>(N * 5);
        using var warpSizeBuffer = stream.Allocate1D<int>(1);
        stream.Launch((Index1D)N, index => Kernels.WarpShuffleHalfKernel(
            index, input.View, output.View, warpSizeBuffer.View));
        stream.Synchronize();

        var results = output.GetAsArray1D();
        int warpSize = warpSizeBuffer.GetAsArray1D()[0];
        for (int i = 0; i < N; ++i)
        {
            int lane = i % warpSize;
            int warpStart = i - lane;
            int[] sources =
            [
                warpStart + (lane + 1) % warpSize,
                i ^ 1,
                lane + 1 < warpSize ? i + 1 : i,
                lane > 0 ? i - 1 : i,
                warpStart,
            ];
            for (int kind = 0; kind < names.Length; ++kind)
            {
                if (Bits(results[i * 5 + kind]) != Bits(values[sources[kind]]))
                    ++mismatches[kind];
            }
        }
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        var values = new Half[N];
        for (int i = 0; i < N; ++i)
            values[i] = (Half)(i * 0.5f - 7.25f);
        ushort[] special = [0x0000, 0x8000, 0x7C00, 0xFC00, 0x7E01, 0x0001, 0x7BFF];
        for (int i = 0; i < special.Length; ++i)
            values[i * 9 + 3] = BitConverter.UInt16BitsToHalf(special[i]);
        // Warp.Broadcast reads lane 0 of each warp: make those lanes special as
        // well. 0 and 64 are lane 0 for 32 and 64 wide warps, 32 and 96 for 32 wide
        // warps only, so the program runs twice, with the four special values on
        // these lanes in two orders, and every special value is broadcast on both
        // widths
        ushort[][] firstLanes =
        [
            [0x7E01, 0x0001, 0x8000, 0xFC00],
            [0x0001, 0x8000, 0xFC00, 0x7E01],
        ];
        string[] names = ["shuffle", "shuffle xor", "shuffle down", "shuffle up", "broadcast"];
        var mismatches = new int[names.Length];
        foreach (var bits in firstLanes)
        {
            for (int i = 0; i < bits.Length; ++i)
                values[i * 32] = BitConverter.UInt16BitsToHalf(bits[i]);
            Check(stream, values, names, mismatches);
        }
        for (int kind = 0; kind < names.Length; ++kind)
            Console.WriteLine($"{names[kind]} mismatches {mismatches[kind]}");
    }
}
