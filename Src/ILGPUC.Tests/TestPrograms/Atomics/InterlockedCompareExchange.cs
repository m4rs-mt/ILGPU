// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InterlockedCompareExchange.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: InterlockedCompareExchange
// Interlocked.CompareExchange(ref location, value, comparand) of int, uint and float
// values. Element 0 of each view equals the comparand, so it is replaced by the value.
// Element 1 equals the value but not the comparand, so it is kept. Elements 2 and 3
// receive the returned original values.
// Expected output: 5 3 7 3 2684354560 2952790016 2415919104 2952790016 5.5 3.25 7.5 3.25

using System;
using System.Threading;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void InterlockedCompareExchangeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> i,
        ArrayView1D<uint, Stride1D.Dense> u,
        ArrayView1D<float, Stride1D.Dense> f)
    {
        i[2] = Interlocked.CompareExchange(ref i[0], 5, 7);
        i[3] = Interlocked.CompareExchange(ref i[1], 3, 8);

        u[2] = Interlocked.CompareExchange(ref u[0], 0xA000_0000u, 0x9000_0000u);
        u[3] = Interlocked.CompareExchange(ref u[1], 0xB000_0000u, 0xC000_0000u);

        f[2] = Interlocked.CompareExchange(ref f[0], 5.5f, 7.5f);
        f[3] = Interlocked.CompareExchange(ref f[1], 3.25f, 8.5f);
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

        using var i = stream.Allocate1D(new int[] { 7, 3, 0, 0 });
        using var u = stream.Allocate1D(new uint[] { 0x9000_0000u, 0xB000_0000u, 0, 0 });
        using var f = stream.Allocate1D(new float[] { 7.5f, 3.25f, 0.0f, 0.0f });
        stream.Launch((Index1D)1, index => Kernels.InterlockedCompareExchangeKernel(
            index, i.View, u.View, f.View));
        stream.Synchronize();

        foreach (var v in i.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in u.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in f.GetAsArray1D())
            Console.WriteLine(v);
    }
}
