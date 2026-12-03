// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MixedPointerSelects.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: AddressSpace MixedPointerSelects
// References and pointers to a local selected on the IL stack with references
// and pointers to view elements, in both orders and as pointers loaded from a
// view of structures, and a pointer to a local selected with null in a helper
// that is not inlined: the operands of these selects point into different
// address spaces and failed to join in a phi. Pointers select two pointer
// locals and two pointer fields of a structure local holding the addresses of
// a local and of a view element. Metal and OpenCL reject all of these pointers
// (see GenericAddressSpaceTests). Each kernel runs on the values 10 20 30 40
// and prints one line.
// Expected output:
//   10111 120021 30131 140041 (reference to a local or a view element)
//   10111 120021 30131 140041 (pointer to a local or a view element)
//   110011 20121 130031 40141 (pointer to a view element or a local)
//   110011 20121 130031 40141 (pointer loaded from a view or a local)
//   11 -1 31 -1 (helper returning a pointer to a local or null)
//   22 40 62 80 (pointer to pointer locals holding local and view addresses)
//   33 60 93 120 (pointer to pointer fields holding local and view addresses)

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

unsafe struct TaggedPointer
{
    public int* P;
    public int Tag;
}

unsafe struct PointerPair
{
    public int* A;
    public int* B;
}

static unsafe class Kernels
{
    public static void LocalOrElementRefKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int x = data[index] + 1;
        ref int r = ref (index.X & 1) == 0 ? ref x : ref data[index];
        r += 100;
        data[index] = data[index] * 1000 + x;
    }

    public static void LocalOrElementKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int x = data[index] + 1;
        int* element = (int*)Unsafe.AsPointer(ref data[index]);
        int* p = (index.X & 1) == 0 ? &x : element;
        *p += 100;
        data[index] = data[index] * 1000 + x;
    }

    public static void ElementOrLocalKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int x = data[index] + 1;
        int* element = (int*)Unsafe.AsPointer(ref data[index]);
        int* p = (index.X & 1) == 0 ? element : &x;
        *p += 100;
        data[index] = data[index] * 1000 + x;
    }

    public static void LoadedOrLocalKernel(
        Index1D index,
        ArrayView1D<TaggedPointer, Stride1D.Dense> pointers,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        pointers[index].P = (int*)Unsafe.AsPointer(ref data[index]);
        pointers[index].Tag = index;
        int x = data[index] + 1;
        int* p = (index.X & 1) == 0 ? pointers[index].P : &x;
        *p += 100;
        data[index] = data[index] * 1000 + x;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int* SelectOrNull(int* p, bool c) => c ? p : null;

    public static void HelperLocalNullSelectKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int value = data[index];
        int* p = SelectOrNull(&value, (index.X & 1) == 0);
        data[index] = p != null ? *p + 1 : -1;
    }

    public static void MixedPointerLocalsKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int a = data[index] + 1;
        int* q = &a;
        int* r = (int*)Unsafe.AsPointer(ref data[index]);
        int** p = (index.X & 1) == 0 ? &q : &r;
        int value = **p;
        data[index] = value * 2;
    }

    public static void MixedPointerFieldsKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int x = data[index] + 1;
        PointerPair pair;
        pair.A = &x;
        pair.B = (int*)Unsafe.AsPointer(ref data[index]);
        int** p = (index.X & 1) == 0 ? &pair.A : &pair.B;
        int value = **p;
        data[index] = value * 3;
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

        using var localRef = stream.Allocate1D<int>(4);
        localRef.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.LocalOrElementRefKernel(index, localRef.View));

        using var local = stream.Allocate1D<int>(4);
        local.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.LocalOrElementKernel(index, local.View));

        using var element = stream.Allocate1D<int>(4);
        element.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.ElementOrLocalKernel(index, element.View));

        using var pointers = stream.Allocate1D<TaggedPointer>(4);
        using var loaded = stream.Allocate1D<int>(4);
        loaded.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.LoadedOrLocalKernel(index, pointers.View, loaded.View));

        using var helper = stream.Allocate1D<int>(4);
        helper.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.HelperLocalNullSelectKernel(index, helper.View));

        using var mixed = stream.Allocate1D<int>(4);
        mixed.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.MixedPointerLocalsKernel(index, mixed.View));

        using var fields = stream.Allocate1D<int>(4);
        fields.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.MixedPointerFieldsKernel(index, fields.View));
        stream.Synchronize();

        foreach (var buffer in new[]
            { localRef, local, element, loaded, helper, mixed, fields })
        {
            Console.WriteLine(string.Join(" ", buffer.GetAsArray1D()));
        }
    }
}
