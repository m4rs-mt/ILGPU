// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ArrayNestedStructureElements.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ArrayNestedStructureElements
// Helpers that are not inlined receive local arrays of structures holding
// arrays and views and pass references to the structures nested in their
// elements to other helpers: a nested structure aligned beyond its first field
// next to an array, and a nested structure holding a view. Every thread writes
// four results.
// Expected output (per thread):
//   0: 41301 12 2000 701
//   1: 42311 12 2001 702
//   2: 43321 12 2002 703
//   3: 44331 12 2003 704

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
    static void AddX(ref Inner inner) => inner.Y += inner.X * 10;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void AddInners(Wrapper[] wrappers)
    {
        for (int k = 0; k < wrappers.Length; ++k)
            AddX(ref wrappers[k].I);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void UseViewHolder(ref ViewHolder holder, int value)
    {
        holder.View[0] = value + holder.Tag;
        holder.Count += holder.View.IntLength;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void UseOuter(Outer[] outers, int k, int value) =>
        UseViewHolder(ref outers[k].H, value);

    public static void ArrayNestedStructureElementKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int i = index.X;
        int o = i * 4;

        var wrappers = new Wrapper[2];
        wrappers[0].I.X = i;
        wrappers[0].I.Y = 1;
        wrappers[0].Values = new int[1];
        wrappers[1].I.X = i + 1;
        wrappers[1].I.Y = 3;
        wrappers[1].Values = new int[2];
        wrappers[1].Values[0] = 4;
        AddInners(wrappers);
        output[o + 0] = (int)(wrappers[0].I.Y + wrappers[1].I.Y * 100) +
            wrappers[1].Values[0] * 10000;
        output[o + 1] = wrappers[0].Values.Length * 10 + wrappers[1].Values.Length +
            wrappers[0].B;

        var outers = new Outer[2];
        outers[1].A = 7;
        outers[1].H.Tag = 2000;
        outers[1].H.View = output.BaseView.SubView(o + 2, 1);
        outers[1].H.Count = i;
        UseOuter(outers, 1, i);
        output[o + 3] = outers[1].H.Count + outers[1].A * 100 + outers[0].A * 10;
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

        using var output = stream.Allocate1D<int>(16);
        stream.Launch(
            (Index1D)4,
            index => Kernels.ArrayNestedStructureElementKernel(index, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}
