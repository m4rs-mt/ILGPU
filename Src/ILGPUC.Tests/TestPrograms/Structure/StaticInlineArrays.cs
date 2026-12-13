// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StaticInlineArrays.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: Structure StaticInlineArrays
// A kernel stores static readonly inline arrays, of integers, of structures
// with padding, of inline arrays and of a generic element type, and a structure
// holding them, to views, and stores the elements of a local copy of an inline
// array to a view of integers.
// Expected output: the elements of the stored values, the values .NET reads.

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

[InlineArray(4)]
struct Int4 { private int _element0; }

struct Pair { public short A; public int B; }

[InlineArray(3)]
struct Pair3 { private Pair _element0; }

[InlineArray(2)]
struct Int4x2 { private Int4 _element0; }

[InlineArray(2)]
struct Buffer2<T> { private T _element0; }

struct Holder
{
    public int Head;
    public Int4 Values;
    public Pair3 Pairs;
    public byte Tail;
}

static class Kernels
{
    static readonly Int4 Values = MakeValues(10);
    static readonly Holder Value = MakeHolder();
    static readonly Int4x2 Nested = MakeNested();
    static readonly Buffer2<Pair> Buffer = MakeBuffer();

    static Int4 MakeValues(int start)
    {
        var values = new Int4();
        for (int i = 0; i < 4; ++i)
            values[i] = start + i;
        return values;
    }

    static Holder MakeHolder()
    {
        var holder = new Holder { Head = 7, Values = MakeValues(1), Tail = 9 };
        for (int i = 0; i < 3; ++i)
            holder.Pairs[i] = new Pair { A = (short)(20 + i), B = 30 + i };
        return holder;
    }

    static Int4x2 MakeNested()
    {
        var nested = new Int4x2();
        nested[0] = MakeValues(60);
        nested[1] = MakeValues(70);
        return nested;
    }

    static Buffer2<Pair> MakeBuffer()
    {
        var buffer = new Buffer2<Pair>();
        buffer[0] = new Pair { A = 40, B = 50 };
        buffer[1] = new Pair { A = 41, B = 51 };
        return buffer;
    }

    public static void StaticKernel(
        Index1D index,
        ArrayView<Int4> values,
        ArrayView<Holder> holders,
        ArrayView<Int4x2> nested,
        ArrayView<Buffer2<Pair>> buffers,
        ArrayView<int> output)
    {
        values[0] = Values;
        holders[0] = Value;
        nested[0] = Nested;
        buffers[0] = Buffer;

        var copy = Values;
        output[0] = copy[0];
        output[1] = copy[1];
        output[2] = copy[2];
        output[3] = copy[3];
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

        using var values = stream.Allocate1D<Int4>(1);
        using var holders = stream.Allocate1D<Holder>(1);
        using var nested = stream.Allocate1D<Int4x2>(1);
        using var buffers = stream.Allocate1D<Buffer2<Pair>>(1);
        using var output = stream.Allocate1D<int>(4);
        stream.Launch(
            (Index1D)1,
            index => Kernels.StaticKernel(
                index,
                values.View,
                holders.View,
                nested.View,
                buffers.View,
                output.View));
        stream.Synchronize();

        var v = values.GetAsArray1D()[0];
        Console.WriteLine($"{v[0]} {v[1]} {v[2]} {v[3]}");
        var h = holders.GetAsArray1D()[0];
        Console.WriteLine(
            $"{h.Head} {h.Values[0]} {h.Values[1]} {h.Values[2]} {h.Values[3]} " +
            $"{h.Tail}");
        Console.WriteLine(
            $"{h.Pairs[0].A} {h.Pairs[0].B} {h.Pairs[1].A} {h.Pairs[1].B} " +
            $"{h.Pairs[2].A} {h.Pairs[2].B}");
        Console.WriteLine(string.Join(" ", output.GetAsArray1D()));
        var n = nested.GetAsArray1D()[0];
        Console.WriteLine(
            $"{n[0][0]} {n[0][1]} {n[0][2]} {n[0][3]} " +
            $"{n[1][0]} {n[1][1]} {n[1][2]} {n[1][3]}");
        var b = buffers.GetAsArray1D()[0];
        Console.WriteLine($"{b[0].A} {b[0].B} {b[1].A} {b[1].B}");
    }
}
