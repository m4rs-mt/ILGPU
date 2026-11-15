// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InterlockedCompareExchange64.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: InterlockedCompareExchange64
// Interlocked.CompareExchange(ref location, value, comparand) of long, ulong, double,
// nint and nuint values. Element 0 of each view equals the comparand, so it is replaced
// by the value. Element 1 equals the value but not the comparand, so it is kept.
// Elements 2 and 3 receive the returned original values.
// Expected output: 8589934597 12884901891 4294967303 12884901891 11529215046068469760 12682136550675316736 10376293541461622784 12682136550675316736 5.5 3.25 7.5 3.25 5 3 7 3 2 4 6 4

using System;
using System.Threading;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void InterlockedCompareExchange64Kernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> l,
        ArrayView1D<ulong, Stride1D.Dense> u,
        ArrayView1D<double, Stride1D.Dense> d,
        ArrayView1D<nint, Stride1D.Dense> n,
        ArrayView1D<nuint, Stride1D.Dense> un)
    {
        l[2] = Interlocked.CompareExchange(ref l[0], 0x2_0000_0005L, 0x1_0000_0007L);
        l[3] = Interlocked.CompareExchange(ref l[1], 0x3_0000_0003L, 0x4_0000_0008L);

        u[2] = Interlocked.CompareExchange(
            ref u[0], 0xA000_0000_0000_0000UL, 0x9000_0000_0000_0000UL);
        u[3] = Interlocked.CompareExchange(
            ref u[1], 0xB000_0000_0000_0000UL, 0xC000_0000_0000_0000UL);

        d[2] = Interlocked.CompareExchange(ref d[0], 5.5, 7.5);
        d[3] = Interlocked.CompareExchange(ref d[1], 3.25, 8.5);

        n[2] = Interlocked.CompareExchange(ref n[0], 5, 7);
        n[3] = Interlocked.CompareExchange(ref n[1], 3, 8);

        un[2] = Interlocked.CompareExchange(ref un[0], 2, 6);
        un[3] = Interlocked.CompareExchange(ref un[1], 4, 9);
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

        using var l = stream.Allocate1D(
            new long[] { 0x1_0000_0007L, 0x3_0000_0003L, 0, 0 });
        using var u = stream.Allocate1D(
            new ulong[] { 0x9000_0000_0000_0000UL, 0xB000_0000_0000_0000UL, 0, 0 });
        using var d = stream.Allocate1D(new double[] { 7.5, 3.25, 0.0, 0.0 });
        using var n = stream.Allocate1D(new nint[] { 7, 3, 0, 0 });
        using var un = stream.Allocate1D(new nuint[] { 6, 4, 0, 0 });
        stream.Launch((Index1D)1, index => Kernels.InterlockedCompareExchange64Kernel(
            index, l.View, u.View, d.View, n.View, un.View));
        stream.Synchronize();

        foreach (var v in l.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in u.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in d.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in n.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in un.GetAsArray1D())
            Console.WriteLine(v);
    }
}
