// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AtomicElementIndex64.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: AtomicElementIndex64
// Every atomic operation on long, ulong and double view elements addressed by a
// 64-bit (long) and by a 32-bit (int) element index. Atomic.Sub does not exist;
// subtraction is the addition of the negated value. Each of 5 threads applies
// one operation of each kind to its own element (lane-varying index) and stores
// the value returned; all threads add to one element at a uniform index.

using System;
using System.Globalization;
using System.Text;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void AtomicLongIndexLongKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> d,
        ArrayView1D<long, Stride1D.Dense> old,
        long n)
    {
        long i = index.X;
        long v = (long)index.X;
        old[i] = Atomic.Add(ref d[i], v + 1L);
        old[i + n] = Atomic.Add(ref d[i + n], -(v + 1L));
        old[i + 2 * n] = Atomic.Min(ref d[i + 2 * n], 2 * v - 5);
        old[i + 3 * n] = Atomic.Max(ref d[i + 3 * n], 2 * v - 5);
        old[i + 4 * n] = Atomic.And(ref d[i + 4 * n], ~(1L << index.X));
        old[i + 5 * n] = Atomic.Or(ref d[i + 5 * n], v);
        old[i + 6 * n] = Atomic.Xor(ref d[i + 6 * n], v);
        old[i + 7 * n] = Atomic.Exchange(ref d[i + 7 * n], 7L * v);
        old[i + 8 * n] = Atomic.CompareExchange(ref d[i + 8 * n], v, 1000L + v);
        Atomic.Add(ref d[9 * n], 1L);
    }

    public static void AtomicIntIndexLongKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> d,
        ArrayView1D<long, Stride1D.Dense> old,
        int n)
    {
        int i = index.X;
        long v = (long)index.X;
        old[i] = Atomic.Add(ref d[i], v + 1L);
        old[i + n] = Atomic.Add(ref d[i + n], -(v + 1L));
        old[i + 2 * n] = Atomic.Min(ref d[i + 2 * n], 2 * v - 5);
        old[i + 3 * n] = Atomic.Max(ref d[i + 3 * n], 2 * v - 5);
        old[i + 4 * n] = Atomic.And(ref d[i + 4 * n], ~(1L << index.X));
        old[i + 5 * n] = Atomic.Or(ref d[i + 5 * n], v);
        old[i + 6 * n] = Atomic.Xor(ref d[i + 6 * n], v);
        old[i + 7 * n] = Atomic.Exchange(ref d[i + 7 * n], 7L * v);
        old[i + 8 * n] = Atomic.CompareExchange(ref d[i + 8 * n], v, 1000L + v);
        Atomic.Add(ref d[9 * n], 1L);
    }

    public static void AtomicLongIndexULongKernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> d,
        ArrayView1D<ulong, Stride1D.Dense> old,
        long n)
    {
        long i = index.X;
        ulong v = (ulong)index.X;
        old[i] = Atomic.Add(ref d[i], v + 1UL);
        old[i + n] = Atomic.Add(ref d[i + n], 0UL - (v + 1UL));
        old[i + 2 * n] = Atomic.Min(ref d[i + 2 * n], 0x8000000000000000UL + v);
        old[i + 3 * n] = Atomic.Max(ref d[i + 3 * n], 0x8000000000000000UL + v);
        old[i + 4 * n] = Atomic.And(ref d[i + 4 * n], ~(1UL << index.X));
        old[i + 5 * n] = Atomic.Or(ref d[i + 5 * n], v);
        old[i + 6 * n] = Atomic.Xor(ref d[i + 6 * n], v);
        old[i + 7 * n] = Atomic.Exchange(ref d[i + 7 * n], 7UL * v);
        old[i + 8 * n] = Atomic.CompareExchange(ref d[i + 8 * n], v, 1000UL + v);
        Atomic.Add(ref d[9 * n], 1UL);
    }

    public static void AtomicIntIndexULongKernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> d,
        ArrayView1D<ulong, Stride1D.Dense> old,
        int n)
    {
        int i = index.X;
        ulong v = (ulong)index.X;
        old[i] = Atomic.Add(ref d[i], v + 1UL);
        old[i + n] = Atomic.Add(ref d[i + n], 0UL - (v + 1UL));
        old[i + 2 * n] = Atomic.Min(ref d[i + 2 * n], 0x8000000000000000UL + v);
        old[i + 3 * n] = Atomic.Max(ref d[i + 3 * n], 0x8000000000000000UL + v);
        old[i + 4 * n] = Atomic.And(ref d[i + 4 * n], ~(1UL << index.X));
        old[i + 5 * n] = Atomic.Or(ref d[i + 5 * n], v);
        old[i + 6 * n] = Atomic.Xor(ref d[i + 6 * n], v);
        old[i + 7 * n] = Atomic.Exchange(ref d[i + 7 * n], 7UL * v);
        old[i + 8 * n] = Atomic.CompareExchange(ref d[i + 8 * n], v, 1000UL + v);
        Atomic.Add(ref d[9 * n], 1UL);
    }

    public static void AtomicLongIndexDoubleKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> d,
        ArrayView1D<double, Stride1D.Dense> old,
        long n)
    {
        long i = index.X;
        double v = index.X;
        old[i] = Atomic.Add(ref d[i], 0.5 * (v + 1));
        old[i + n] = Atomic.Add(ref d[i + n], -0.5 * (v + 1));
        old[i + 2 * n] = Atomic.Min(ref d[i + 2 * n], 1.5 * v - 2.5);
        old[i + 3 * n] = Atomic.Max(ref d[i + 3 * n], 1.5 * v - 2.5);
        old[i + 4 * n] = Atomic.Exchange(ref d[i + 4 * n], 0.5 * v);
        old[i + 5 * n] = Atomic.CompareExchange(ref d[i + 5 * n], v, 1000.5 + v);
        Atomic.Add(ref d[6 * n], 0.5);
    }

    public static void AtomicIntIndexDoubleKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> d,
        ArrayView1D<double, Stride1D.Dense> old,
        int n)
    {
        int i = index.X;
        double v = index.X;
        old[i] = Atomic.Add(ref d[i], 0.5 * (v + 1));
        old[i + n] = Atomic.Add(ref d[i + n], -0.5 * (v + 1));
        old[i + 2 * n] = Atomic.Min(ref d[i + 2 * n], 1.5 * v - 2.5);
        old[i + 3 * n] = Atomic.Max(ref d[i + 3 * n], 1.5 * v - 2.5);
        old[i + 4 * n] = Atomic.Exchange(ref d[i + 4 * n], 0.5 * v);
        old[i + 5 * n] = Atomic.CompareExchange(ref d[i + 5 * n], v, 1000.5 + v);
        Atomic.Add(ref d[6 * n], 0.5);
    }
}

