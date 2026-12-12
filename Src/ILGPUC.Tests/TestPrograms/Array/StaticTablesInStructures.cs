// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StaticTablesInStructures.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: StaticTablesInStructures
// Kernels hold a lookup table of a static array and the output view in one structure
// or tuple and only write the output view: a decoder structure that is used in a
// loop, a select of two structures, a tuple in a loop, structures that are passed by
// value and by reference to methods that are not inlined, a method that returns such
// a structure, a structure whose integer field is copied by a method, a structure
// whose integer field a method that also takes a local advances, and a lambda that
// captures a table and the output view. No kernel
// stores to a table. The plain arrays need ArrayMode.InlineMutableStaticArrays.
// Expected output: one line per output element and kernel (12 for the decoder, the
// first 4 for the others).

using System;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

struct Decoder
{
    public ImmutableArray<int> Lut;
    public ArrayView1D<int, Stride1D.Dense> Dst;
    public int Pos;

    public void Emit(int value)
    {
        Dst[Pos] = value;
        Pos++;
    }
}

struct Pair
{
    public ImmutableArray<int> Lut;
    public ArrayView1D<int, Stride1D.Dense> Dst;
}

struct Ctx
{
    public int[] Lut;
    public ArrayView1D<int, Stride1D.Dense> Out;
}

struct Counted
{
    public ImmutableArray<int> Lut;
    public int Count;
}

struct LutS
{
    public int[] Data;
    public int Shift;
}

struct TargetS
{
    public ArrayView1D<int, Stride1D.Dense> Out;
    public int Shift;
}

static class Kernels
{
    static readonly ImmutableArray<int> Codes = ImmutableArray.Create(10, 20, 30);
    static readonly ImmutableArray<int> Codes2 = ImmutableArray.Create(40, 50, 60);
    static readonly int[] Plain = [10, 20, 30];

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Inc(ref int value) => value++;

    static void Repeat(int count, Action<int> body)
    {
        for (int i = 0; i < count; ++i)
            body(i);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RunByValue(Ctx ctx, int i) => ctx.Out[i] = ctx.Lut[i % 3] * 2;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RunByRef(ref Ctx ctx, int i) =>
        ctx.Out[i] = ctx.Lut[(i + 1) % 3] + i;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Ctx MakeCtx(ArrayView1D<int, Stride1D.Dense> output) =>
        new Ctx { Lut = Plain, Out = output };

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Apply(ref TargetS target, LutS lut, int i)
    {
        target.Shift = lut.Shift;
        target.Out[i] = lut.Data[i % 3] >> target.Shift;
    }

    public static void DecoderKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        var decoder = new Decoder { Lut = Codes, Dst = output, Pos = index * 3 };
        for (int k = 0; k < 3; ++k)
            decoder.Emit(decoder.Lut[k]);
    }

    public static void SelectKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        var pair = index % 2 == 0
            ? new Pair { Lut = Codes, Dst = output }
            : new Pair { Lut = Codes2, Dst = output };
        pair.Dst[index] = pair.Lut[1] + index;
    }

    public static void TupleKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        var tuple = (Lut: Codes, Dst: output, Pos: index.X);
        int sum = 0;
        for (int k = 0; k < 3; ++k)
            sum += tuple.Lut[k] * (k + 1);
        tuple.Dst[tuple.Pos] = sum + tuple.Pos;
    }

    public static void ByValueKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output) =>
        RunByValue(new Ctx { Lut = Plain, Out = output }, index);

    public static void ByRefKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        var ctx = new Ctx { Lut = Plain, Out = output };
        RunByRef(ref ctx, index);
    }

    public static void FactoryKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        var ctx = MakeCtx(output);
        ctx.Out[index] = ctx.Lut[index % 3] + 100;
    }

    public static void IntFieldKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        var target = new TargetS { Out = output };
        Apply(ref target, new LutS { Data = Plain, Shift = 1 }, index);
    }

    public static void MergedRefKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        var counted = new Counted { Lut = Codes, Count = index };
        int local = 1;
        Inc(ref counted.Count);
        Inc(ref local);
        output[index] = counted.Count + local + counted.Lut[index % 3];
    }

    public static void ClosureKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        var lut = Codes;
        Repeat(3, k => output[index] = lut[k] + index);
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

        using var ints = stream.Allocate1D<int>(12);
        var intView = ints.View;

        stream.Launch((Index1D)4, i => Kernels.DecoderKernel(i, intView));
        stream.Synchronize();
        foreach (var v in ints.GetAsArray1D())
            Console.WriteLine(v);

        stream.Launch((Index1D)4, i => Kernels.SelectKernel(i, intView));
        stream.Synchronize();
        var selectKernel = ints.GetAsArray1D();
        for (int i = 0; i < 4; ++i)
            Console.WriteLine(selectKernel[i]);

        stream.Launch((Index1D)4, i => Kernels.TupleKernel(i, intView));
        stream.Synchronize();
        var tupleKernel = ints.GetAsArray1D();
        for (int i = 0; i < 4; ++i)
            Console.WriteLine(tupleKernel[i]);

        stream.Launch((Index1D)4, i => Kernels.ByValueKernel(i, intView));
        stream.Synchronize();
        var byValueKernel = ints.GetAsArray1D();
        for (int i = 0; i < 4; ++i)
            Console.WriteLine(byValueKernel[i]);

        stream.Launch((Index1D)4, i => Kernels.ByRefKernel(i, intView));
        stream.Synchronize();
        var byRefKernel = ints.GetAsArray1D();
        for (int i = 0; i < 4; ++i)
            Console.WriteLine(byRefKernel[i]);

        stream.Launch((Index1D)4, i => Kernels.FactoryKernel(i, intView));
        stream.Synchronize();
        var factoryKernel = ints.GetAsArray1D();
        for (int i = 0; i < 4; ++i)
            Console.WriteLine(factoryKernel[i]);

        stream.Launch((Index1D)4, i => Kernels.IntFieldKernel(i, intView));
        stream.Synchronize();
        var intFieldKernel = ints.GetAsArray1D();
        for (int i = 0; i < 4; ++i)
            Console.WriteLine(intFieldKernel[i]);

        stream.Launch((Index1D)4, i => Kernels.MergedRefKernel(i, intView));
        stream.Synchronize();
        var mergedRefKernel = ints.GetAsArray1D();
        for (int i = 0; i < 4; ++i)
            Console.WriteLine(mergedRefKernel[i]);

        stream.Launch((Index1D)4, i => Kernels.ClosureKernel(i, intView));
        stream.Synchronize();
        var closureKernel = ints.GetAsArray1D();
        for (int i = 0; i < 4; ++i)
            Console.WriteLine(closureKernel[i]);
    }
}
