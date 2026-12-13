// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MergedPointerLocals.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: PointerField MergedPointerLocals
// Pointer locals whose addresses meet in phis and selects, also with null and
// as void* on the IL stack: pointers to pointer locals holding addresses of
// locals that are null unless a condition holds, selected from two pointer
// locals, written through, selected in a loop, holding addresses of shared
// memory, a pointer to a structure local with a pointer field, a pointer to
// pointer fields of nested structures and pointer locals swapped through two
// pointers to them in a loop. Metal and OpenCL kept these pointer locals
// generic and rejected the addresses of local memory stored into them. Each
// kernel runs on the values 10 20 30 40 and prints one line.
// Expected output:
//   11 120 131 140 (pointers to a pointer local or null)
//   11 22 31 42 (pointer to one of two pointer locals)
//   113012 21123 133032 41143 (pointer local written through the pointer)
//   60 100 180 200 (pointer to one of two pointer locals in a loop)
//   15 20 35 40 (pointer local holding the address of shared memory or null)
//   110 20 130 40 (pointer to a structure local or null)
//   111012 21122 131032 41142 (pointer to pointer fields of nested structures)
//   12011 21022 32031 41042 (pointer locals swapped through pointers to them)

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

unsafe struct Holder
{
    public int* P;
    public int N;
}

unsafe struct TaggedField
{
    public int* P;
    public int K;
}

struct NestedField
{
    public int N;
    public TaggedField I;
}

struct DeepField
{
    public int M;
    public NestedField O;
}

static unsafe class Kernels
{
    public static void NestedLocalNullKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int value = data[index];
        int* q = &value;
        int** pp = null;
        if (value > 15)
            pp = &q;
        int** selected = (index.X & 1) == 0 ? &q : null;
        if (pp != null)
            **pp += 100;
        if (selected != null)
            **selected += 1;
        data[index] = value;
    }

    public static void MergedPointerLocalsKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int a = data[index] + 1;
        int b = data[index] + 2;
        int* q = &a;
        int* r = &b;
        int** p = (index.X & 1) == 0 ? &q : &r;
        data[index] = **p;
    }

    public static void MergedPointerStoreKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int a = data[index] + 1;
        int b = data[index] + 2;
        int c = data[index] + 3;
        int* q = &a;
        int* r = &b;
        int** p = (index.X & 1) == 0 ? &q : &r;
        *p = &c;
        **p += 100;
        data[index] = *q * 1000 + *r;
    }

    public static void MergedPointerLoopKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int a = data[index];
        int b = 2 * data[index];
        int* q = &a;
        int* r = &b;
        int** p = &q;
        int sum = 0;
        for (int k = 0; k < 4; ++k)
        {
            sum += **p;
            p = ((k + index.X) & 1) == 0 ? &r : &q;
        }
        data[index] = sum;
    }

    public static void SharedPointerLocalKernel(ArrayView1D<int, Stride1D.Dense> data)
    {
        var shared = Group.GetSharedMemory<int>(4);
        int g = Group.Index;
        shared[g] = data[g];
        Group.Barrier();
        int* q = (int*)Unsafe.AsPointer(ref shared[g]);
        int** pp = (g & 1) == 0 ? &q : null;
        if (pp != null)
            **pp += 5;
        Group.Barrier();
        data[g] = shared[g];
    }

    public static void MergedHolderKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int x = data[index];
        Holder h;
        h.P = &x;
        h.N = 100;
        Holder* ph = (index.X & 1) == 0 ? &h : null;
        if (ph != null)
            *ph->P += ph->N;
        data[index] = x;
    }

    public static void NestedPointerFieldKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int a = data[index] + 1;
        int b = data[index] + 2;
        DeepField d1;
        d1.M = 0;
        d1.O.N = 1;
        d1.O.I.P = &a;
        d1.O.I.K = 10;
        DeepField d2;
        d2.M = 0;
        d2.O.N = 2;
        d2.O.I.P = &b;
        d2.O.I.K = 20;
        int** pp = (index.X & 1) == 0 ? &d1.O.I.P : &d2.O.I.P;
        **pp += 100;
        data[index] = a * 1000 + b;
    }

    public static void MergedPointerSwapKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int a = data[index] + 1;
        int b = data[index] + 2;
        int* q = &a;
        int* r = &b;
        for (int k = 0; k <= index.X; ++k)
        {
            int** p = (k & 1) == 0 ? &q : &r;
            int** o = p == &q ? &r : &q;
            int* t = *p;
            *p = *o;
            *o = t;
        }
        data[index] = *q * 1000 + *r;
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
        var input = new[] { 10, 20, 30, 40 };

        using var nested = stream.Allocate1D<int>(4);
        nested.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.NestedLocalNullKernel(index, nested.View));

        using var merged = stream.Allocate1D<int>(4);
        merged.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.MergedPointerLocalsKernel(index, merged.View));

        using var store = stream.Allocate1D<int>(4);
        store.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.MergedPointerStoreKernel(index, store.View));

        using var loop = stream.Allocate1D<int>(4);
        loop.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.MergedPointerLoopKernel(index, loop.View));

        using var shared = stream.Allocate1D<int>(4);
        shared.View.CopyFromCPU(stream, input);
        stream.Launch(new KernelConfig(1, 4), index =>
            Kernels.SharedPointerLocalKernel(shared.View));

        using var holder = stream.Allocate1D<int>(4);
        holder.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.MergedHolderKernel(index, holder.View));

        using var nestedField = stream.Allocate1D<int>(4);
        nestedField.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.NestedPointerFieldKernel(index, nestedField.View));

        using var swap = stream.Allocate1D<int>(4);
        swap.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.MergedPointerSwapKernel(index, swap.View));
        stream.Synchronize();

        foreach (var buffer in new[]
            { nested, merged, store, loop, shared, holder, nestedField, swap })
        {
            Console.WriteLine(string.Join(" ", buffer.GetAsArray1D()));
        }
    }
}
