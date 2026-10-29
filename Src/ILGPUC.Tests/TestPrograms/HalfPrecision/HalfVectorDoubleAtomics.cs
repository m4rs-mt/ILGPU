// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: HalfVectorDoubleAtomics.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: HalfVectorDoubleAtomics
// Every thread atomically adds Float16 vectors to Float64 vectors (the Float64
// vector types accumulate Float16 vectors) and Float64 vectors to Float64 vectors.
// All partial sums are exact, so the sums do not depend on the order of the
// additions. The sums are printed times 1000.

using System;
using ILGPU;
using ILGPU.Runtime;
using ILGPU.Vectors;

static class Kernels
{
    public static void HalfVectorDoubleAtomicsKernel(
        Index1D index,
        ArrayView1D<Float64x4, Stride1D.Dense> sums4,
        ArrayView1D<Float64x2, Stride1D.Dense> sums2)
    {
        int i = index;
        Float64x4.AtomicAdd(ref sums4[0], new Float16x4(
            (Half)1.0f, (Half)0.5f, (Half)2.0f, (Half)(-1.0f)));
        Float64x4.AtomicAdd(ref sums4[1], new Float16x4(
            (Half)0.25f, (Half)(i % 2), (Half)(-0.5f), (Half)3.0f));
        Float64x2.AtomicAdd(ref sums2[0], new Float16x2((Half)0.125f, (Half)(-2.0f)));
        Float64x2.AtomicAdd(ref sums2[0], new Float64x2(0.5, 1.0));
    }
}

static class Program
{
    internal const int NumThreads = 256;

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var sums4 = stream.Allocate1D<Float64x4>(2);
        using var sums2 = stream.Allocate1D<Float64x2>(1);
        sums4.MemSetToZero();
        sums2.MemSetToZero();
        stream.Launch((Index1D)NumThreads, index => Kernels.HalfVectorDoubleAtomicsKernel(index, sums4.View, sums2.View));
        stream.Synchronize();

        foreach (var v in sums4.GetAsArray1D())
        {
            Console.WriteLine((long)(v.X * 1000.0));
            Console.WriteLine((long)(v.Y * 1000.0));
            Console.WriteLine((long)(v.Z * 1000.0));
            Console.WriteLine((long)(v.W * 1000.0));
        }
        foreach (var v in sums2.GetAsArray1D())
        {
            Console.WriteLine((long)(v.X * 1000.0));
            Console.WriteLine((long)(v.Y * 1000.0));
        }
    }
}
