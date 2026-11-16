// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AtomicElementIndex32.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: AtomicElementIndex32
// Every atomic operation on int, uint and float view elements addressed by a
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
    public static void AtomicLongIndexIntKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> d,
        ArrayView1D<int, Stride1D.Dense> old,
        long n)
    {
        long i = index.X;
        int v = index.X;
        old[i] = Atomic.Add(ref d[i], v + 1);
        old[i + n] = Atomic.Add(ref d[i + n], -(v + 1));
        old[i + 2 * n] = Atomic.Min(ref d[i + 2 * n], 2 * v - 5);
        old[i + 3 * n] = Atomic.Max(ref d[i + 3 * n], 2 * v - 5);
        old[i + 4 * n] = Atomic.And(ref d[i + 4 * n], ~(1 << index.X));
        old[i + 5 * n] = Atomic.Or(ref d[i + 5 * n], v);
        old[i + 6 * n] = Atomic.Xor(ref d[i + 6 * n], v);
        old[i + 7 * n] = Atomic.Exchange(ref d[i + 7 * n], 7 * v);
        old[i + 8 * n] = Atomic.CompareExchange(ref d[i + 8 * n], v, 1000 + v);
        Atomic.Add(ref d[9 * n], 1);
    }

    public static void AtomicIntIndexIntKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> d,
        ArrayView1D<int, Stride1D.Dense> old,
        int n)
    {
        int i = index.X;
        int v = index.X;
        old[i] = Atomic.Add(ref d[i], v + 1);
        old[i + n] = Atomic.Add(ref d[i + n], -(v + 1));
        old[i + 2 * n] = Atomic.Min(ref d[i + 2 * n], 2 * v - 5);
        old[i + 3 * n] = Atomic.Max(ref d[i + 3 * n], 2 * v - 5);
        old[i + 4 * n] = Atomic.And(ref d[i + 4 * n], ~(1 << index.X));
        old[i + 5 * n] = Atomic.Or(ref d[i + 5 * n], v);
        old[i + 6 * n] = Atomic.Xor(ref d[i + 6 * n], v);
        old[i + 7 * n] = Atomic.Exchange(ref d[i + 7 * n], 7 * v);
        old[i + 8 * n] = Atomic.CompareExchange(ref d[i + 8 * n], v, 1000 + v);
        Atomic.Add(ref d[9 * n], 1);
    }

    public static void AtomicLongIndexUIntKernel(
        Index1D index,
        ArrayView1D<uint, Stride1D.Dense> d,
        ArrayView1D<uint, Stride1D.Dense> old,
        long n)
    {
        long i = index.X;
        uint v = (uint)index.X;
        old[i] = Atomic.Add(ref d[i], v + 1u);
        old[i + n] = Atomic.Add(ref d[i + n], 0u - (v + 1u));
        old[i + 2 * n] = Atomic.Min(ref d[i + 2 * n], 0x80000000u + v);
        old[i + 3 * n] = Atomic.Max(ref d[i + 3 * n], 0x80000000u + v);
        old[i + 4 * n] = Atomic.And(ref d[i + 4 * n], ~(1u << index.X));
        old[i + 5 * n] = Atomic.Or(ref d[i + 5 * n], v);
        old[i + 6 * n] = Atomic.Xor(ref d[i + 6 * n], v);
        old[i + 7 * n] = Atomic.Exchange(ref d[i + 7 * n], 7u * v);
        old[i + 8 * n] = Atomic.CompareExchange(ref d[i + 8 * n], v, 1000u + v);
        Atomic.Add(ref d[9 * n], 1u);
    }

    public static void AtomicIntIndexUIntKernel(
        Index1D index,
        ArrayView1D<uint, Stride1D.Dense> d,
        ArrayView1D<uint, Stride1D.Dense> old,
        int n)
    {
        int i = index.X;
        uint v = (uint)index.X;
        old[i] = Atomic.Add(ref d[i], v + 1u);
        old[i + n] = Atomic.Add(ref d[i + n], 0u - (v + 1u));
        old[i + 2 * n] = Atomic.Min(ref d[i + 2 * n], 0x80000000u + v);
        old[i + 3 * n] = Atomic.Max(ref d[i + 3 * n], 0x80000000u + v);
        old[i + 4 * n] = Atomic.And(ref d[i + 4 * n], ~(1u << index.X));
        old[i + 5 * n] = Atomic.Or(ref d[i + 5 * n], v);
        old[i + 6 * n] = Atomic.Xor(ref d[i + 6 * n], v);
        old[i + 7 * n] = Atomic.Exchange(ref d[i + 7 * n], 7u * v);
        old[i + 8 * n] = Atomic.CompareExchange(ref d[i + 8 * n], v, 1000u + v);
        Atomic.Add(ref d[9 * n], 1u);
    }

    public static void AtomicLongIndexFloatKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> d,
        ArrayView1D<float, Stride1D.Dense> old,
        long n)
    {
        long i = index.X;
        float v = index.X;
        old[i] = Atomic.Add(ref d[i], 0.5f * (v + 1));
        old[i + n] = Atomic.Add(ref d[i + n], -0.5f * (v + 1));
        old[i + 2 * n] = Atomic.Min(ref d[i + 2 * n], 1.5f * v - 2.5f);
        old[i + 3 * n] = Atomic.Max(ref d[i + 3 * n], 1.5f * v - 2.5f);
        old[i + 4 * n] = Atomic.Exchange(ref d[i + 4 * n], 0.5f * v);
        old[i + 5 * n] = Atomic.CompareExchange(ref d[i + 5 * n], v, 1000.5f + v);
        Atomic.Add(ref d[6 * n], 0.5f);
    }

    public static void AtomicIntIndexFloatKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> d,
        ArrayView1D<float, Stride1D.Dense> old,
        int n)
    {
        int i = index.X;
        float v = index.X;
        old[i] = Atomic.Add(ref d[i], 0.5f * (v + 1));
        old[i + n] = Atomic.Add(ref d[i + n], -0.5f * (v + 1));
        old[i + 2 * n] = Atomic.Min(ref d[i + 2 * n], 1.5f * v - 2.5f);
        old[i + 3 * n] = Atomic.Max(ref d[i + 3 * n], 1.5f * v - 2.5f);
        old[i + 4 * n] = Atomic.Exchange(ref d[i + 4 * n], 0.5f * v);
        old[i + 5 * n] = Atomic.CompareExchange(ref d[i + 5 * n], v, 1000.5f + v);
        Atomic.Add(ref d[6 * n], 0.5f);
    }
}

