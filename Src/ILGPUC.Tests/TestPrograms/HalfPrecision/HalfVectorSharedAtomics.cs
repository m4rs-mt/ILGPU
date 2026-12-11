// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: HalfVectorSharedAtomics.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: HalfVectorSharedAtomics
// Every thread atomically adds Float16 vectors to the elements of Float16x2 and
// Float16x4 vectors in shared memory. The 32-bit compare-and-swap loops of the
// Float16 vector atomics require four-byte aligned targets, which shared arrays do
// not guarantee: this test relies on the placement of the arrays: the Float16x4
// array comes first and the Float16x2 array follows 16 bytes later. The first thread
// of every group then adds the shared sums to
// global vectors. All partial sums are exact, so the results do not depend on the
// group size or on the order of the additions.

using System;
using ILGPU;
using ILGPU.Runtime;
using ILGPU.Vectors;

static class Kernels
{
    public static void HalfVectorSharedAtomicsKernel(
        Index1D index,
        ArrayView1D<Float16x4, Stride1D.Dense> sums4,
        ArrayView1D<Float16x2, Stride1D.Dense> sums2)
    {
        var shared4 = Group.GetSharedMemory<Float16x4>(2);
        var shared2 = Group.GetSharedMemory<Float16x2>(3);
        if (Group.Index < 2)
            shared4[Group.Index] = default;
        if (Group.Index < 3)
            shared2[Group.Index] = default;
        Group.Barrier();

        int i = index;
        var step = new Float16x4((Half)1.0f, (Half)0.5f, (Half)2.0f, (Half)(-1.0f));
        Float16x4.AtomicAdd(ref shared4[i % 2], step);
        Float16x2.AtomicAdd(ref shared2[i % 3], new Float16x2((Half)0.25f, (Half)(-2.0f)));
        Group.Barrier();

        if (Group.Index == 0)
        {
            Float16x4.AtomicAdd(ref sums4[0], shared4[0]);
            Float16x4.AtomicAdd(ref sums4[0], shared4[1]);
            Float16x2.AtomicAdd(ref sums2[0], shared2[0]);
            Float16x2.AtomicAdd(ref sums2[0], shared2[1]);
            Float16x2.AtomicAdd(ref sums2[0], shared2[2]);
        }
    }
}

static class Program
{
    internal const int NumThreads = 192;

    internal static void Print(Half value) =>
        Console.WriteLine(BitConverter.HalfToUInt16Bits(value));

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var sums4 = stream.Allocate1D<Float16x4>(1);
        using var sums2 = stream.Allocate1D<Float16x2>(1);
        sums4.MemSetToZero();
        sums2.MemSetToZero();
        stream.Launch((Index1D)NumThreads, index => Kernels.HalfVectorSharedAtomicsKernel(index, sums4.View, sums2.View));
        stream.Synchronize();

        foreach (var v in sums4.GetAsArray1D())
        {
            Print(v.X);
            Print(v.Y);
            Print(v.Z);
            Print(v.W);
        }
        foreach (var v in sums2.GetAsArray1D())
        {
            Print(v.X);
            Print(v.Y);
        }
    }
}
