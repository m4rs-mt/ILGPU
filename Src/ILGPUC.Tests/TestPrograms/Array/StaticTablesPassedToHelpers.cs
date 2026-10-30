// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StaticTablesPassedToHelpers.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: StaticTablesPassedToHelpers
// Kernels pass the lookup tables of static arrays to methods that are not inlined
// and only read them: a table of 80,000 bytes, which exceeds the constant memory of
// CUDA, ROCm and OpenCL, two tables passed to the same method, and a table passed to
// a method that calls itself. The same table of 80,000 bytes is also passed by the
// address of an element, as a ref and as an in parameter. A table of 20,000 bytes of
// half values is indexed and passed to a method. The CPU, CUDA and ROCm pass the
// read-only data to the methods, with no copy per thread. The plain arrays need
// ArrayMode.InlineMutableStaticArrays.
// Expected output: one line per lane and kernel.

using System;
using System.Linq;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    static readonly int[] Large = Enumerable
        .Range(0, 20000)
        .Select(i => i * 3 + 1)
        .ToArray();
    static readonly int[] Squares = Enumerable.Range(0, 100).Select(i => i * i).ToArray();
    static readonly int[] Cubes = Enumerable
        .Range(0, 50)
        .Select(i => i * i * i)
        .ToArray();
    static readonly Half[] Halves = Enumerable
        .Range(0, 10000)
        .Select(i => (Half)(i % 100))
        .ToArray();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Read(ref int element) => element + 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int ReadIn(in int element) => element + 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static float SumHalves(Half[] values, int count)
    {
        float sum = 0;
        for (int i = 0; i < count; ++i)
            sum += (float)values[i];
        return sum;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Sum(int[] values, int count)
    {
        int sum = 0;
        for (int i = 0; i < count; ++i)
            sum += values[i];
        return sum;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int SumRecursive(int[] values, int count) =>
        count < 1 ? values[0] : values[count] + SumRecursive(values, count - 1);

    public static void LargeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output) =>
        output[index] = Sum(Large, (index + 1) * 1000);

    public static void TwoTablesKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output) =>
        output[index] = Sum(Squares, index + 3) + Sum(Cubes, index + 2);

    public static void RecursiveKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output) =>
        output[index] = SumRecursive(Squares, index + 1);

    public static void ElementKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output) =>
        output[index] = Read(ref Large[(index + 1) * 1000]) + ReadIn(in Large[index * 7]);

    public static void HalfKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> output) =>
        output[index] = (float)Halves[index * 2500 + 7] + (float)Halves[9999 - index];

    public static void HalfHelperKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> output) =>
        output[index] = SumHalves(Halves, (index + 1) * 10) +
            (float)Halves[index * 2500 + 7];
}

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var ints = stream.Allocate1D<int>(4);
        var intView = ints.View;

        stream.Launch((Index1D)4, i => Kernels.LargeKernel(i, intView));
        stream.Synchronize();
        foreach (var v in ints.GetAsArray1D())
            Console.WriteLine(v);

        stream.Launch((Index1D)4, i => Kernels.TwoTablesKernel(i, intView));
        stream.Synchronize();
        foreach (var v in ints.GetAsArray1D())
            Console.WriteLine(v);

        stream.Launch((Index1D)4, i => Kernels.RecursiveKernel(i, intView));
        stream.Synchronize();
        foreach (var v in ints.GetAsArray1D())
            Console.WriteLine(v);

        stream.Launch((Index1D)4, i => Kernels.ElementKernel(i, intView));
        stream.Synchronize();
        foreach (var v in ints.GetAsArray1D())
            Console.WriteLine(v);

        using var floats = stream.Allocate1D<float>(4);
        var floatView = floats.View;
        stream.Launch((Index1D)4, i => Kernels.HalfKernel(i, floatView));
        stream.Synchronize();
        foreach (var v in floats.GetAsArray1D())
            Console.WriteLine(v);

        stream.Launch((Index1D)4, i => Kernels.HalfHelperKernel(i, floatView));
        stream.Synchronize();
        foreach (var v in floats.GetAsArray1D())
            Console.WriteLine(v);
    }
}
