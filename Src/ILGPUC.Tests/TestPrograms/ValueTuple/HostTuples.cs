// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: HostTuples.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: ValueTuple HostTuples
// Kernels read tuples and structures holding tuples that the host wrote into
// buffers and passed as kernel parameters, and tuples in static readonly
// fields, and write new values into these buffers as whole values and through
// references to their fields. The runtime aligns tuples beyond the alignments
// of their fields, such as the tuple (int, int) to 8 bytes, pads them to these
// alignments and reorders the fields of tuples by size. A last kernel computes
// the sizes and field offsets of these types.
// Expected output: per element of each buffer, the fields the kernel read,
// then the fields the host reads back, then the sizes and field offsets the
// host and the kernel compute.

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

struct WithTuple { public (int, (int, int)) T; public int B; }

struct WithMixed { public short A; public (byte, (long, short)) T; public byte C; }

struct WithPair { public int A; public (int, int) P; public int B; }

static class Kernels
{
    static readonly (int, (int, int)) Table = (5, (6, 7));

    static readonly (byte, short, long, byte) Reordered = (1, 2, 3, 4);

    public static void NestedTupleKernel(
        Index1D index,
        ArrayView<(int, (int, int))> tuples,
        ArrayView<WithTuple> structs,
        (int, (int, int)) parameter,
        WithTuple structParameter,
        ArrayView<long> output)
    {
        var t = tuples[index];
        var s = structs[index];
        int o = index * 10;
        output[o] = t.Item1;
        output[o + 1] = t.Item2.Item1;
        output[o + 2] = t.Item2.Item2;
        output[o + 3] = s.T.Item1;
        output[o + 4] = s.T.Item2.Item1;
        output[o + 5] = s.T.Item2.Item2;
        output[o + 6] = s.B;
        output[o + 7] = parameter.Item2.Item2;
        output[o + 8] = structParameter.T.Item2.Item2;
        output[o + 9] = structParameter.B;

        tuples[index] = (t.Item1 + 100, (t.Item2.Item1 + 100, t.Item2.Item2 + 100));
        ref var r = ref structs[index];
        r.T.Item2.Item2 += 1000;
        r.B += 2000;
    }

    public static void LongTupleKernel(
        Index1D index,
        ArrayView<(int, int, int, int, int, int, int, int, int)> tuples,
        ArrayView<WithPair> pairs,
        ArrayView<long> output)
    {
        var t = tuples[index];
        var p = pairs[index];
        int o = index * 6;
        output[o] = t.Item1;
        output[o + 1] = t.Item7;
        output[o + 2] = t.Item8;
        output[o + 3] = t.Item9;
        output[o + 4] = p.P.Item2;
        output[o + 5] = p.B;

        ref var r = ref tuples[index];
        r.Item8 += 100;
        r.Item9 += 200;
        pairs[index] = new WithPair { A = p.A + 10, P = (p.P.Item1 + 20, p.P.Item2 + 30), B = p.B + 40 };
    }

    public static void MixedTupleKernel(
        Index1D index,
        ArrayView<(byte, (long, short))> tuples,
        ArrayView<WithMixed> structs,
        ArrayView<long> output)
    {
        var t = tuples[index];
        var s = structs[index];
        int o = index * 7;
        output[o] = t.Item1;
        output[o + 1] = t.Item2.Item1;
        output[o + 2] = t.Item2.Item2;
        output[o + 3] = s.A;
        output[o + 4] = s.T.Item1;
        output[o + 5] = s.T.Item2.Item1;
        output[o + 6] = s.C;

        tuples[index] = ((byte)(t.Item1 + 1), (t.Item2.Item1 + 2, (short)(t.Item2.Item2 + 3)));
        ref var r = ref structs[index];
        r.T.Item2.Item2 += 4;
        r.C += 5;
    }

    public static void FloatTupleKernel(
        Index1D index,
        ArrayView<(float, float, float)> floats,
        (short, (long, byte)) parameter,
        ArrayView<long> output)
    {
        var f = floats[index];
        int o = index * 7;
        output[o] = (long)f.Item1;
        output[o + 1] = (long)f.Item3;
        output[o + 2] = parameter.Item1;
        output[o + 3] = parameter.Item2.Item1;
        output[o + 4] = parameter.Item2.Item2;
        output[o + 5] = Table.Item1 + Table.Item2.Item1 * 10 + Table.Item2.Item2 * 100 + index;
        output[o + 6] = Reordered.Item1 + Reordered.Item2 * 10 + Reordered.Item3 * 100 + Reordered.Item4 * 1000;
        floats[index] = (f.Item1 * 2, f.Item2 * 3, f.Item3 * 4);
    }

