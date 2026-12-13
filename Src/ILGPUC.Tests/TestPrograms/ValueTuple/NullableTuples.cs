// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NullableTuples.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: ValueTuple NullableTuples
// Kernels read and write tuples holding Nullable<T> values, such as (byte, int?),
// and structures holding them in buffers that the host wrote and reads back,
// build them as locals and read them from static readonly fields, with and
// without values. The runtime lays out a Nullable<T> as a boolean followed by the
// value at its alignment, 16 for Int128, and reorders the fields of tuples by size.
// A last kernel computes the sizes and field offsets of these types.
// Expected output: per element, the fields the kernel read, then the values the
// host reads back, then per launch index the values of the locals and of the
// static readonly fields (also of a nullable tuple), then per element the
// values of a nullable nested tuple the kernel read and the host reads back,
// then per element the Int128? values the kernel read and
// those the host reads back, then the sizes and field offsets the host and the
// kernel compute.

using System;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

struct Pair { public int A; public long B; }

struct WithNullable { public byte A; public long? B; public short C; }

struct WithWide { public byte A; public Int128? W; public short C; }

static class Kernels
{
    static readonly (byte, int?) Table = (3, 4);

    static readonly (short, long?, byte) Missing = (5, null, 6);

    static readonly int? Plain = null;

    static readonly WithNullable Holder = new WithNullable { A = 7, B = 8L << 33, C = 9 };

    static readonly (byte, Int128?) WideTable = (5, ((Int128)6 << 70) + 7);

    static readonly (byte, (int, long)?) NestedTable = (5, (6, 7L << 33));

    static readonly (int, long)? Absent = null;

    static readonly ImmutableArray<int?> Numbers = [1, null, 3];

    static readonly ImmutableArray<(byte, int?)> TupleArray =
        [(4, 5), (6, null), (7, 8)];

    static readonly ImmutableArray<WithNullable> HolderArray =
    [
        new WithNullable { A = 1, B = 2L << 33, C = 3 },
        new WithNullable { A = 4, B = null, C = 5 },
        new WithNullable { A = 6, B = 7L << 35, C = 8 },
    ];

    public static void BufferKernel(
        Index1D index,
        ArrayView<(byte, int?)> small,
        ArrayView<(short, long?)> wide,
        ArrayView<(byte, Pair?)> pairs,
        ArrayView<WithNullable> structs,
        ArrayView<long> output)
    {
        var s = small[index];
        var w = wide[index];
        var p = pairs[index];
        var h = structs[index];
        int o = index * 9;
        output[o] = s.Item1;
        output[o + 1] = s.Item2 ?? -1;
        output[o + 2] = w.Item1;
        output[o + 3] = w.Item2 ?? -2;
        output[o + 4] = p.Item1;
        output[o + 5] = p.Item2.HasValue ? p.Item2.GetValueOrDefault().B : -3;
        output[o + 6] = h.A;
        output[o + 7] = h.B ?? -4;
        output[o + 8] = h.C;

        small[index] = ((byte)(s.Item1 + 1), s.Item2.HasValue ? null : s.Item1 * 10);
        ref var r = ref wide[index];
        r.Item2 = w.Item2.HasValue ? w.Item2.GetValueOrDefault() + 1 : 1L << 40;
        pairs[index] = ((byte)(p.Item1 + 2), new Pair { A = index, B = (long)p.Item1 << 34 });
        ref var hr = ref structs[index];
        hr.B = null;
        hr.C += 100;
    }

