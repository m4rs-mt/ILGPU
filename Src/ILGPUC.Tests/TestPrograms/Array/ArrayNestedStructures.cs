// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ArrayNestedStructures.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ArrayNestedStructures
// Helpers that are not inlined receive references to structures nested in
// structures holding arrays and views: a nested structure aligned beyond its
// first field next to an array, and a nested structure holding a view. Local
// arrays of these structures are accessed in the kernel and in helpers that
// are not inlined. Every thread writes eight results.
// Expected output (per thread):
//   0: 72110 309 1000 501 2000 701 614 20017
//   1: 72120 309 1001 502 2001 702 634 20027
//   2: 72130 309 1002 503 2002 703 654 20037
//   3: 72140 309 1003 504 2003 704 674 20047

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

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

struct ViewHolder
{
    public int Tag;
    public ArrayView<int> View;
    public int Count;
}

struct Outer
{
    public int A;
    public ViewHolder H;
}

static class Kernels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void UseInner(ref Inner inner) => inner.Y += inner.X * 10;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void UseViewHolder(ref ViewHolder holder, int value)
    {
        holder.View[0] = value + holder.Tag;
        holder.Count += holder.View.IntLength;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int SumWrappers(Wrapper[] wrappers)
    {
        int sum = 0;
        for (int k = 0; k < wrappers.Length; ++k)
        {
            sum += (int)(wrappers[k].I.Y + wrappers[k].I.X * 10) +
                wrappers[k].Values[0] * 100 + wrappers[k].B;
        }
        return sum;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int SumOuters(Outer[] outers)
    {
        int sum = 0;
        for (int k = 0; k < outers.Length; ++k)
            sum += (outers[k].H.Count + outers[k].H.Tag) * 10 + outers[k].A;
        return sum;
    }

    public static void ArrayNestedStructureKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int i = index.X;
        int o = i * 8;

        Wrapper wrapper;
        wrapper.B = 3;
        wrapper.I.X = i + 1;
        wrapper.I.Y = 100;
        wrapper.Values = new int[2];
        wrapper.Values[1] = 7;
        wrapper.Count = 9;
        UseInner(ref wrapper.I);
        output[o + 0] = (int)wrapper.I.Y + wrapper.Values.Length * 1000 +
            wrapper.Values[1] * 10000;
        output[o + 1] = wrapper.Count + wrapper.B * 100;

        Outer outer;
        outer.A = 5;
        outer.H.Tag = 1000;
        outer.H.View = output.BaseView.SubView(o + 2, 1);
        outer.H.Count = i;
        UseViewHolder(ref outer.H, i);
        output[o + 3] = outer.H.Count + outer.A * 100;

        var outers = new Outer[2];
        outers[1].A = 7;
        outers[1].H.Tag = 2000;
        outers[1].H.View = output.BaseView.SubView(o + 4, 1);
        outers[1].H.Count = i;
        outers[1].H.View[0] = i + outers[1].H.Tag;
        outers[1].H.Count += outers[1].H.View.IntLength;
        output[o + 5] = outers[1].H.Count + outers[1].A * 100 + outers[0].A * 10;

        var wrappers = new Wrapper[2];
        wrappers[0].I.X = i;
        wrappers[0].I.Y = 1;
        wrappers[0].Values = new int[1];
        wrappers[0].Values[0] = 2;
        wrappers[1].I.X = i + 1;
        wrappers[1].I.Y = 3;
        wrappers[1].Values = new int[1];
        wrappers[1].Values[0] = 4;
        output[o + 6] = SumWrappers(wrappers);

        output[o + 7] = SumOuters(outers);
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

        using var output = stream.Allocate1D<int>(32);
        stream.Launch(
            (Index1D)4,
            index => Kernels.ArrayNestedStructureKernel(index, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}