    public static void LayoutKernel(Index1D index, ArrayView<int> output)
    {
        output[0] = Interop.SizeOf<(int, (int, int))>();
        output[1] = Interop.SizeOf<WithTuple>();
        output[2] = Interop.SizeOf<(int, int, int, int, int, int, int, int, int)>();
        output[3] = Interop.SizeOf<WithPair>();
        output[4] = Interop.SizeOf<(byte, (long, short))>();
        output[5] = Interop.SizeOf<WithMixed>();
        output[6] = Interop.OffsetOf<(int, (int, int))>("Item2");
        output[7] = Interop.OffsetOf<WithTuple>("B");
        output[8] = Interop.OffsetOf<(int, int, int, int, int, int, int, int, int)>("Rest");
        output[9] = Interop.OffsetOf<WithPair>("P");
        output[10] = Interop.OffsetOf<WithPair>("B");
        output[11] = Interop.OffsetOf<(byte, (long, short))>("Item1");
        output[12] = Interop.OffsetOf<(byte, (long, short))>("Item2");
        output[13] = Interop.OffsetOf<WithMixed>("T");
        output[14] = Interop.OffsetOf<WithMixed>("C");
        output[15] = Interop.SizeOf<(float, float, float)>();
        output[16] = Interop.SizeOf<(short, (long, byte))>();
        output[17] = Interop.SizeOf<(byte, short, long, byte)>();
        output[18] = Interop.OffsetOf<(byte, short, long, byte)>("Item1");
        output[19] = Interop.OffsetOf<(byte, short, long, byte)>("Item3");
    }
}

static class Program
{
    const int Count = 3;

    static int Offset<T, F>(ref T value, ref F field) =>
        (int)Unsafe.ByteOffset(ref Unsafe.As<T, byte>(ref value), ref Unsafe.As<F, byte>(ref field));

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        var tuples = new (int, (int, int))[Count];
        var structs = new WithTuple[Count];
        var longTuples = new (int, int, int, int, int, int, int, int, int)[Count];
        var pairs = new WithPair[Count];
        var mixed = new (byte, (long, short))[Count];
        var mixedStructs = new WithMixed[Count];
        var floats = new (float, float, float)[Count];
        for (int i = 0; i < Count; i++)
        {
            int b = (i + 1) * 10;
            tuples[i] = (b + 1, (b + 2, b + 3));
            structs[i] = new WithTuple { T = (b + 4, (b + 5, b + 6)), B = b + 7 };
            longTuples[i] = (b + 1, b + 2, b + 3, b + 4, b + 5, b + 6, b + 7, b + 8, b + 9);
            pairs[i] = new WithPair { A = b + 1, P = (b + 2, b + 3), B = b + 4 };
            mixed[i] = ((byte)(b + 1), ((long)(b + 2) << 33, (short)(b + 3)));
            mixedStructs[i] = new WithMixed { A = (short)(b + 4), T = ((byte)(b + 5), ((long)(b + 6) << 33, (short)(b + 7))), C = (byte)(b + 8) };
            floats[i] = (b + 1, b + 2, b + 3);
        }
        var parameter = (1, (2, 3));
        var structParameter = new WithTuple { T = (4, (5, 6)), B = 7 };
        var mixedParameter = ((short)8, (9L << 35, (byte)10));

        using var tupleBuffer = stream.Allocate1D<(int, (int, int))>(Count);
        using var structBuffer = stream.Allocate1D<WithTuple>(Count);
        using var longTupleBuffer = stream.Allocate1D<(int, int, int, int, int, int, int, int, int)>(Count);
        using var pairBuffer = stream.Allocate1D<WithPair>(Count);
        using var mixedBuffer = stream.Allocate1D<(byte, (long, short))>(Count);
        using var mixedStructBuffer = stream.Allocate1D<WithMixed>(Count);
        using var floatBuffer = stream.Allocate1D<(float, float, float)>(Count);
        using var nestedOutput = stream.Allocate1D<long>(Count * 10);
        using var longOutput = stream.Allocate1D<long>(Count * 6);
        using var mixedOutput = stream.Allocate1D<long>(Count * 7);
        using var floatOutput = stream.Allocate1D<long>(Count * 7);
        using var layoutOutput = stream.Allocate1D<int>(20);
        tupleBuffer.View.CopyFromCPU(stream, tuples);
        structBuffer.View.CopyFromCPU(stream, structs);
        longTupleBuffer.View.CopyFromCPU(stream, longTuples);
        pairBuffer.View.CopyFromCPU(stream, pairs);
        mixedBuffer.View.CopyFromCPU(stream, mixed);
        mixedStructBuffer.View.CopyFromCPU(stream, mixedStructs);
        floatBuffer.View.CopyFromCPU(stream, floats);

