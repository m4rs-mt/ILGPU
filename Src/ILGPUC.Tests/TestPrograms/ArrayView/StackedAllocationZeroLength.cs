// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StackedAllocationZeroLength.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: StackedAllocationZeroLength
// Each thread splits its own 8-byte region with a StackedAllocationHelper into
// int[0], byte[1], long[0], byte[7] and int[0]. The zero-length allocations return
// empty views and do not change the allocated bytes, also after the region is full.
// Expected output per thread t: "0 1 1 0 8 8 0 | 1+t 2+t"
// (int[0] length, allocated bytes after byte[1] and after long[0], long[0] length,
// allocated bytes after byte[7] and after int[0], int[0] length | the first two bytes
// of the region)

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int RegionSize = 8;
    public const int Outputs = 7;

    public static void StackedAllocationZeroLengthKernel(
        Index1D index,
        ArrayView1D<byte, Stride1D.Dense> bytes,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        var region = bytes.AsContiguous().SubView(index.X * RegionSize, RegionSize);
        var o = output.AsContiguous().SubView(index.X * Outputs, Outputs);
        var helper = new StackedAllocationHelper(region);

        var emptyInts = helper.Allocate<int>(0);
        o[0] = emptyInts.Length;
        var first = helper.Allocate<byte>(1);
        o[1] = helper.Allocated;
        var emptyLongs = helper.Allocate<long>(0);
        o[2] = helper.Allocated;
        o[3] = emptyLongs.Length;
        var rest = helper.Allocate<byte>(7);
        o[4] = helper.Allocated;
        var emptyAtEnd = helper.Allocate<int>(0);
        o[5] = helper.Allocated;
        o[6] = emptyAtEnd.Length;

        first[0] = (byte)(1 + index.X);
        rest[0] = (byte)(2 + index.X);
    }
}

static class Program
{
    static void Main()
    {
        const int threads = 2;
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var bytes = stream.Allocate1D<byte>(threads * Kernels.RegionSize);
        using var output = stream.Allocate1D<long>(threads * Kernels.Outputs);
        bytes.View.MemSetToZero(stream);
        stream.Launch((Index1D)threads, index => Kernels.StackedAllocationZeroLengthKernel(index, bytes.View, output.View));
        stream.Synchronize();

        var data = bytes.GetAsArray1D();
        var values = output.GetAsArray1D();
        for (int t = 0; t < threads; ++t)
        {
            var o = t * Kernels.Outputs;
            var b = t * Kernels.RegionSize;
            Console.WriteLine(
                $"{values[o]} {values[o + 1]} {values[o + 2]} {values[o + 3]} {values[o + 4]} {values[o + 5]} {values[o + 6]} | " +
                $"{data[b]} {data[b + 1]}");
        }
    }
}