static class Program
{
    const int N = 5;

    static readonly string[] IntOps =
        ["Add", "Sub", "Min", "Max", "And", "Or", "Xor", "Exchange", "CompareExchange"];

    static readonly string[] FloatOps =
        ["Add", "Sub", "Min", "Max", "Exchange", "CompareExchange"];

    static readonly long[] LongInit =
    [
        0L, 10L, 20L, 30L, 40L,
        10L, 20L, 30L, 40L, 50L,
        0L, 0L, 0L, 0L, 0L,
        0L, 0L, 0L, 0L, 0L,
        15L, 15L, 15L, 15L, 15L,
        16L, 16L, 16L, 16L, 16L,
        6L, 6L, 6L, 6L, 6L,
        100L, 101L, 102L, 103L, 104L,
        0L, 50L, 2L, 50L, 4L,
        0L,
    ];

    static readonly ulong[] ULongInit =
    [
        0UL, 10UL, 20UL, 30UL, 40UL,
        10UL, 20UL, 30UL, 40UL, 50UL,
        0x8000000000000002UL, 0x8000000000000002UL, 0x8000000000000002UL,
        0x8000000000000002UL, 0x8000000000000002UL,
        0x8000000000000002UL, 0x8000000000000002UL, 0x8000000000000002UL,
        0x8000000000000002UL, 0x8000000000000002UL,
        15UL, 15UL, 15UL, 15UL, 15UL,
        16UL, 16UL, 16UL, 16UL, 16UL,
        6UL, 6UL, 6UL, 6UL, 6UL,
        100UL, 101UL, 102UL, 103UL, 104UL,
        0UL, 50UL, 2UL, 50UL, 4UL,
        0UL,
    ];

