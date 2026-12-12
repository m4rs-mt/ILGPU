// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: UnsignedTopBitConstant.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: UnsignedTopBitConstant
// Unsigned comparisons and divisions of a kernel argument against constants
// whose top bit is set, such as 0x80000000u and 0x8000000000000000ul.
// Expected output:
//   -1: 0 1 1 1
//   7: 1 0 0 0
//   -2147483648: 0 1 0 1
//   2147483647: 1 0 0 0

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void UnsignedTopBitConstantKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> output,
        int w)
    {
        int o = index * 4;
        output[o] = (uint)w < 0x80000000u ? 1 : 0;
        output[o + 1] = (ulong)(long)w > 0x8000000000000000ul ? 1 : 0;
        output[o + 2] = (uint)w / 0x80000001u;
        output[o + 3] = (uint)w >= 0x80000000u ? 1 : 0;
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
        const int N = 4;
        using var output = stream.Allocate1D<long>(N * 4);
        foreach (int w in new[] { -1, 7, int.MinValue, int.MaxValue })
        {
            stream.Launch(
                (Index1D)N,
                index => Kernels.UnsignedTopBitConstantKernel(index, output.View, w));
            stream.Synchronize();
            var o = output.GetAsArray1D();
            bool uniform = true;
            for (int i = 1; i < N; ++i)
            {
                for (int k = 0; k < 4; ++k)
                    uniform &= o[i * 4 + k] == o[k];
            }
            var suffix = uniform ? "" : " (threads disagree)";
            Console.WriteLine($"{w}: {o[0]} {o[1]} {o[2]} {o[3]}{suffix}");
        }
    }
}
