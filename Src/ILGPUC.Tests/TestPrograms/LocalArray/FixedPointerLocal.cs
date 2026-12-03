// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FixedPointerLocal.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: LocalArray FixedPointerLocal
// The pointer pinned on a local array is stored to memory whose address is
// taken but does not escape, which failed to compile at O1 and O2 as the
// pointer, selected by a predicate (the first element or null), changed its
// type when the array was lowered. The memory stays in local memory on every
// backend. Thread i fills its array of kernel k with {i, i + 10 * k} and writes
// the second element, reached through the pointer:
// - PointerLocalKernel: a pointer local advanced through its address;
// - HolderLocalKernel: the pointer held in a structure built by an inlined
//   helper, advanced through a void pointer to the field of the structure.
// Expected output: 10 11 12 13, 20 21 22 23

using System;
using ILGPU;
using ILGPU.Runtime;

unsafe struct Holder
{
    public int* P;
    public int Step;
}

static unsafe class Kernels
{
    static Holder Hold(int* pointer, int step)
    {
        Holder holder;
        holder.P = pointer;
        holder.Step = step;
        return holder;
    }

    public static void PointerLocalKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[2];
        local[0] = index.X;
        local[1] = index.X + 10;
        fixed (int* f = local)
        {
            int* p = f;
            int** pp = &p;
            *pp += 1;
            output[index] = **pp;
        }
    }

    public static void HolderLocalKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[2];
        local[0] = index.X;
        local[1] = index.X + 20;
        fixed (int* f = local)
        {
            Holder holder = Hold(f, 1);
            Holder* h = &holder;
            void** field = (void**)&h->P;
            *field = (int*)*field + h->Step;
            output[index + 4] = *h->P;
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

        using var output = stream.Allocate1D<int>(8);
        stream.Launch(
            (Index1D)4,
            index => Kernels.PointerLocalKernel(index, output.View));
        stream.Launch(
            (Index1D)4,
            index => Kernels.HolderLocalKernel(index, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}
