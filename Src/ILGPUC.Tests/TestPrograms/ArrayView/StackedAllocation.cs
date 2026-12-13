// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StackedAllocation.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: StackedAllocation
// Each thread splits its own 256-byte region with a StackedAllocationHelper into
// int[2], long[1], short[3] and int[1], writes through these views and reads the
// values back through views of the whole region.
// Expected output per thread t: "28 2 1 3 1 | 10+t 20+t 4294967326+t 40+t 41+t 42+t 50+t | 0"
// (allocated bytes, lengths | values at byte offsets 0, 4, 8, 16, 18, 20, 24 |
// number of non-zero bytes past the allocated bytes)

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int RegionSize = 256;
    public const int Outputs = 12;

    public static void StackedAllocationKernel(
        Index1D index,
        ArrayView1D<byte, Stride1D.Dense> bytes,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        var region = bytes.AsContiguous().SubView(index.X * RegionSize, RegionSize);
        var helper = new StackedAllocationHelper(region);
        var ints = helper.Allocate<int>(2);
        var longs = helper.Allocate<long>(1);
        var shorts = helper.Allocate<short>(3);
        var last = helper.Allocate<int>(1);

        ints[0] = 10 + index.X;
        ints[1] = 20 + index.X;
        longs[0] = 0x1_0000_001EL + index.X;
        shorts[0] = (short)(40 + index.X);
        shorts[1] = (short)(41 + index.X);
        shorts[2] = (short)(42 + index.X);
        last[0] = 50 + index.X;

        var o = output.AsContiguous().SubView(index.X * Outputs, Outputs);
        o[0] = helper.Allocated;
        o[1] = ints.Length;
        o[2] = longs.Length;
        o[3] = shorts.Length;
        o[4] = last.Length;

        var asInts = region.Cast<int>();
        var asLongs = region.Cast<long>();
        var asShorts = region.Cast<short>();
        o[5] = asInts[0];
        o[6] = asInts[1];
        o[7] = asLongs[1];
        o[8] = asShorts[8];
        o[9] = asShorts[9];
        o[10] = asShorts[10];
        o[11] = asInts[6];
    }
}

static class Program
{
    static void Main()
    {
        const int threads = 4;
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var bytes = stream.Allocate1D<byte>(threads * Kernels.RegionSize);
        using var output = stream.Allocate1D<long>(threads * Kernels.Outputs);
        bytes.View.MemSetToZero(stream);
        stream.Launch((Index1D)threads, index => Kernels.StackedAllocationKernel(index, bytes.View, output.View));
        stream.Synchronize();

        var data = bytes.GetAsArray1D();
        var values = output.GetAsArray1D();
        for (int t = 0; t < threads; ++t)
        {
            var o = t * Kernels.Outputs;
            int stray = 0;
            for (int i = 28; i < Kernels.RegionSize; ++i)
            {
                if (data[t * Kernels.RegionSize + i] != 0)
                    ++stray;
            }
            Console.WriteLine(
                $"{values[o]} {values[o + 1]} {values[o + 2]} {values[o + 3]} {values[o + 4]} | " +
                $"{values[o + 5]} {values[o + 6]} {values[o + 7]} {values[o + 8]} {values[o + 9]} {values[o + 10]} {values[o + 11]} | " +
                $"{stray}");
        }
    }
}
