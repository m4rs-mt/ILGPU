// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StackedAllocationUnaligned.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: StackedAllocationUnaligned
// Each thread t hands a StackedAllocationHelper a region that starts at byte
// t * 64 + 2t + 1 of the buffer, so at an odd address, allocates byte[1], int[2],
// long[1] and short[1] and writes through these views. Every allocation must start at
// an address aligned to its element size.
// Expected output per thread: "allocated bytes, lengths | the first 26 bytes of the
// region | number of non-zero bytes of the 64-byte block of the thread outside these
// bytes"

using System;
using System.Text;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int BlockSize = 64;
    public const int RegionSize = 48;
    public const int Outputs = 5;

    public static int RegionStart(int thread) => thread * BlockSize + 2 * thread + 1;

    public static void StackedAllocationUnalignedKernel(
        Index1D index,
        ArrayView1D<byte, Stride1D.Dense> bytes,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        var region = bytes.AsContiguous().SubView(RegionStart(index.X), RegionSize);
        var helper = new StackedAllocationHelper(region);
        var first = helper.Allocate<byte>(1);
        var ints = helper.Allocate<int>(2);
        var longs = helper.Allocate<long>(1);
        var shorts = helper.Allocate<short>(1);

        first[0] = (byte)(0xA0 + index.X);
        ints[0] = 0x04030201;
        ints[1] = 0x08070605;
        longs[0] = 0x100F0E0D0C0B0A09L;
        shorts[0] = 0x1211;

        var o = output.AsContiguous().SubView(index.X * Outputs, Outputs);
        o[0] = helper.Allocated;
        o[1] = first.Length;
        o[2] = ints.Length;
        o[3] = longs.Length;
        o[4] = shorts.Length;
    }
}

static class Program
{
    static void Main()
    {
        const int threads = 4;
        const int dumped = 26;
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var bytes = stream.Allocate1D<byte>(threads * Kernels.BlockSize);
        using var output = stream.Allocate1D<long>(threads * Kernels.Outputs);
        bytes.View.MemSetToZero(stream);
        stream.Launch(
            (Index1D)threads,
            index => Kernels.StackedAllocationUnalignedKernel(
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
            for (int i = 0; i < dumped; ++i)
                dump.Append(i == 0 ? "" : " ").Append(data[start + i].ToString("x2"));
            int stray = 0;
            for (int i = t * Kernels.BlockSize; i < (t + 1) * Kernels.BlockSize; ++i)
            {
                if ((i < start || i >= start + dumped) && data[i] != 0)
                    ++stray;
            }
            Console.WriteLine(
                $"{values[o]} {values[o + 1]} {values[o + 2]} {values[o + 3]} " +
                $"{values[o + 4]} | {dump} | {stray}");
        }
    }
}
