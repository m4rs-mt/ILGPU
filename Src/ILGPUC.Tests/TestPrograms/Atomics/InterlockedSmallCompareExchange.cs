// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InterlockedSmallCompareExchange.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: InterlockedSmallCompareExchange
// Interlocked.CompareExchange(ref location, value, comparand) and
// Interlocked.Exchange(ref location, value) of byte, sbyte, short and ushort values at
// the positions of their 32-bit words that the kernel names (byte: all four, sbyte:
// 0, 2 and 3, short and ushort: both halves). Locations that equal the comparand are
// replaced, locations that equal only the value are kept, and the neighbors in the
// same word keep their values. The views are printed after the returned values.
// Expected output: see InterlockedSmallCompareExchange_ProducesCorrectOutput

using System;
using System.Threading;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void InterlockedSmallCompareExchangeKernel(
        Index1D index,
        ArrayView1D<byte, Stride1D.Dense> b,
        ArrayView1D<sbyte, Stride1D.Dense> s,
        ArrayView1D<short, Stride1D.Dense> h,
        ArrayView1D<ushort, Stride1D.Dense> u,
        ArrayView1D<int, Stride1D.Dense> r)
    {
        // b = { 1, 2, 3, 4, 5, 6, 7, 8 }
        r[0] = Interlocked.CompareExchange(ref b[0], (byte)10, (byte)1);
        r[1] = Interlocked.CompareExchange(ref b[1], (byte)20, (byte)2);
        r[2] = Interlocked.CompareExchange(ref b[2], (byte)30, (byte)9);
        r[3] = Interlocked.CompareExchange(ref b[3], (byte)0xFF, (byte)4);
        r[4] = Interlocked.Exchange(ref b[4], (byte)0x80);
        r[5] = Interlocked.CompareExchange(ref b[5], (byte)6, (byte)7);
        r[6] = Interlocked.Exchange(ref b[7], (byte)0xFE);

        // s = { -1, 2, -128, 4 }
        r[7] = Interlocked.CompareExchange(ref s[0], (sbyte)5, (sbyte)-1);
        r[8] = Interlocked.CompareExchange(ref s[2], (sbyte)1, (sbyte)127);
        r[9] = Interlocked.Exchange(ref s[3], (sbyte)-7);

        // h = { -1, 1000, -32768, 7 }
        r[10] = Interlocked.CompareExchange(ref h[1], (short)-5, (short)1000);
        r[11] = Interlocked.CompareExchange(ref h[0], (short)3, (short)1);
        r[12] = Interlocked.Exchange(ref h[2], (short)12345);
        r[13] = Interlocked.CompareExchange(ref h[3], (short)7, (short)9);

        // u = { 65535, 2, 40000, 4 }
        r[14] = Interlocked.CompareExchange(ref u[0], (ushort)1, (ushort)65535);
        r[15] = Interlocked.CompareExchange(ref u[2], (ushort)5, (ushort)39999);
        r[16] = Interlocked.Exchange(ref u[3], (ushort)60000);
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

        using var b = stream.Allocate1D(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        using var s = stream.Allocate1D(new sbyte[] { -1, 2, -128, 4 });
        using var h = stream.Allocate1D(new short[] { -1, 1000, -32768, 7 });
        using var u = stream.Allocate1D(new ushort[] { 65535, 2, 40000, 4 });
        using var r = stream.Allocate1D<int>(17);
        r.MemSetToZero();
        stream.Launch((Index1D)1, index => Kernels.InterlockedSmallCompareExchangeKernel(
            index, b.View, s.View, h.View, u.View, r.View));
        stream.Synchronize();

        foreach (var v in r.GetAsArray1D())
            Console.WriteLine(v);
        Console.WriteLine(string.Join(" ", b.GetAsArray1D()));
        Console.WriteLine(string.Join(" ", s.GetAsArray1D()));
        Console.WriteLine(string.Join(" ", h.GetAsArray1D()));
        Console.WriteLine(string.Join(" ", u.GetAsArray1D()));
    }
}
