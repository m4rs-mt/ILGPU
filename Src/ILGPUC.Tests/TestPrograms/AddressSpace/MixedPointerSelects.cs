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
// a local and of a view element, and nested structures holding the addresses
// of locals in two structure locals, and a pointer to one of two pointer
// locals holding addresses of locals stores the address of a view element.
// Metal and OpenCL reject all of these pointers (see GenericAddressSpaceTests).
// Each kernel runs on the values 10 20 30 40 and prints one line.
// Expected output:
//   10111 120021 30131 140041 (reference to a local or a view element)
//   10111 120021 30131 140041 (pointer to a local or a view element)
//   110011 20121 130031 40141 (pointer to a view element or a local)
//   110011 20121 130031 40141 (pointer loaded from a view or a local)
//   11 -1 31 -1 (helper returning a pointer to a local or null)
//   22 40 62 80 (pointer to pointer locals holding local and view addresses)
//   33 60 93 120 (pointer to pointer fields holding local and view addresses)
//   21012 21042 41032 41062 (pointer to nested structures, selected)
//   21012 21042 41032 41062 (pointer to nested structures, through a phi)
//   110012 21120 130032 41140 (view address stored through the pointer)
//   111012 21122 131032 41142 (pointer local or pointer field)
//   111012 121022 131032 141042 (void pointers to a structure and its field)
//   111012 21122 131032 41142 (pointer fields of local array elements)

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

    public static void NestedFieldSelectKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int a = data[index] + 1;
        int b = data[index] + 2;
        NestedField n1;
        n1.N = 1;
        n1.I.P = &a;
        n1.I.K = 10;
        NestedField n2;
        n2.N = 2;
        n2.I.P = &b;
        n2.I.K = 20;
        TaggedField* field = (index.X & 1) == 0 ? &n1.I : &n2.I;
        *field->P += field->K;
        data[index] = a * 1000 + b;
    }

    public static void NestedFieldPhiKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int a = data[index] + 1;
        int b = data[index] + 2;
        NestedField n1;
        n1.N = 1;
        n1.I.P = &a;
        n1.I.K = 10;
        NestedField n2;
        n2.N = 2;
        n2.I.P = &b;
        n2.I.K = 20;
        TaggedField* field;
        if ((index.X & 1) == 0)
            field = &n1.I;
        else
            field = &n2.I;
        *field->P += field->K;
        data[index] = a * 1000 + b;
    }

    public static void MergedGlobalStoreKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int a = data[index] + 1;
        int b = data[index] + 2;
        int* q = &a;
        int* r = &b;
        int** p = (index.X & 1) == 0 ? &q : &r;
        *p = (int*)Unsafe.AsPointer(ref data[index]);
        **p += 100;
        data[index] = *q * 1000 + *r;
    }

    public static void ForeignAllocationSelectKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int a = data[index] + 1;
        int b = data[index] + 2;
        int* q = &a;
        PointerPair pair;
        pair.A = &b;
        pair.B = null;
        int** p = (index.X & 1) == 0 ? &q : &pair.A;
        **p += 100;
        data[index] = a * 1000 + b;
    }

    public static void VoidElementSelectKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int a = data[index] + 1;
        int b = data[index] + 2;
        PointerPair pair;
        pair.A = &a;
        pair.B = &b;
        void* v = (index.X & 1) == 0 ? (void*)&pair : (void*)&pair.A;
        int* t = *(int**)v;
        *t += 100;
        data[index] = a * 1000 + b;
    }

    public static void ElementFieldSelectKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int a = data[index] + 1;
        int b = data[index] + 2;
        var pairs = new PointerPair[2];
        pairs[0].A = &a;
        pairs[1].A = &b;
        int** p = (index.X & 1) == 0
            ? (int**)Unsafe.AsPointer(ref pairs[0])
            : (int**)Unsafe.AsPointer(ref pairs[1]);
        **p += 100;
        data[index] = a * 1000 + b;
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

        using var nestedSelect = stream.Allocate1D<int>(4);
        nestedSelect.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.NestedFieldSelectKernel(index, nestedSelect.View));

        using var nestedPhi = stream.Allocate1D<int>(4);
        nestedPhi.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.NestedFieldPhiKernel(index, nestedPhi.View));

        using var globalStore = stream.Allocate1D<int>(4);
        globalStore.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.MergedGlobalStoreKernel(index, globalStore.View));

        using var foreign = stream.Allocate1D<int>(4);
        foreign.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.ForeignAllocationSelectKernel(index, foreign.View));

        using var voidSelect = stream.Allocate1D<int>(4);
        voidSelect.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.VoidElementSelectKernel(index, voidSelect.View));

        using var elementFields = stream.Allocate1D<int>(4);
        elementFields.View.CopyFromCPU(stream, input);
        stream.Launch((Index1D)4, index =>
            Kernels.ElementFieldSelectKernel(index, elementFields.View));
        stream.Synchronize();

        foreach (var buffer in new[]
        {
            localRef, local, element, loaded, helper, mixed, fields, nestedSelect,
            nestedPhi, globalStore, foreign, voidSelect, elementFields,
        })
        {
            Console.WriteLine(string.Join(" ", buffer.GetAsArray1D()));
        }
    }
}
