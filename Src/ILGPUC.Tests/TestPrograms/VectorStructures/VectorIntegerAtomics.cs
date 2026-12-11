// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: VectorIntegerAtomics.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: VectorIntegerAtomics
// Every thread atomically adds integer vectors, and narrower integer vectors that
// the integer vector types accumulate, to integer vectors in global memory.

using System;
using ILGPU;
using ILGPU.Runtime;
using ILGPU.Vectors;

static class Kernels
{
    public static void VectorIntegerAtomicsKernel(
        Index1D index,
        ArrayView1D<Int32x4, Stride1D.Dense> ints,
        ArrayView1D<UInt32x2, Stride1D.Dense> uints)
    {
        int i = index;
        Int32x4.AtomicAdd(ref ints[0], new Int32x4(1, -2, 3, i % 4 - 2));
        Int32x4.AtomicAdd(ref ints[1], new Int8x4(5, -6, 7, (sbyte)(i % 4 - 2)));
        UInt32x2.AtomicAdd(ref uints[0], new UInt8x2(3, (byte)(i % 5)));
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

        using var ints = stream.Allocate1D<Int32x4>(2);
        using var uints = stream.Allocate1D<UInt32x2>(1);
        ints.MemSetToZero();
        uints.MemSetToZero();
        stream.Launch((Index1D)NumThreads, index => Kernels.VectorIntegerAtomicsKernel(index, ints.View, uints.View));
        stream.Synchronize();

        foreach (var v in ints.GetAsArray1D())
        {
            Console.WriteLine(v.X);
            Console.WriteLine(v.Y);
            Console.WriteLine(v.Z);
            Console.WriteLine(v.W);
        }
        foreach (var v in uints.GetAsArray1D())
        {
            Console.WriteLine(v.X);
            Console.WriteLine(v.Y);
        }
    }
}
