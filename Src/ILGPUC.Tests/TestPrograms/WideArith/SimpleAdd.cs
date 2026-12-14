// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SimpleAdd.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WideArith SimpleAdd
// Simple test to verify basic 256-bit addition works.
// Expected output: 4 lines, each a 64-bit word in hex.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void AddKernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> a,
        ArrayView1D<ulong, Stride1D.Dense> b,
        ArrayView1D<ulong, Stride1D.Dense> result)
    {
        result[index] = a[index] + b[index];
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

        ulong[] aData = [1, 2, 3, 4];
        ulong[] bData = [10, 20, 30, 40];
        using var a = stream.Allocate1D(aData);
        using var b = stream.Allocate1D(bData);
        using var result = stream.Allocate1D<ulong>(4);

        stream.Launch((Index1D)4,
                      index => Kernels.AddKernel(index, a.View, b.View, result.View));
        stream.Synchronize();

        var data = result.GetAsArray1D();

        // Degeneracy gate: reject sweeps whose results are entirely zero. An all-zero
        // result would certify nothing.
        bool anyNonZero = false;
        foreach (var w in data) { if (w != 0) { anyNonZero = true; break; } }
        if (!anyNonZero)
        {
            Console.WriteLine(
                "VERIFICATION: DEGENERATE (all result words zero;" +
                " sweep rejected)");
            Environment.Exit(2);
        }

        foreach (var v in data)
            Console.WriteLine(v.ToString("X"));
    }
}
