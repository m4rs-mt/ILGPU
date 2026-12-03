// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FixedPointerHelpers.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: LocalArray FixedPointerHelpers
// The pointer pinned on a local array is stored to memory whose address escapes
// to helpers that are not inlined, which failed to compile at O1 and O2 as the
// pointer, selected by a predicate (the first element or null), changed its
// type when the array was lowered. Thread i fills its array of kernel k with
// {i, i + 10 * k} and writes the second element, reached through the pointer:
// - AdvanceKernel: a helper advances a pointer local through its address;
// - AdvanceRefKernel: a helper advances a pointer local passed by reference;
// - AdvanceReturnKernel: a helper advances a pointer local through its address
//   and returns the advanced pointer;
// - FieldArrayKernel: the array is held in a structure field;
// - HolderKernel: a helper advances the pointer held in a structure built by
//   an inlined helper, whose address it gets;
// - StoredHolderKernel: the pointer is assigned to a field of a structure
//   loaded from a view and stored back, which holds generic pointers.
// Expected output: 10 11 12 13, 20 21 22 23, 30 31 32 33, 40 41 42 43,
// 50 51 52 53, 60 61 62 63

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

unsafe struct Holder
{
    public int* P;
    public int Step;
}

struct ArrayHolder
{
    public int[] Values;
}

static unsafe class Kernels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Advance(int** pointer) => *pointer += 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void AdvanceRef(ref int* pointer) => pointer += 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int* AdvanceReturn(int** pointer)
    {
        *pointer += 1;
        return *pointer;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Advance(Holder* holder) => holder->P += holder->Step;

    static Holder Hold(int* pointer, int step)
    {
        Holder holder;
        holder.P = pointer;
        holder.Step = step;
        return holder;
    }

    public static void AdvanceKernel(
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
            Advance(pp);
            output[index] = **pp;
        }
    }

    public static void AdvanceRefKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[2];
        local[0] = index.X;
        local[1] = index.X + 20;
        fixed (int* f = local)
        {
            int* p = f;
            AdvanceRef(ref p);
            output[index + 4] = *p;
        }
    }

    public static void AdvanceReturnKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[2];
        local[0] = index.X;
        local[1] = index.X + 30;
        fixed (int* f = local)
        {
            int* p = f;
            output[index + 8] = *AdvanceReturn(&p);
        }
    }

    public static void FieldArrayKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        ArrayHolder holder;
        holder.Values = new int[2];
        holder.Values[0] = index.X;
        holder.Values[1] = index.X + 40;
        fixed (int* f = holder.Values)
        {
            int* p = f;
            Advance(&p);
            output[index + 12] = *p;
        }
    }

    public static void HolderKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[2];
        local[0] = index.X;
        local[1] = index.X + 50;
        fixed (int* f = local)
        {
            Holder holder = Hold(f, 1);
            Holder* h = &holder;
            Advance(h);
            output[index + 16] = *h->P;
        }
    }

    public static void StoredHolderKernel(
        Index1D index,
        ArrayView1D<Holder, Stride1D.Dense> holders,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[2];
        local[0] = index.X;
        local[1] = index.X + 60;
        fixed (int* f = local)
        {
            Holder holder = holders[index];
            holder.P = f;
            holder.Step = 1;
            holders[index] = holder;
            output[index + 20] = holders[index].P[holders[index].Step];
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

        using var output = stream.Allocate1D<int>(24);
        using var holders = stream.Allocate1D<Holder>(4);
        stream.Launch(
            (Index1D)4,
            index => Kernels.AdvanceKernel(index, output.View));
        stream.Launch(
            (Index1D)4,
            index => Kernels.AdvanceRefKernel(index, output.View));
        stream.Launch(
            (Index1D)4,
            index => Kernels.AdvanceReturnKernel(index, output.View));
        stream.Launch(
            (Index1D)4,
            index => Kernels.FieldArrayKernel(index, output.View));
        stream.Launch(
            (Index1D)4,
            index => Kernels.HolderKernel(index, output.View));
        stream.Launch(
            (Index1D)4,
            index => Kernels.StoredHolderKernel(index, holders.View, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}
