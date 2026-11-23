// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MemSet.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// Test program: MemoryBuffer MemSet
// Sets whole buffers and sub-views (also at offsets and lengths that are not multiples
// of four bytes) to byte values, then adds the index to every int element in a kernel.
// Expected output:
//   0 1 2 3 4 5 6 7
//   16843009 16843010 16843011 16843012 4 5 6 7 8 9 10 11 16843021 16843022 16843023
//     16843024 (one line)
//   127 127 127 128 128 128 128 128 127 127 127 127 127

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void AddIndexKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        data[index] += index;
    }
}

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        // A fresh buffer set to zero.
        using var zeros = stream.Allocate1D<int>(8);
        zeros.View.MemSetToZero(stream);
        stream.Launch(
            (Index1D)8, index => Kernels.AddIndexKernel(index, zeros.View));

        // A non-zero byte value, then zero on a sub-view in the middle.
        using var ints = stream.Allocate1D<int>(16);
        ints.View.MemSet(stream, 0x01);
        ints.View.SubView(4, 8).MemSetToZero(stream);
        stream.Launch(
            (Index1D)16, index => Kernels.AddIndexKernel(index, ints.View));

        // Byte views whose offset and length are not multiples of four.
        using var bytes = stream.Allocate1D<byte>(13);
        bytes.View.MemSet(stream, 0x7F);
        bytes.View.SubView(3, 5).MemSet(stream, 0x80);
        stream.Synchronize();

        Console.WriteLine(string.Join(" ", zeros.GetAsArray1D()));
        Console.WriteLine(string.Join(" ", ints.GetAsArray1D()));
        Console.WriteLine(string.Join(" ", bytes.GetAsArray1D()));
    }
}