    public static void LocalKernel(Index1D index, ArrayView<long> output)
    {
        int i = index;
        (byte, int?) a = ((byte)(i + 1), i % 2 == 0 ? i * 10 : null);
        (int?, long) b = (i > 0 ? i : null, (long)i << 33);
        (byte, Pair?) d = ((byte)i, i == 1 ? new Pair { A = 3, B = 11L << 35 } : null);
        int o = i * 10;
        output[o] = a.Item1;
        output[o + 1] = a.Item2 ?? -1;
        output[o + 2] = b.Item1 ?? -2;
        output[o + 3] = b.Item2;
        output[o + 4] = d.Item1 + (d.Item2.HasValue ? d.Item2.GetValueOrDefault().B : -4);
        output[o + 5] = Table.Item1 + Table.Item2.GetValueOrDefault() * 10;
        output[o + 6] = Missing.Item1 + (Missing.Item2 ?? -50) + Missing.Item3;
        output[o + 7] = Plain ?? -60;
        output[o + 8] = Holder.B ?? -70;
        output[o + 9] = Holder.A + Holder.C;
    }

    public static void ArrayKernel(Index1D index, ArrayView<long> output)
    {
        int i = index;
        int o = i * 8;
        output[o] = Numbers[i] ?? -1;
        output[o + 1] = TupleArray[i].Item1;
        output[o + 2] = TupleArray[i].Item2 ?? -2;
        output[o + 3] = HolderArray[i].A + HolderArray[i].C;
        output[o + 4] = HolderArray[i].B ?? -3;
        output[o + 5] = Numbers.Length + TupleArray.Length;
        output[o + 6] = NestedTable.Item1 + (NestedTable.Item2?.Item1 ?? -1);
        output[o + 7] = (Absent?.Item2 ?? -9) + i;
    }

    public static void NestedBufferKernel(
        Index1D index,
        ArrayView<(byte, (int, long)?)> nested,
        ArrayView<long> output)
    {
        var t = nested[index];
        int o = index * 3;
        output[o] = t.Item1;
        output[o + 1] = t.Item2?.Item1 ?? -1;
        output[o + 2] = t.Item2?.Item2 ?? -2;
        nested[index] = ((byte)(t.Item1 + 1), t.Item2.HasValue ? null : (index, 1L << 40));
    }

    public static void WideKernel(
        Index1D index,
        ArrayView<(byte, Int128?)> tuples,
        ArrayView<WithWide> structs,
        ArrayView<Int128> values,
        ArrayView<long> output)
    {
        var t = tuples[index];
        var h = structs[index];
        values[index * 3] = t.Item2.GetValueOrDefault();
        values[index * 3 + 1] = h.W.GetValueOrDefault();
        values[index * 3 + 2] = WideTable.Item2.GetValueOrDefault();
        int o = index * 5;
        output[o] = t.Item1;
        output[o + 1] = t.Item2.HasValue ? 1 : 0;
        output[o + 2] = h.A;
        output[o + 3] = h.W.HasValue ? 1 : 0;
        output[o + 4] = h.C + WideTable.Item1;

        tuples[index] = ((byte)(t.Item1 + 1), h.W);
        ref var hr = ref structs[index];
        hr.W = t.Item2;
        hr.C += 100;
    }

    public static void LayoutKernel(Index1D index, ArrayView<int> output)
    {
        output[0] = Interop.SizeOf<(byte, int?)>();
        output[1] = Interop.OffsetOf<(byte, int?)>("Item1");
        output[2] = Interop.OffsetOf<(byte, int?)>("Item2");
        output[3] = Interop.SizeOf<(short, long?)>();
        output[4] = Interop.OffsetOf<(short, long?)>("Item2");
        output[5] = Interop.SizeOf<(byte, Pair?)>();
        output[6] = Interop.OffsetOf<(byte, Pair?)>("Item2");
        output[7] = Interop.SizeOf<(int?, long)>();
        output[8] = Interop.OffsetOf<(int?, long)>("Item1");
        output[9] = Interop.SizeOf<WithNullable>();
        output[10] = Interop.OffsetOf<WithNullable>("B");
        output[11] = Interop.OffsetOf<WithNullable>("C");
        output[12] = Interop.SizeOf<(byte, Int128?)>();
        output[13] = Interop.OffsetOf<(byte, Int128?)>("Item2");
        output[14] = Interop.SizeOf<WithWide>();
        output[15] = Interop.OffsetOf<WithWide>("W");
        output[16] = Interop.OffsetOf<WithWide>("C");
    }
}

