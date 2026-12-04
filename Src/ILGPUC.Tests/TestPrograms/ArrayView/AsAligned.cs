// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AsAligned.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: ArrayView AsAligned
// Kernels mark aligned sub-views of a buffer (8 elements at offsets 0 and 4
// with AsAligned16, and at offset 2 with AsAligned(8)) as aligned, write
// 100 + i through the returned views and store their lengths. They also mark
// sub-views that are not aligned (at offsets 1 and 2 with AsAligned16, and at
// offset 3 with AsAligned(8)) as aligned: kernels do not evaluate the assertion
// that checks the device address of the view, so they return these views
// unchanged as well.
// Expected output per launch of an aligned view: the length, whether the length
// and the buffer match the view AsAligned returns on the host for the same
// sub-view, and the buffer (allocations are aligned to at least 16 bytes). The
// host checks the device address of the buffer: its native pointer on the CPU,
// CUDA and ROCm and its GPU address on Metal. OpenCL hides the device address,
// so the host only checks alignments up to the base address alignment of the
// device, with the offset in the buffer. Expected output per launch of a view
// that is not aligned: the length and the buffer. The host does not call
// AsAligned for these views, as it asserts their alignment.

using System;
using System.Linq;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    static void Write(Index1D index, ArrayView<int> view, ArrayView<long> length)
    {
        if (index < view.Length)
            view[index] = 100 + index;
        if (index == 0)
            length[0] = view.Length;
    }

    public static void AsAligned16Kernel(
        Index1D index,
        ArrayView<int> view,
        ArrayView<long> length) =>
        Write(index, view.AsAligned16(), length);

    public static void AsAlignedKernel(
        Index1D index,
        ArrayView<int> view,
        ArrayView<long> length,
        int alignment) =>
        Write(index, view.AsAligned(alignment), length);
}

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var buffer = stream.Allocate1D<int>(16);
        using var length = stream.Allocate1D<long>(1);
        foreach (var (offset, alignment) in new[] { (0, 16), (4, 16), (2, 8) })
        {
            buffer.View.CopyFromCPU(stream, new int[16]);
            var view = buffer.AsContiguous().SubView(offset, 8);
            if (alignment == 16)
                stream.Launch((Index1D)8, index => Kernels.AsAligned16Kernel(index, view, length.View));
            else
                stream.Launch((Index1D)8, index => Kernels.AsAlignedKernel(index, view, length.View, alignment));
            stream.Synchronize();
            var data = buffer.GetAsArray1D();
            var lengthData = length.GetAsArray1D();

            // The view .NET returns for the same sub-view of the same buffer
            var aligned = alignment == 16 ? view.AsAligned16() : view.AsAligned(alignment);
            var expected = new int[16];
            long start = ((IContiguousArrayView)aligned).IndexInBytes / sizeof(int);
            for (int i = 0; i < aligned.Length; ++i)
                expected[start + i] = 100 + i;
            bool matches = lengthData[0] == aligned.Length && data.SequenceEqual(expected);

            Console.WriteLine($"{lengthData[0]} {matches}");
            Console.WriteLine(string.Join(" ", data));
        }

        foreach (var (offset, alignment) in new[] { (1, 16), (2, 16), (3, 8) })
        {
            buffer.View.CopyFromCPU(stream, new int[16]);
            var view = buffer.AsContiguous().SubView(offset, 8);
            if (alignment == 16)
                stream.Launch((Index1D)8, index => Kernels.AsAligned16Kernel(index, view, length.View));
            else
                stream.Launch((Index1D)8, index => Kernels.AsAlignedKernel(index, view, length.View, alignment));
            stream.Synchronize();

            Console.WriteLine(length.GetAsArray1D()[0]);
            Console.WriteLine(string.Join(" ", buffer.GetAsArray1D()));
        }
    }
}
