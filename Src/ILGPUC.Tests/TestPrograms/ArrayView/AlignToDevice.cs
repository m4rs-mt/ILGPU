// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AlignToDevice.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: ArrayView AlignTo with large alignments
// A kernel splits byte views at offsets 0 and 40001 of four 80 KiB buffers with
// AlignTo(32768) and AlignTo(65536) and stores the lengths of both views.
// Consecutive buffers start at different offsets modulo 64 KiB, so on Metal the
// CPU address of the contents of some buffers differs from their GPU address
// there.
// Expected output per buffer and offset: whether the lengths match the views
// AlignTo returns on the host for the same view, or "unsupported" where the
// host cannot align views to that alignment (OpenCL above the base address
// alignment of its buffers).

using System;
using System.Collections.Generic;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void AlignToKernel(
        Index1D index,
        ArrayView<byte> view,
        ArrayView<long> lengths,
        int alignment)
    {
        var (prefix, main) = view.AlignTo(alignment);
        lengths[0] = prefix.Length;
        lengths[1] = main.Length;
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

        const int size = 80 << 10;
        var buffers = new List<MemoryBuffer1D<byte, Stride1D.Dense>>();
        for (int i = 0; i < 4; ++i)
            buffers.Add(stream.Allocate1D<byte>(size));
        using var lengths = stream.Allocate1D<long>(2);
        foreach (var buffer in buffers)
        {
            foreach (var offset in new[] { 0, 40001 })
            {
                var results = new List<string>();
                foreach (var alignment in new[] { 32768, 65536 })
                {
                    var view = buffer.View.SubView(offset, size - offset - 1).BaseView;
                    stream.Launch((Index1D)1, index => Kernels.AlignToKernel(index, view, lengths.View, alignment));
                    stream.Synchronize();
                    var lengthData = lengths.GetAsArray1D();
                    try
                    {
                        var (prefix, main) = view.AlignTo(alignment);
                        results.Add((lengthData[0] == prefix.Length && lengthData[1] == main.Length).ToString());
                    }
                    catch (NotSupportedException)
                    {
                        results.Add("unsupported");
                    }
                }
                Console.WriteLine(string.Join(" ", results));
            }
        }
        foreach (var buffer in buffers)
            buffer.Dispose();
    }
}
