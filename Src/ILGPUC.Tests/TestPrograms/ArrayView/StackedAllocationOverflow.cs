// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StackedAllocationOverflow.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: StackedAllocationOverflow
// Each thread t hands a StackedAllocationHelper a 12-byte region that starts at byte
// t * 64 + 2t + 1 of the buffer, so at addresses that are 1, 3, 5 and 7 bytes past a
// multiple of 8, and allocates byte[1], long[1] and short[1]. Depending on the
// address, the padding in front of the long or the short leaves too few bytes for
// it: such an allocation returns an empty view, and nothing is written past the
// region. The thread writes through every view that is not empty.
// It then allocates int[0x4000000000000001], whose size in bytes wraps around to 4,
// and int[-1], which return empty views. Expected output per thread: "allocated bytes,
// lengths | the 12 bytes of the region |
// number of non-zero bytes of the 64-byte block of the thread outside the region"

using System;
using System.Text;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int BlockSize = 64;
    public const int RegionSize = 12;
    public const int Outputs = 6;

    public static int RegionStart(int thread) => thread * BlockSize + 2 * thread + 1;

    public static void StackedAllocationOverflowKernel(
        Index1D index,
        ArrayView1D<byte, Stride1D.Dense> bytes,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        var region = bytes.AsContiguous().SubView(RegionStart(index.X), RegionSize);
        var helper = new StackedAllocationHelper(region);
        var first = helper.Allocate<byte>(1);
        var longs = helper.Allocate<long>(1);
        var shorts = helper.Allocate<short>(1);

        // Lengths whose size in bytes is negative or wraps around to a small number
        var wrapped = helper.Allocate<int>(0x4000000000000001L);
        var negative = helper.Allocate<int>(-1);

        if (first.Length > 0)
            first[0] = (byte)(0xA0 + index.X);
        if (longs.Length > 0)
            longs[0] = 0x100F0E0D0C0B0A09L;
        if (shorts.Length > 0)
            shorts[0] = 0x1211;

        var o = output.AsContiguous().SubView(index.X * Outputs, Outputs);
        o[0] = helper.Allocated;
        o[1] = first.Length;
        o[2] = longs.Length;
        o[3] = shorts.Length;
        o[4] = wrapped.Length;
        o[5] = negative.Length;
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

        using var bytes = stream.Allocate1D<byte>(threads * Kernels.BlockSize);
        using var output = stream.Allocate1D<long>(threads * Kernels.Outputs);
        bytes.View.MemSetToZero(stream);
        stream.Launch(
            (Index1D)threads,
            index => Kernels.StackedAllocationOverflowKernel(
                index,
                bytes.View,
                output.View));
        stream.Synchronize();

        var data = bytes.GetAsArray1D();
        var values = output.GetAsArray1D();
        for (int t = 0; t < threads; ++t)
        {
            var o = t * Kernels.Outputs;
            var start = Kernels.RegionStart(t);
            var dump = new StringBuilder();
            for (int i = 0; i < Kernels.RegionSize; ++i)
                dump.Append(i == 0 ? "" : " ").Append(data[start + i].ToString("x2"));
            int stray = 0;
            for (int i = t * Kernels.BlockSize; i < (t + 1) * Kernels.BlockSize; ++i)
            {
                if ((i < start || i >= start + Kernels.RegionSize) && data[i] != 0)
                    ++stray;
            }
            Console.WriteLine(
                $"{values[o]} {values[o + 1]} {values[o + 2]} {values[o + 3]} " +
                $"{values[o + 4]} {values[o + 5]} | " +
                $"{dump} | {stray}");
        }
    }
}
