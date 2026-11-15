// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InterlockedRead.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: InterlockedRead
// Interlocked.Read of long and ulong values, whose upper and lower 32 bits differ,
// returns them unchanged and does not modify the locations.
// Expected output: 4294967303 -8589934590 4294967303 -8589934590 18446744069414584321 4294967296 18446744069414584321 4294967296

using System;
using System.Threading;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void InterlockedReadKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> l,
        ArrayView1D<ulong, Stride1D.Dense> u)
    {
        l[index + 2] = Interlocked.Read(ref l[index]);
        u[index + 2] = Interlocked.Read(ref u[index]);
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
            new long[] { 0x1_0000_0007L, -0x1_FFFF_FFFEL, 0, 0 });
        using var u = stream.Allocate1D(
            new ulong[] { 0xFFFF_FFFF_0000_0001UL, 0x1_0000_0000UL, 0, 0 });
        stream.Launch((Index1D)2, index => Kernels.InterlockedReadKernel(
            index, l.View, u.View));
        stream.Synchronize();

        foreach (var v in l.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in u.GetAsArray1D())
            Console.WriteLine(v);
    }
}