static class Program
{
    const int Count = 3;

    static int Offset<T, F>(ref T value, ref F field) =>
        (int)Unsafe.ByteOffset(ref Unsafe.As<T, byte>(ref value), ref Unsafe.As<F, byte>(ref field));

    static string Show<T>(T? value) where T : struct =>
        value.HasValue ? value.GetValueOrDefault().ToString() : "null";

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        var small = new (byte, int?)[Count];
        var wide = new (short, long?)[Count];
        var pairs = new (byte, Pair?)[Count];
        var structs = new WithNullable[Count];
        var wideTuples = new (byte, Int128?)[Count];
        var wideStructs = new WithWide[Count];
        var nested = new (byte, (int, long)?)[Count];
        for (int i = 0; i < Count; i++)
        {
            int b = (i + 1) * 10;
            wideTuples[i] = ((byte)(b + 1), i == 1 ? null : ((Int128)(b + 2) << 64) + b + 3);
            wideStructs[i] = new WithWide { A = (byte)(b + 4), W = i == 2 ? null : ((Int128)(b + 5) << 100) - b, C = (short)(b + 6) };
            nested[i] = ((byte)(b + 1), i == 1 ? null : (b + 2, (long)(b + 3) << 33));
            small[i] = ((byte)(b + 1), i == 1 ? null : b + 2);
            wide[i] = ((short)(b + 3), i == 0 ? null : (long)(b + 4) << 33);
            pairs[i] = ((byte)(b + 5), i == 2 ? null : new Pair { A = b + 6, B = (long)(b + 7) << 35 });
            structs[i] = new WithNullable { A = (byte)(b + 8), B = i == 1 ? null : b + 9, C = (short)(b + 10) };
        }

        using var smallBuffer = stream.Allocate1D<(byte, int?)>(Count);
        using var wideBuffer = stream.Allocate1D<(short, long?)>(Count);
        using var pairBuffer = stream.Allocate1D<(byte, Pair?)>(Count);
        using var structBuffer = stream.Allocate1D<WithNullable>(Count);
        using var bufferOutput = stream.Allocate1D<long>(Count * 9);
        using var localOutput = stream.Allocate1D<long>(Count * 10);
        using var wideTupleBuffer = stream.Allocate1D<(byte, Int128?)>(Count);
        using var wideStructBuffer = stream.Allocate1D<WithWide>(Count);
        using var wideValues = stream.Allocate1D<Int128>(Count * 3);
        using var wideOutput = stream.Allocate1D<long>(Count * 5);
        using var arrayOutput = stream.Allocate1D<long>(Count * 8);
        using var nestedBuffer = stream.Allocate1D<(byte, (int, long)?)>(Count);
        using var nestedOutput = stream.Allocate1D<long>(Count * 3);
        using var layoutOutput = stream.Allocate1D<int>(17);
        smallBuffer.View.CopyFromCPU(stream, small);
        wideBuffer.View.CopyFromCPU(stream, wide);
        pairBuffer.View.CopyFromCPU(stream, pairs);
        structBuffer.View.CopyFromCPU(stream, structs);
        wideTupleBuffer.View.CopyFromCPU(stream, wideTuples);
        wideStructBuffer.View.CopyFromCPU(stream, wideStructs);
        nestedBuffer.View.CopyFromCPU(stream, nested);

        stream.Launch((Index1D)Count, index => Kernels.BufferKernel(
            index, smallBuffer.View, wideBuffer.View, pairBuffer.View, structBuffer.View, bufferOutput.View));
        stream.Launch((Index1D)Count, index => Kernels.LocalKernel(index, localOutput.View));
        stream.Launch((Index1D)Count, index => Kernels.WideKernel(
            index, wideTupleBuffer.View, wideStructBuffer.View, wideValues.View, wideOutput.View));
        stream.Launch((Index1D)Count, index => Kernels.ArrayKernel(index, arrayOutput.View));
        stream.Launch((Index1D)Count, index => Kernels.NestedBufferKernel(
            index, nestedBuffer.View, nestedOutput.View));
        stream.Launch((Index1D)1, index => Kernels.LayoutKernel(index, layoutOutput.View));
        stream.Synchronize();

