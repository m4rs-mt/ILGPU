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
// The results are compared bit for bit with the values of the source lanes;
// ShuffleDown and ShuffleUp are only checked where the source lane is in the
// warp.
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

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        const int N = 128;
        var values = new Half[N];
        for (int i = 0; i < N; ++i)
            values[i] = (Half)(i * 0.5f - 7.25f);
        ushort[] special = [0x0000, 0x8000, 0x7C00, 0xFC00, 0x7E01, 0x0001, 0x7BFF];
        for (int i = 0; i < special.Length; ++i)
            values[i * 9 + 3] = BitConverter.UInt16BitsToHalf(special[i]);

        using var input = stream.Allocate1D(values);
        using var output = stream.Allocate1D<Half>(N * 5);
        using var warpSizeBuffer = stream.Allocate1D<int>(1);
        stream.Launch((Index1D)N, index => Kernels.WarpShuffleHalfKernel(
            index, input.View, output.View, warpSizeBuffer.View));
        stream.Synchronize();

        var results = output.GetAsArray1D();
        int warpSize = warpSizeBuffer.GetAsArray1D()[0];
        string[] names = ["shuffle", "shuffle xor", "shuffle down", "shuffle up", "broadcast"];
        var mismatches = new int[names.Length];
        for (int i = 0; i < N; ++i)
        {
            int lane = i % warpSize;
            int warpStart = i - lane;
            int[] sources =
            [
                warpStart + (lane + 1) % warpSize,
                i ^ 1,
                lane + 1 < warpSize ? i + 1 : -1,
                lane > 0 ? i - 1 : -1,
                warpStart,
            ];
            for (int kind = 0; kind < names.Length; ++kind)
            {
                int source = sources[kind];
                if (source < 0)
                    continue;
                if (Bits(results[i * 5 + kind]) != Bits(values[source]))
                    ++mismatches[kind];
            }
        }
        for (int kind = 0; kind < names.Length; ++kind)
            Console.WriteLine($"{names[kind]} mismatches {mismatches[kind]}");
    }
}
