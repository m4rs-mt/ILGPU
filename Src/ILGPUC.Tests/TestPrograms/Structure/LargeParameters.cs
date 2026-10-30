// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LargeParameters.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: LargeParameters
// Kernels take a struct parameter of 1 KB, 4 KB, 5 KB, 16 KB and 32 KB, which is
// filled with 0, 1, 2, ... in memory order, and write its first leaf field, a leaf
// field in the middle and its last leaf field plus the thread index, which they read
// through a reference to the parameter at the flat positions. Parameters
// above 4 KB are larger than the data that Metal can set directly in a command
// encoder.
// Expected output: one line per kernel.

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ILGPU;
using ILGPU.Runtime;

struct Longs64 { public long A, B, C, D, E, F, G, H; }
struct Longs512 { public Longs64 A, B, C, D, E, F, G, H; }
struct Longs1K { public Longs512 A, B; }
struct Longs4K { public Longs1K A, B, C, D; }
struct Longs5K { public Longs4K A; public Longs1K B; }
struct Longs16K { public Longs4K A, B, C, D; }
struct Longs32K { public Longs16K A, B; }

static class Kernels
{
    static long At<T>(ref T value, int position) where T : unmanaged =>
        Unsafe.Add(ref Unsafe.As<T, long>(ref value), position);

    public static void Kernel1K(
        Index1D index, ArrayView1D<long, Stride1D.Dense> output, Longs1K value) =>
        output[index] = At(ref value, 0) + At(ref value, 90) * 10 +
            At(ref value, 127) * 100 + index;

    public static void Kernel4K(
        Index1D index, ArrayView1D<long, Stride1D.Dense> output, Longs4K value) =>
        output[index] = At(ref value, 0) + At(ref value, 346) * 10 +
            At(ref value, 511) * 100 + index;

    public static void Kernel5K(
        Index1D index, ArrayView1D<long, Stride1D.Dense> output, Longs5K value) =>
        output[index] = At(ref value, 0) + At(ref value, 511) * 10 +
            At(ref value, 639) * 100 + index;

    public static void Kernel16K(
        Index1D index, ArrayView1D<long, Stride1D.Dense> output, Longs16K value) =>
        output[index] = At(ref value, 0) + At(ref value, 1242) * 10 +
            At(ref value, 2047) * 100 + index;

    public static void Kernel32K(
        Index1D index, ArrayView1D<long, Stride1D.Dense> output, Longs32K value) =>
        output[index] = At(ref value, 0) + At(ref value, 3290) * 10 +
            At(ref value, 4095) * 100 + index;
}

static class Program
{
    const int Count = 64;

    static T Filled<T>() where T : unmanaged
    {
        T result = default;
        var span = MemoryMarshal.Cast<T, long>(MemoryMarshal.CreateSpan(ref result, 1));
        for (int i = 0; i < span.Length; ++i)
            span[i] = i;
        return result;
    }

    static void Report(string name, long[] actual, Func<int, long> expected)
    {
        for (int i = 0; i < actual.Length; ++i)
        {
            if (actual[i] != expected(i))
            {
                Console.WriteLine(
                    $"{name} mismatch at {i}: {actual[i]} expected {expected(i)}");
                return;
            }
        }
        Console.WriteLine($"{name} ok");
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        using var buffer = stream.Allocate1D<long>(Count);

        // The flat positions of the leaf fields that the kernels read
        var v1K = Filled<Longs1K>();
        stream.Launch((Index1D)Count, index => Kernels.Kernel1K(index, buffer.View, v1K));
        stream.Synchronize();
        Report("1K", buffer.GetAsArray1D(), i => 0 + 90 * 10 + 127 * 100 + i);

        var v4K = Filled<Longs4K>();
        stream.Launch((Index1D)Count, index => Kernels.Kernel4K(index, buffer.View, v4K));
        stream.Synchronize();
        Report("4K", buffer.GetAsArray1D(), i => 0 + 346 * 10 + 511 * 100 + i);

        var v5K = Filled<Longs5K>();
        stream.Launch((Index1D)Count, index => Kernels.Kernel5K(index, buffer.View, v5K));
        stream.Synchronize();
        Report("5K", buffer.GetAsArray1D(), i => 0 + 511 * 10 + 639 * 100 + i);

        var v16K = Filled<Longs16K>();
        stream.Launch(
            (Index1D)Count,
            index => Kernels.Kernel16K(index, buffer.View, v16K));
        stream.Synchronize();
        Report("16K", buffer.GetAsArray1D(), i => 0 + 1242 * 10 + 2047 * 100 + i);

        var v32K = Filled<Longs32K>();
        stream.Launch(
            (Index1D)Count,
            index => Kernels.Kernel32K(index, buffer.View, v32K));
        stream.Synchronize();
        Report("32K", buffer.GetAsArray1D(), i => 0 + 3290 * 10 + 4095 * 100 + i);
    }
}
