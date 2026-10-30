// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StaticTables.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: StaticTables
// Kernels read the lookup tables of static arrays, which the compiler emits once as
// read-only data of the target: tables of several element types and sizes, a table
// that exceeds the constant memory of CUDA, ROCm and OpenCL, a table of structures, a
// two-dimensional table, tables read in loops and in helper methods that are not
// inlined, a table that is passed to such a method, and one that is passed to the
// same method as a local array. The plain arrays need
// ArrayMode.InlineMutableStaticArrays.
// Expected output: one line per lane and kernel.

using System;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

struct Entry
{
    public int Scale;
    public byte Offset;
    public long Wide;
}

static class Kernels
{
    static readonly ImmutableArray<int> Primes = [2, 3, 5, 7, 11, 13, 17, 19];
    static readonly ImmutableArray<byte> Bytes = [250, 1, 2, 3];
    static readonly ImmutableArray<short> Shorts = [-300, 300, 7000, -7000];
    static readonly ImmutableArray<float> Floats = [0.5f, 1.5f, 2.5f, 3.5f];
    static readonly ImmutableArray<long> Longs = [1L << 40, -(1L << 41), 3, 4];
    static readonly Half[] Halves = [(Half)1.5f, (Half)2.5f, (Half)3.5f];

    static readonly Entry[] Entries =
    [
        new() { Scale = 1, Offset = 10, Wide = 1L << 40 },
        new() { Scale = 2, Offset = 20, Wide = 2L << 40 },
        new() { Scale = 3, Offset = 30, Wide = 3L << 40 },
    ];

    static readonly int[,] Grid = { { 1, 2, 3 }, { 4, 5, 6 } };

    static readonly int[] Squares = Enumerable.Range(0, 100).Select(i => i * i).ToArray();

    static readonly int[] Large = Enumerable
        .Range(0, 20000)
        .Select(i => i * 3 + 1)
        .ToArray();

    public static void LoopKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int sum = 0;
        for (int i = 0; i < Primes.Length; ++i)
            sum += Primes[i] * (index + 1);
        output[index] = sum + Primes.Length;
    }

    public static void MixedKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> output) =>
        output[index] = Bytes[index] + Shorts[index] + (long)(Floats[index] * 2) +
            Longs[index];

    public static void StructKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        var entry = Entries[index];
        output[index] = entry.Scale + entry.Offset + entry.Wide;
    }

    public static void GridKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output) =>
        output[index] = Grid[index / 3, index % 3] * 100 + Grid.GetLength(0) * 10 +
            Grid.GetLength(1) + Grid.Length * 1000;

    public static void LargeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output) =>
        output[index] = Large[index * 997 % Large.Length] + Large.Length;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Lookup(int i) => Primes[i % Primes.Length] + Squares[i];

    public static void HelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output) =>
        output[index] = Lookup(index);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Sum(int[] values, int count)
    {
        int sum = 0;
        for (int i = 0; i < count; ++i)
            sum += values[i];
        return sum;
    }

    public static void EscapeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output) =>
        output[index] = Sum(Squares, index);

    public static void SharedKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        var local = new int[8];
        for (int i = 0; i < local.Length; ++i)
            local[i] = i * index;
        output[index] = Sum(Squares, index) + Sum(local, 8);
    }

    public static void HalfKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> output) =>
        output[index] = (float)Halves[index % Halves.Length];
}

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var ints = stream.Allocate1D<int>(6);
        using var longs = stream.Allocate1D<long>(4);
        using var floats = stream.Allocate1D<float>(4);
        var intView = ints.View;
        var longView = longs.View;
        var floatView = floats.View;

        stream.Launch((Index1D)4, i => Kernels.LoopKernel(i, intView));
        stream.Synchronize();
        foreach (var v in ints.GetAsArray1D().Take(4))
            Console.WriteLine(v);

        stream.Launch((Index1D)4, i => Kernels.MixedKernel(i, longView));
        stream.Synchronize();
        foreach (var v in longs.GetAsArray1D())
            Console.WriteLine(v);

        stream.Launch((Index1D)3, i => Kernels.StructKernel(i, longView));
        stream.Synchronize();
        foreach (var v in longs.GetAsArray1D().Take(3))
            Console.WriteLine(v);

        stream.Launch((Index1D)6, i => Kernels.GridKernel(i, intView));
        stream.Synchronize();
        foreach (var v in ints.GetAsArray1D())
            Console.WriteLine(v);

        stream.Launch((Index1D)4, i => Kernels.LargeKernel(i, intView));
        stream.Synchronize();
        foreach (var v in ints.GetAsArray1D().Take(4))
            Console.WriteLine(v);

        stream.Launch((Index1D)4, i => Kernels.HelperKernel(i, intView));
        stream.Synchronize();
        foreach (var v in ints.GetAsArray1D().Take(4))
            Console.WriteLine(v);

        stream.Launch((Index1D)4, i => Kernels.EscapeKernel(i, intView));
        stream.Synchronize();
        foreach (var v in ints.GetAsArray1D().Take(4))
            Console.WriteLine(v);

        stream.Launch((Index1D)4, i => Kernels.SharedKernel(i, intView));
        stream.Synchronize();
        foreach (var v in ints.GetAsArray1D().Take(4))
            Console.WriteLine(v);

        stream.Launch((Index1D)4, i => Kernels.HalfKernel(i, floatView));
        stream.Synchronize();
        foreach (var v in floats.GetAsArray1D())
            Console.WriteLine(v);
    }
}