        stream.Launch((Index1D)Count, index => Kernels.NestedTupleKernel(
            index, tupleBuffer.View, structBuffer.View, parameter, structParameter, nestedOutput.View));
        stream.Launch((Index1D)Count, index => Kernels.LongTupleKernel(
            index, longTupleBuffer.View, pairBuffer.View, longOutput.View));
        stream.Launch((Index1D)Count, index => Kernels.MixedTupleKernel(
            index, mixedBuffer.View, mixedStructBuffer.View, mixedOutput.View));
        stream.Launch((Index1D)Count, index => Kernels.FloatTupleKernel(
            index, floatBuffer.View, mixedParameter, floatOutput.View));
        stream.Launch((Index1D)1, index => Kernels.LayoutKernel(index, layoutOutput.View));
        stream.Synchronize();

        var nested = nestedOutput.GetAsArray1D();
        var longs = longOutput.GetAsArray1D();
        var mixedRead = mixedOutput.GetAsArray1D();
        var floatRead = floatOutput.GetAsArray1D();
        tuples = tupleBuffer.GetAsArray1D();
        structs = structBuffer.GetAsArray1D();
        longTuples = longTupleBuffer.GetAsArray1D();
        pairs = pairBuffer.GetAsArray1D();
        mixed = mixedBuffer.GetAsArray1D();
        mixedStructs = mixedStructBuffer.GetAsArray1D();
        floats = floatBuffer.GetAsArray1D();
        for (int i = 0; i < Count; i++)
        {
            Console.WriteLine(string.Join(" ", nested.AsSpan(i * 10, 10).ToArray()));
            Console.WriteLine($"{tuples[i]} {structs[i].T} {structs[i].B}");
            Console.WriteLine(string.Join(" ", longs.AsSpan(i * 6, 6).ToArray()));
            Console.WriteLine($"{longTuples[i]} {pairs[i].A} {pairs[i].P} {pairs[i].B}");
            Console.WriteLine(string.Join(" ", mixedRead.AsSpan(i * 7, 7).ToArray()));
            Console.WriteLine($"{mixed[i]} {mixedStructs[i].A} {mixedStructs[i].T} {mixedStructs[i].C}");
            Console.WriteLine(string.Join(" ", floatRead.AsSpan(i * 7, 7).ToArray()));
            Console.WriteLine(floats[i]);
        }

        var t = tuples[0];
        var s = structs[0];
        var l = longTuples[0];
        var p = pairs[0];
        var m = mixed[0];
        var ms = mixedStructs[0];
        var r = (default(byte), default(short), default(long), default(byte));
        int[] host =
        [
            Unsafe.SizeOf<(int, (int, int))>(),
            Unsafe.SizeOf<WithTuple>(),
            Unsafe.SizeOf<(int, int, int, int, int, int, int, int, int)>(),
            Unsafe.SizeOf<WithPair>(),
            Unsafe.SizeOf<(byte, (long, short))>(),
            Unsafe.SizeOf<WithMixed>(),
            Offset(ref t, ref t.Item2),
            Offset(ref s, ref s.B),
            Offset(ref l, ref l.Rest),
            Offset(ref p, ref p.P),
            Offset(ref p, ref p.B),
            Offset(ref m, ref m.Item1),
            Offset(ref m, ref m.Item2),
            Offset(ref ms, ref ms.T),
            Offset(ref ms, ref ms.C),
            Unsafe.SizeOf<(float, float, float)>(),
            Unsafe.SizeOf<(short, (long, byte))>(),
            Unsafe.SizeOf<(byte, short, long, byte)>(),
            Offset(ref r, ref r.Item1),
            Offset(ref r, ref r.Item3),
        ];
        Console.WriteLine(string.Join(" ", host));
        Console.WriteLine(string.Join(" ", layoutOutput.GetAsArray1D()));
    }
}