    static readonly double[] DoubleInit =
    [
        0.0, 0.25, 0.5, 0.75, 1.0,
        10.0, 10.25, 10.5, 10.75, 11.0,
        0.0, 0.0, 0.0, 0.0, 0.0,
        0.0, 0.0, 0.0, 0.0, 0.0,
        100.0, 101.0, 102.0, 103.0, 104.0,
        0.0, 50.0, 2.0, 50.0, 4.0,
        0.0,
    ];

    static void Print<T>(string label, string[] ops, T[] d, T[] old)
        where T : IFormattable
    {
        for (int r = 0; r < ops.Length; ++r)
        {
            Console.WriteLine(Row($"{label} {ops[r]}:", d, r));
            Console.WriteLine(Row($"{label} {ops[r]} old:", old, r));
        }
        Console.WriteLine(
            $"{label} uniform: " +
            d[ops.Length * N].ToString(null, CultureInfo.InvariantCulture));
    }

    static string Row<T>(string label, T[] values, int row)
        where T : IFormattable
    {
        var line = new StringBuilder(label);
        for (int i = 0; i < N; ++i)
        {
            line.Append(' ');
            line.Append(values[row * N + i].ToString(null, CultureInfo.InvariantCulture));
        }
        return line.ToString();
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using (var d = stream.Allocate1D(LongInit))
        using (var old = stream.Allocate1D(new long[LongInit.Length - 1]))
        {
            stream.Launch(
                (Index1D)N,
                index => Kernels.AtomicLongIndexLongKernel(
                    index, d.View, old.View, (long)N));
            stream.Synchronize();
            Print("long long", IntOps, d.GetAsArray1D(), old.GetAsArray1D());
        }
        using (var d = stream.Allocate1D(LongInit))
        using (var old = stream.Allocate1D(new long[LongInit.Length - 1]))
        {
            stream.Launch(
                (Index1D)N,
                index => Kernels.AtomicIntIndexLongKernel(index, d.View, old.View, N));
            stream.Synchronize();
            Print("long int", IntOps, d.GetAsArray1D(), old.GetAsArray1D());
        }
        using (var d = stream.Allocate1D(ULongInit))
        using (var old = stream.Allocate1D(new ulong[ULongInit.Length - 1]))
        {
            stream.Launch(
                (Index1D)N,
                index => Kernels.AtomicLongIndexULongKernel(
                    index, d.View, old.View, (long)N));
            stream.Synchronize();
            Print("ulong long", IntOps, d.GetAsArray1D(), old.GetAsArray1D());
        }
        using (var d = stream.Allocate1D(ULongInit))
        using (var old = stream.Allocate1D(new ulong[ULongInit.Length - 1]))
        {
            stream.Launch(
                (Index1D)N,
                index => Kernels.AtomicIntIndexULongKernel(index, d.View, old.View, N));
            stream.Synchronize();
            Print("ulong int", IntOps, d.GetAsArray1D(), old.GetAsArray1D());
        }
        using (var d = stream.Allocate1D(DoubleInit))
        using (var old = stream.Allocate1D(new double[DoubleInit.Length - 1]))
        {
            stream.Launch(
                (Index1D)N,
                index => Kernels.AtomicLongIndexDoubleKernel(
                    index, d.View, old.View, (long)N));
            stream.Synchronize();
            Print("double long", FloatOps, d.GetAsArray1D(), old.GetAsArray1D());
        }
        using (var d = stream.Allocate1D(DoubleInit))
        using (var old = stream.Allocate1D(new double[DoubleInit.Length - 1]))
        {
            stream.Launch(
                (Index1D)N,
                index => Kernels.AtomicIntIndexDoubleKernel(index, d.View, old.View, N));
            stream.Synchronize();
            Print("double int", FloatOps, d.GetAsArray1D(), old.GetAsArray1D());
        }
    }
}
