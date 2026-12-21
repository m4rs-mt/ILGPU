// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SmallParameters.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: SmallParameters
// A kernel takes a struct parameter of 1 KB, which is filled with 0, 1, 2, ... in
// memory order, and writes its first leaf field, a leaf field in the middle and its
// last leaf field plus the thread index, which it reads through a reference to the
// parameter at the flat positions. Every backend takes a parameter of this size.
// Expected output: one line per kernel.

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ILGPU;
using ILGPU.Runtime;

struct Longs64 { public long A, B, C, D, E, F, G, H; }
struct Longs512 { public Longs64 A, B, C, D, E, F, G, H; }
struct Longs1K { public Longs512 A, B; }

static class Kernels
{
    static long At<T>(ref T value, int position) where T : unmanaged =>
        Unsafe.Add(ref Unsafe.As<T, long>(ref value), position);

    public static void Kernel1K(
        Index1D index, ArrayView1D<long, Stride1D.Dense> output, Longs1K value) =>
        output[index] = At(ref value, 0) + At(ref value, 90) * 10 +
            At(ref value, 127) * 100 + index;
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
    }
}
