// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NullSelects.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: NullPointer NullSelects
// Pointers to view elements selected with null on the IL stack, with null as
// the first or second operand, in the kernel and in helpers that are not
// inlined, and pointers to a pointer local that are null unless a condition
// holds. The null pointer (void*) and the pointer (int*) of such a select
// failed to join in a phi. Each kernel runs on the values 10 20 30 40 and
// prints one line.
// Expected output:
//   -1 21 -1 41 (null as the first operand)
//   -90 1999 -70 3999 (helpers returning c ? p : null and c ? null : p)
//   11 120 131 140 (pointers to a pointer local or null)

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

static unsafe class Kernels
{
    public static void NullFirstSelectKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int* element = (int*)Unsafe.AsPointer(ref data[index]);
        int* p = (index.X & 1) == 0 ? null : element;
        data[index] = p != null ? *p + 1 : -1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int* SelectOrNull(int* p, bool c) => c ? p : null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int* NullOrSelect(int* p, bool c) => c ? null : p;

    public static void HelperNullSelectKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int* element = (int*)Unsafe.AsPointer(ref data[index]);
        bool even = (index.X & 1) == 0;
        int* p = SelectOrNull(element, even);
        int* q = NullOrSelect(element, even);
        data[index] = (p != null ? *p : -1) + 100 * (q != null ? *q : -1);
    }

    public static void NestedNullPointerKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int* q = (int*)Unsafe.AsPointer(ref data[index]);
        int** pp = null;
        if (data[index] > 15)
            pp = &q;
        int** selected = (index.X & 1) == 0 ? &q : null;
        if (pp != null)
            **pp += 100;
        if (selected != null)
            **selected += 1;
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

        using var nullFirst = stream.Allocate1D<int>(4);
        nullFirst.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.NullFirstSelectKernel(index, nullFirst.View));

        using var helper = stream.Allocate1D<int>(4);
        helper.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.HelperNullSelectKernel(index, helper.View));

        using var nested = stream.Allocate1D<int>(4);
        nested.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.NestedNullPointerKernel(index, nested.View));
        stream.Synchronize();

        Console.WriteLine(string.Join(" ", nullFirst.GetAsArray1D()));
        Console.WriteLine(string.Join(" ", helper.GetAsArray1D()));
        Console.WriteLine(string.Join(" ", nested.GetAsArray1D()));
    }
}