static class Program
{
    const int N = 5;

    static readonly string[] IntOps =
        ["Add", "Sub", "Min", "Max", "And", "Or", "Xor", "Exchange", "CompareExchange"];

    static readonly string[] FloatOps =
        ["Add", "Sub", "Min", "Max", "Exchange", "CompareExchange"];

    static readonly int[] IntInit =
    [
        0, 10, 20, 30, 40,
        10, 20, 30, 40, 50,
        0, 0, 0, 0, 0,
        0, 0, 0, 0, 0,
        15, 15, 15, 15, 15,
        16, 16, 16, 16, 16,
        6, 6, 6, 6, 6,
        100, 101, 102, 103, 104,
        0, 50, 2, 50, 4,
        0,
    ];

    static readonly uint[] UIntInit =
    [
        0u, 10u, 20u, 30u, 40u,
        10u, 20u, 30u, 40u, 50u,
        0x80000002u, 0x80000002u, 0x80000002u, 0x80000002u, 0x80000002u,
        0x80000002u, 0x80000002u, 0x80000002u, 0x80000002u, 0x80000002u,
        15u, 15u, 15u, 15u, 15u,
        16u, 16u, 16u, 16u, 16u,
        6u, 6u, 6u, 6u, 6u,
        100u, 101u, 102u, 103u, 104u,
        0u, 50u, 2u, 50u, 4u,
        0u,
    ];

    static readonly float[] FloatInit =
    [
        0.0f, 0.25f, 0.5f, 0.75f, 1.0f,
        10.0f, 10.25f, 10.5f, 10.75f, 11.0f,
        0.0f, 0.0f, 0.0f, 0.0f, 0.0f,
        0.0f, 0.0f, 0.0f, 0.0f, 0.0f,
        100.0f, 101.0f, 102.0f, 103.0f, 104.0f,
        0.0f, 50.0f, 2.0f, 50.0f, 4.0f,
        0.0f,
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

        using (var d = stream.Allocate1D(IntInit))
        using (var old = stream.Allocate1D(new int[IntInit.Length - 1]))
        {
            stream.Launch(
                (Index1D)N,
                index => Kernels.AtomicLongIndexIntKernel(
                    index, d.View, old.View, (long)N));
            stream.Synchronize();
            Print("int long", IntOps, d.GetAsArray1D(), old.GetAsArray1D());
        }
        using (var d = stream.Allocate1D(IntInit))
        using (var old = stream.Allocate1D(new int[IntInit.Length - 1]))
        {
            stream.Launch(
                (Index1D)N,
                index => Kernels.AtomicIntIndexIntKernel(index, d.View, old.View, N));
            stream.Synchronize();
            Print("int int", IntOps, d.GetAsArray1D(), old.GetAsArray1D());
        }
        using (var d = stream.Allocate1D(UIntInit))
        using (var old = stream.Allocate1D(new uint[UIntInit.Length - 1]))
        {
            stream.Launch(
                (Index1D)N,
                index => Kernels.AtomicLongIndexUIntKernel(
                    index, d.View, old.View, (long)N));
            stream.Synchronize();
            Print("uint long", IntOps, d.GetAsArray1D(), old.GetAsArray1D());
        }
        using (var d = stream.Allocate1D(UIntInit))
        using (var old = stream.Allocate1D(new uint[UIntInit.Length - 1]))
        {
            stream.Launch(
                (Index1D)N,
                index => Kernels.AtomicIntIndexUIntKernel(index, d.View, old.View, N));
            stream.Synchronize();
            Print("uint int", IntOps, d.GetAsArray1D(), old.GetAsArray1D());
        }
        using (var d = stream.Allocate1D(FloatInit))
        using (var old = stream.Allocate1D(new float[FloatInit.Length - 1]))
        {
            stream.Launch(
                (Index1D)N,
                index => Kernels.AtomicLongIndexFloatKernel(
                    index, d.View, old.View, (long)N));
            stream.Synchronize();
            Print("float long", FloatOps, d.GetAsArray1D(), old.GetAsArray1D());
        }
        using (var d = stream.Allocate1D(FloatInit))
        using (var old = stream.Allocate1D(new float[FloatInit.Length - 1]))
        {
            stream.Launch(
                (Index1D)N,
                index => Kernels.AtomicIntIndexFloatKernel(index, d.View, old.View, N));
            stream.Synchronize();
            Print("float int", FloatOps, d.GetAsArray1D(), old.GetAsArray1D());
        }
    }
}
