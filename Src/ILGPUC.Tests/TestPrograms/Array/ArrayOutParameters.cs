// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ArrayOutParameters.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ArrayOutParameters
// Helpers that are not inlined receive the addresses of variables holding
// arrays and views: they return arrays through out int[], update and swap
// arrays through ref int[], return views through out ArrayView<int> and return
// structures holding arrays, field by field and as a whole. They also update
// structures holding arrays and views through ref, including a structure whose
// nested structure is aligned beyond its first field. Every thread writes
// twelve results.
// Expected output (per thread):
//   0: 271 0 100 2 2065 1000 1 220 110 30907 305 2103
//   1: 472 31 101 2 2076 1001 2 221 111 31008 306 2213
//   2: 673 62 102 2 2087 1002 3 222 112 31109 307 2323
//   3: 874 93 103 2 2098 1003 4 223 113 31210 308 2433

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

struct Holder
{
    public long Tag;
    public int[] Values;
    public int Count;
}

struct ViewHolder
{
    public int Tag;
    public ArrayView<int> View;
    public int Count;
}

struct Inner
{
    public int X;
    public long Y;
}

struct Wrapper
{
    public byte B;
    public Inner I;
    public int[] Values;
    public int Count;
}

static class Kernels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void MakeOut(int value, out int[] values)
    {
        values = new int[3];
        values[0] = value;
        values[2] = value * 2;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Bump(ref int[] values, int value) => values[1] += value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Swap(ref int[] a, ref int[] b) => (a, b) = (b, a);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Slice(ArrayView<int> view, int offset, out ArrayView<int> result) =>
        result = view.SubView(offset, 2);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void MakeFields(int value, out Holder holder)
    {
        holder.Tag = 0;
        holder.Values = new int[2];
        holder.Values[0] = value;
        holder.Count = value + 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void MakeWhole(int value, out Holder holder)
    {
        var values = new int[2];
        values[1] = value;
        holder = new Holder { Tag = 3, Values = values, Count = value + 2 };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void UseHolder(ref Holder holder) =>
        holder.Count += holder.Values[0] + holder.Values.Length * 100;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void UseViewHolder(ref ViewHolder holder, int value)
    {
        holder.View[0] = value + holder.Tag;
        holder.Count += holder.View.IntLength;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void UseWrapper(ref Wrapper wrapper)
    {
        wrapper.Values[1] = wrapper.B + wrapper.I.X * 10 + (int)wrapper.I.Y * 100;
        wrapper.Count = wrapper.Values.Length;
    }

    public static void ArrayOutParameterKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int i = index.X;
        int o = i * 12;

        MakeOut(i + 1, out var a);
        a[1] = 7;
        output[o + 0] = a[0] + a[1] * 10 + a[2] * 100;

        int[] b = new int[2];
        b[0] = i;
        Bump(ref b, i * 3);
        output[o + 1] = b[0] + b[1] * 10;

        Slice(output.BaseView, o + 2, out var slice);
        slice[0] = i + 100;
        slice[1] = (int)slice.Length;

        MakeFields(i + 5, out var fields);
        output[o + 4] = fields.Values[0] + fields.Count * 10 +
            fields.Values.Length * 1000;

        ViewHolder viewHolder;
        viewHolder.Tag = 1000;
        viewHolder.View = output.BaseView.SubView(o + 5, 1);
        viewHolder.Count = i;
        UseViewHolder(ref viewHolder, i);
        output[o + 6] = viewHolder.Count;

        int[] c = new int[1];
        int[] d = new int[2];
        c[0] = i + 10;
        d[0] = i + 20;
        Swap(ref c, ref d);
        output[o + 7] = c.Length * 100 + c[0];
        output[o + 8] = d.Length * 100 + d[0];

        MakeWhole(i + 7, out var whole);
        output[o + 9] = whole.Values[1] + whole.Count * 100 + (int)whole.Tag * 10000;

        Holder holder;
        holder.Tag = 0;
        holder.Values = new int[3];
        holder.Values[0] = i;
        holder.Count = 5;
        UseHolder(ref holder);
        output[o + 10] = holder.Count;

        Wrapper wrapper;
        wrapper.B = 3;
        wrapper.I.X = i;
        wrapper.I.Y = i + 1;
        wrapper.Values = new int[2];
        wrapper.Count = 0;
        UseWrapper(ref wrapper);
        output[o + 11] = wrapper.Values[1] + wrapper.Count * 1000;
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

        using var output = stream.Allocate1D<int>(48);
        stream.Launch(
            (Index1D)4,
            index => Kernels.ArrayOutParameterKernel(index, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}
