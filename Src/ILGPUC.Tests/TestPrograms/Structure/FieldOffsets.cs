// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FieldOffsets.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: FieldOffsets
// A kernel computes Interop.OffsetOf for fields that follow nested structures
// with explicit sizes and nested tuples, whose padding the device layout holds
// as fields, and reads the fields at these offsets through a byte pointer to a
// local copy and through a byte view of the host buffer.
// It also reads the field that follows the nested tuple in the second element
// of the buffer, at the stride of the device size.
// Expected output per field: the host offset, the device offset, the value of
// the field, the value read through the pointer, the value read through the
// view, then the host and device sizes of all structures, then the field of
// the second element, read from the view and through the byte view.

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ILGPU;
using ILGPU.Runtime;

[StructLayout(LayoutKind.Sequential, Size = 16)]
struct Sized { public int X; }

struct WithSized { public Sized S; public int B; public byte C; }

[StructLayout(LayoutKind.Sequential, Size = 8)]
struct SizedPair { public short X; public short Y; }

struct WithSizedPair { public byte A; public SizedPair P; public int B; }

struct WithTuple { public (int, (int, int)) T; public int B; }

struct WithLongTuple { public (int, int, int, int, int, int, int, int, int) T; public int B; }

static class Kernels
{
    public static unsafe void FieldOffsetKernel(
        Index1D index,
        ArrayView<WithSized> sized,
        ArrayView<WithSizedPair> pairs,
        ArrayView<WithTuple> tuples,
        ArrayView<WithLongTuple> longTuples,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        WithSized s = sized[0];
        int offset = Interop.OffsetOf<WithSized>("B");
        output[0] = offset;
        output[1] = *(int*)((byte*)&s + offset);
        output[2] = sized.Cast<byte>().SubView(offset).Cast<int>()[0];
        offset = Interop.OffsetOf<WithSized>("C");
        output[3] = offset;
        output[4] = *((byte*)&s + offset);
        output[5] = sized.Cast<byte>()[offset];

        WithSizedPair p = pairs[0];
        offset = Interop.OffsetOf<WithSizedPair>("B");
        output[6] = offset;
        output[7] = *(int*)((byte*)&p + offset);
        output[8] = pairs.Cast<byte>().SubView(offset).Cast<int>()[0];

        WithTuple t = tuples[0];
        offset = Interop.OffsetOf<WithTuple>("B");
        output[9] = offset;
        output[10] = *(int*)((byte*)&t + offset);
        output[11] = tuples.Cast<byte>().SubView(offset).Cast<int>()[0];

        WithLongTuple l = longTuples[0];
        offset = Interop.OffsetOf<WithLongTuple>("B");
        output[12] = offset;
        output[13] = *(int*)((byte*)&l + offset);
        output[14] = longTuples.Cast<byte>().SubView(offset).Cast<int>()[0];

        output[15] = Interop.SizeOf<WithSized>();
        output[16] = Interop.SizeOf<WithSizedPair>();
        output[17] = Interop.SizeOf<WithTuple>();
        output[18] = Interop.SizeOf<WithLongTuple>();
        output[19] = tuples[1].B;
        offset = Interop.SizeOf<WithTuple>() + Interop.OffsetOf<WithTuple>("B");
        output[20] = tuples.Cast<byte>().SubView(offset).Cast<int>()[0];
    }
}

static class Program
{
    static unsafe void Main()
    {
        var sized = new WithSized { S = new Sized { X = 1 }, B = 2, C = 3 };
        var pair = new WithSizedPair { A = 4, P = new SizedPair { X = 5, Y = 6 }, B = 7 };
        var tuple = new WithTuple { T = (8, (9, 10)), B = 11 };
        var secondTuple = new WithTuple { T = (22, (23, 24)), B = 25 };
        var longTuple = new WithLongTuple { T = (12, 13, 14, 15, 16, 17, 18, 19, 20), B = 21 };

        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var sizedBuffer = stream.Allocate1D<WithSized>(1);
        using var pairBuffer = stream.Allocate1D<WithSizedPair>(1);
        using var tupleBuffer = stream.Allocate1D<WithTuple>(2);
        using var longTupleBuffer = stream.Allocate1D<WithLongTuple>(1);
        using var output = stream.Allocate1D<int>(21);
        sizedBuffer.View.CopyFromCPU(stream, new[] { sized });
        pairBuffer.View.CopyFromCPU(stream, new[] { pair });
        tupleBuffer.View.CopyFromCPU(stream, new[] { tuple, secondTuple });
        longTupleBuffer.View.CopyFromCPU(stream, new[] { longTuple });
        stream.Launch((Index1D)1, index => Kernels.FieldOffsetKernel(
            index, sizedBuffer.View, pairBuffer.View, tupleBuffer.View, longTupleBuffer.View, output.View));
        stream.Synchronize();
        var d = output.GetAsArray1D();

        Console.WriteLine($"{Marshal.OffsetOf<WithSized>("B")} {d[0]} {sized.B} {d[1]} {d[2]}");
        Console.WriteLine($"{Marshal.OffsetOf<WithSized>("C")} {d[3]} {sized.C} {d[4]} {d[5]}");
        Console.WriteLine($"{Marshal.OffsetOf<WithSizedPair>("B")} {d[6]} {pair.B} {d[7]} {d[8]}");
        Console.WriteLine($"{Unsafe.ByteOffset(ref Unsafe.As<WithTuple, byte>(ref tuple), ref Unsafe.As<int, byte>(ref tuple.B))} {d[9]} {tuple.B} {d[10]} {d[11]}");
        Console.WriteLine($"{Unsafe.ByteOffset(ref Unsafe.As<WithLongTuple, byte>(ref longTuple), ref Unsafe.As<int, byte>(ref longTuple.B))} {d[12]} {longTuple.B} {d[13]} {d[14]}");
        Console.WriteLine($"{sizeof(WithSized)} {d[15]} {sizeof(WithSizedPair)} {d[16]} {sizeof(WithTuple)} {d[17]} {sizeof(WithLongTuple)} {d[18]}");
        Console.WriteLine($"{secondTuple.B} {d[19]} {d[20]}");
    }
}
