// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AlignToSubViews.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: ArrayView AlignToSubViews
// Kernels split sub-views of a buffer (16 elements at offsets 0, 3 and 6, and
// 2 elements at offset 1, shorter than the unaligned part) with AlignTo16 and
// AlignTo(8) into a prefix and a main view whose start is aligned, write
// 100 + i through the prefix and 200 + i through the main view, and store the
// lengths of both views. A third kernel splits views of 12-byte elements, whose
// size does not divide the alignments 16 and 24, and empty views at offsets
// from an address it aligns to 32 bytes itself, so that the split does not
// depend on the address of the buffer: the masks 15 and 23 of these alignments
// only read the low five bits of an address.
// Kernels align the device address of a view. Expected output per launch of the
// first two kernels: the lengths, whether the split and the buffer match the
// views AlignTo returns on the host for the same sub-view, and the buffer
// (allocations are aligned to at least 16 bytes). The host aligns the address
// the buffer exposes on the host, which agrees with the device address for these
// alignments on the CPU, CUDA, ROCm and Metal, but not on OpenCL (the handle of
// the buffer). Expected output per launch of the third kernel: the lengths of
// the prefix and the main view and the elements of the view.

using System;
using System.Linq;
using ILGPU;
using ILGPU.Runtime;

struct Tri { public int X, Y, Z; }

static class Kernels
{
    static void Write(
        Index1D index,
        ArrayView<int> prefix,
        ArrayView<int> main,
        ArrayView<long> lengths)
    {
        if (index < prefix.Length)
            prefix[index] = 100 + index;
        else if (index - prefix.Length < main.Length)
            main[index - prefix.Length] = 200 + index - (int)prefix.Length;
        if (index == 0)
        {
            lengths[0] = prefix.Length;
            lengths[1] = main.Length;
        }
    }

    public static void AlignTo16Kernel(
        Index1D index,
        ArrayView<int> view,
        ArrayView<long> lengths)
    {
        var (prefix, main) = view.AlignTo16();
        Write(index, prefix, main, lengths);
    }

    public static void AlignToKernel(
        Index1D index,
        ArrayView<int> view,
        ArrayView<long> lengths,
        int alignment)
    {
        var (prefix, main) = view.AlignTo(alignment);
        Write(index, prefix, main, lengths);
    }

    public static void TriKernel(
        Index1D index,
        ArrayView<int> buffer,
        ArrayView<long> output,
        int offset,
        int length,
        int alignment)
    {
        var (_, aligned) = buffer.AlignTo(32);
        var view = aligned.Cast<Tri>().SubView(offset, length);
        var (prefix, main) = view.AlignTo(alignment);
        for (int i = 0; i < prefix.Length; ++i)
            prefix[i].X = 100 + i;
        for (int i = 0; i < main.Length; ++i)
            main[i].X = 200 + i;
        output[0] = prefix.Length;
        output[1] = main.Length;
        for (int i = 0; i < view.Length; ++i)
            output[2 + i] = view[i].X;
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

        using var buffer = stream.Allocate1D<int>(24);
        using var lengths = stream.Allocate1D<long>(2);
        foreach (var (offset, length) in new[] { (0, 16), (3, 16), (6, 16), (1, 2) })
        {
            foreach (var alignment in new[] { 16, 8 })
            {
                buffer.View.CopyFromCPU(stream, new int[24]);
                var view = buffer.View.SubView(offset, length);
                if (alignment == 16)
                    stream.Launch((Index1D)16, index => Kernels.AlignTo16Kernel(index, view, lengths.View));
                else
                    stream.Launch((Index1D)16, index => Kernels.AlignToKernel(index, view, lengths.View, alignment));
                stream.Synchronize();
                var data = buffer.GetAsArray1D();
                var lengthData = lengths.GetAsArray1D();

                // The split .NET computes for the same sub-view of the same buffer
                var (prefix, main) = alignment == 16 ? view.AlignTo16() : view.AlignTo(alignment);
                var expected = new int[24];
                long prefixStart = ((IContiguousArrayView)prefix).IndexInBytes / sizeof(int);
                long mainStart = ((IContiguousArrayView)main).IndexInBytes / sizeof(int);
                for (int i = 0; i < prefix.Length; ++i)
                    expected[prefixStart + i] = 100 + i;
                for (int i = 0; i < main.Length; ++i)
                    expected[mainStart + i] = 200 + i;
                bool matches = lengthData[0] == prefix.Length && lengthData[1] == main.Length &&
                    data.SequenceEqual(expected);

                Console.WriteLine($"{lengthData[0]} {lengthData[1]} {matches}");
                Console.WriteLine(string.Join(" ", data));
            }
        }

        using var tris = stream.Allocate1D<int>(64);
        using var output = stream.Allocate1D<long>(6);
        foreach (var alignment in new[] { 16, 24 })
        {
            foreach (var (offset, length) in new[] { (0, 4), (1, 4), (2, 4), (3, 4), (3, 0), (1, 0) })
            {
                tris.View.CopyFromCPU(stream, new int[64]);
                output.View.CopyFromCPU(stream, new long[6]);
                stream.Launch((Index1D)1, index => Kernels.TriKernel(index, tris.View, output.View, offset, length, alignment));
                stream.Synchronize();
                Console.WriteLine(string.Join(" ", output.GetAsArray1D()[..(2 + length)]));
            }
        }
    }
}
