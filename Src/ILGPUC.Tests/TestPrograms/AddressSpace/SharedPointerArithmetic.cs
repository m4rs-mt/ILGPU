// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SharedPointerArithmetic.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: SharedPointerArithmetic
// Pointers into shared memory are moved by elements, by bytes and by native
// integers, which keeps them in the shared address space, and are compared with
// null and with each other. With shared[k] = 10 (k + 1), thread t writes:
//   OffsetsKernel   *p + 100 * *q + 10000 * *r + 1000000 * *u with p = first + t
//                   moved by bytes, q = first + (3 - t), r = p - t and
//                   u = (int*)((nint)first + 4), a constant non-stride offset
//   MovedKernel     *moved + 100 * (*back + *last) with last = first + 3,
//                   back = last - (nint)1 and moved = back - (nint)(t / 2)
//   CompareKernel   -1 if the pointer, which is null for odd threads, is null,
//                   else 10 plus 1 if it is after the first element
// Expected output: one line per kernel.

using System;
using ILGPU;
using ILGPU.Runtime;

static unsafe class Kernels
{
    public static void OffsetsKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        var shared = Group.GetSharedMemory<int>(32);
        int g = Group.Index;
        shared[g] = 10 * (g + 1);
        Group.Barrier();
        fixed (int* first = &shared[0])
        {
            int* p = (int*)((byte*)first + 4 * g);
            int* q = first + (3 - g);
            int* r = p - g;
            int* u = (int*)((nint)first + 4);
            data[index] = *p + 100 * *q + 10000 * *r + 1000000 * *u;
        }
    }

    public static void MovedKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        var shared = Group.GetSharedMemory<int>(32);
        int g = Group.Index;
        shared[g] = 10 * (g + 1);
        Group.Barrier();
        fixed (int* first = &shared[0])
        {
            int* last = first + 3;
            int* back = last - (nint)1;
            nint step = (nint)(g / 2);
            int* moved = back - step;
            data[index] = *moved + 100 * (*back + *last);
        }
    }

    public static void CompareKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        var shared = Group.GetSharedMemory<int>(32);
        int g = Group.Index;
        shared[g] = 10 * (g + 1);
        Group.Barrier();
        fixed (int* first = &shared[0])
        {
            int* moved = first + g;
            int* p = (g & 1) == 0 ? moved : null;
            data[index] = p == null ? -1 : (p > first ? 1 : 0) + (p != null ? 10 : 0);
        }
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

        using var output = stream.Allocate1D<int>(12);
        var v0 = output.View.SubView(0, 4);
        var v1 = output.View.SubView(4, 4);
        var v2 = output.View.SubView(8, 4);
        stream.Launch((Index1D)4, index => Kernels.OffsetsKernel(index, v0));
        stream.Launch((Index1D)4, index => Kernels.MovedKernel(index, v1));
        stream.Launch((Index1D)4, index => Kernels.CompareKernel(index, v2));
        stream.Synchronize();

        var result = output.GetAsArray1D();
        for (int i = 0; i < 3; i++)
            Console.WriteLine(string.Join(" ", result[(4 * i)..(4 * i + 4)]));
    }
}