        var read = bufferOutput.GetAsArray1D();
        var locals = localOutput.GetAsArray1D();
        small = smallBuffer.GetAsArray1D();
        wide = wideBuffer.GetAsArray1D();
        pairs = pairBuffer.GetAsArray1D();
        structs = structBuffer.GetAsArray1D();
        for (int i = 0; i < Count; i++)
        {
            Console.WriteLine(string.Join(" ", read.AsSpan(i * 9, 9).ToArray()));
            Console.WriteLine(
                $"{small[i].Item1} {Show(small[i].Item2)} {wide[i].Item1} {Show(wide[i].Item2)} " +
                $"{pairs[i].Item1} {Show(pairs[i].Item2?.A)} {Show(pairs[i].Item2?.B)} " +
                $"{structs[i].A} {Show(structs[i].B)} {structs[i].C}");
        }
        for (int i = 0; i < Count; i++)
            Console.WriteLine(string.Join(" ", locals.AsSpan(i * 10, 10).ToArray()));

        var arrays = arrayOutput.GetAsArray1D();
        for (int i = 0; i < Count; i++)
            Console.WriteLine(string.Join(" ", arrays.AsSpan(i * 8, 8).ToArray()));

        var nestedRead = nestedOutput.GetAsArray1D();
        nested = nestedBuffer.GetAsArray1D();
        for (int i = 0; i < Count; i++)
        {
            Console.WriteLine(string.Join(" ", nestedRead.AsSpan(i * 3, 3).ToArray()));
            Console.WriteLine(
                $"{nested[i].Item1} {Show(nested[i].Item2?.Item1)} {Show(nested[i].Item2?.Item2)}");
        }

        var wideRead = wideOutput.GetAsArray1D();
        var wideKernelValues = wideValues.GetAsArray1D();
        wideTuples = wideTupleBuffer.GetAsArray1D();
        wideStructs = wideStructBuffer.GetAsArray1D();
        for (int i = 0; i < Count; i++)
        {
            Console.WriteLine(
                string.Join(" ", wideRead.AsSpan(i * 5, 5).ToArray()) + " " +
                string.Join(" ", wideKernelValues.AsSpan(i * 3, 3).ToArray()));
            Console.WriteLine(
                $"{wideTuples[i].Item1} {Show(wideTuples[i].Item2)} " +
                $"{wideStructs[i].A} {Show(wideStructs[i].W)} {wideStructs[i].C}");
        }

        var s = small[0];
        var w = wide[0];
        var p = pairs[0];
        var l = default((int?, long));
        var h = structs[0];
        var wt = wideTuples[0];
        var ws = wideStructs[0];
        int[] host =
        [
            Unsafe.SizeOf<(byte, int?)>(),
            Offset(ref s, ref s.Item1),
            Offset(ref s, ref s.Item2),
            Unsafe.SizeOf<(short, long?)>(),
            Offset(ref w, ref w.Item2),
            Unsafe.SizeOf<(byte, Pair?)>(),
            Offset(ref p, ref p.Item2),
            Unsafe.SizeOf<(int?, long)>(),
            Offset(ref l, ref l.Item1),
            Unsafe.SizeOf<WithNullable>(),
            Offset(ref h, ref h.B),
            Offset(ref h, ref h.C),
            Unsafe.SizeOf<(byte, Int128?)>(),
            Offset(ref wt, ref wt.Item2),
            Unsafe.SizeOf<WithWide>(),
            Offset(ref ws, ref ws.W),
            Offset(ref ws, ref ws.C),
        ];
        Console.WriteLine(string.Join(" ", host));
        Console.WriteLine(string.Join(" ", layoutOutput.GetAsArray1D()));
    }
}
