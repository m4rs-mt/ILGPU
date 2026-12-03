// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LocalArrayKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Tests.Framework;
using System.Runtime.CompilerServices;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Kernel definitions for local array allocation tests (new T[N] inside kernels).
/// Exercises LowerArrays: ArrayValue, LoadArrayElementAddress, GetArrayLength.
/// </summary>
static class LocalArrayKernels
{
    /// <summary>
    /// Allocate local array, fill with constants, copy to output.
    /// </summary>
    public static void WriteReadKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[4];
        local[0] = 10; local[1] = 20; local[2] = 30; local[3] = 40;
        output[index] = local[index];
    }

    /// <summary>
    /// Query local array Length property.
    /// </summary>
    public static void LengthKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[4];
        output[index] = local.Length;
    }

    /// <summary>
    /// Loop-based scratch buffer: write then sum.
    /// </summary>
    public static void AccumulateKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] scratch = new int[3];
        scratch[0] = 1; scratch[1] = 2; scratch[2] = 3;
        int sum = 0;
        for (int i = 0; i < 3; ++i)
            sum += scratch[i];
        output[index] = sum;
    }

    /// <summary>
    /// Per-thread varying index into local lookup table.
    /// </summary>
    public static void IndexComputeKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] table = new int[4];
        table[0] = 100; table[1] = 200; table[2] = 300; table[3] = 400;
        output[index] = table[index.X];
    }

    /// <summary>
    /// Float element type local array.
    /// </summary>
    public static void FloatArrayKernel(
        Index1D index, ArrayView1D<float, Stride1D.Dense> output)
    {
        float[] local = new float[4];
        local[0] = 1.5f; local[1] = 2.5f; local[2] = 3.5f; local[3] = 4.5f;
        output[index] = local[index];
    }

    /// <summary>
    /// A reference selects one of two elements of a local array at constant
    /// indices per thread: at O0, a phi of two element addresses.
    /// </summary>
    public static void RefSelectKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[4];
        ref int target = ref (index.X & 1) == 0 ? ref local[1] : ref local[2];
        target = index.X + 1;
        output[index] = local[1] * 10 + local[2];
    }

    /// <summary>
    /// A reference selects the first element of a local array or an element
    /// at an index that is not a constant per thread.
    /// </summary>
    public static void RefSelectIndexKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[4];
        ref int target = ref (index.X & 1) == 0
            ? ref local[0]
            : ref local[index.X & 3];
        target = index.X + 1;
        output[index] = local[0] * 10 + local[index.X & 3];
    }

    private struct Pair
    {
        public int A;
        public int B;
    }

    /// <summary>
    /// A reference selects a field of one of two elements of a local array of
    /// structures per thread: at O0, a phi of two field addresses derived from
    /// element addresses.
    /// </summary>
    public static void RefFieldSelectKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        Pair[] local = new Pair[2];
        ref int target = ref (index.X & 1) == 0 ? ref local[0].A : ref local[1].B;
        target = index.X + 1;
        output[index] = local[0].A * 10 + local[1].B;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Increment(ref int value) => value += 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Forward(ref int value) => Increment(ref value);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Twice(in int value) => value * 2;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AddAndIncrement(ref int target, ref int value)
    {
        target += value;
        value += 1;
    }

    /// <summary>
    /// A reference to an element of a local array at an index that is not a
    /// constant is passed to a helper.
    /// </summary>
    public static void RefHelperKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[4];
        local[index.X & 3] = index.X * 10;
        Increment(ref local[index.X & 3]);
        output[index] = local[index.X & 3] * 10 + local[(index.X + 1) & 3];
    }

    /// <summary>
    /// An in reference to an element of a local array is passed to a helper.
    /// </summary>
    public static void InHelperKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[4];
        local[index.X & 3] = index.X + 5;
        output[index] = Twice(in local[index.X & 3]);
    }

    /// <summary>
    /// A reference to the first element of a local array is passed to a helper
    /// and to a helper that forwards it to the first one.
    /// </summary>
    public static void ConstantRefHelperKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[2];
        local[0] = index.X;
        local[1] = 7;
        Increment(ref local[0]);
        Forward(ref local[0]);
        output[index] = local[0] * 10 + local[1];
    }

    /// <summary>
    /// A reference to a field of an element of a local array of structures is
    /// passed to a helper.
    /// </summary>
    public static void FieldRefHelperKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        Pair[] local = new Pair[2];
        local[index.X & 1].A = index.X;
        local[index.X & 1].B = index.X * 10;
        Increment(ref local[index.X & 1].B);
        output[index] = local[index.X & 1].A * 100 + local[index.X & 1].B;
    }

    /// <summary>
    /// References to elements of two local arrays are passed to a helper, one
    /// after the other, and to a helper taking both.
    /// </summary>
    public static void TwoArraysRefHelperKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] a = new int[4];
        int[] b = new int[2];
        a[index.X & 3] = index.X;
        b[index.X & 1] = index.X * 10;
        Increment(ref a[index.X & 3]);
        Increment(ref b[index.X & 1]);
        AddAndIncrement(ref a[index.X & 3], ref b[index.X & 1]);
        output[index] = a[index.X & 3] * 100 + b[index.X & 1];
    }

    /// <summary>
    /// A reference to an element of a local array and a reference to a local
    /// variable are passed to the same helper.
    /// </summary>
    public static void ArrayAndLocalRefHelperKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[4];
        int value = index.X * 20;
        local[index.X & 3] = index.X;
        Increment(ref local[index.X & 3]);
        Increment(ref value);
        output[index] = local[index.X & 3] * 100 + value;
    }

    /// <summary>
    /// A reference to an element of a local array and a reference to an
    /// element of a view are passed to the same helper (CPU, CUDA and ROCm
    /// only: Metal and OpenCL reject pointers that can point to global and
    /// local memory).
    /// </summary>
    [RequiresCapability(BackendCapability.GenericAddressSpace)]
    public static void ArrayAndViewRefHelperKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[4];
        local[index.X & 3] = index.X;
        output[index] = index.X * 10;
        Increment(ref local[index.X & 3]);
        Increment(ref output[index]);
        output[index] += local[index.X & 3];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ref int At(int[] values, int index) => ref values[index];

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ref int FieldAt(Pair[] pairs, int index) => ref pairs[index].B;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ref int Same(ref int value) => ref value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ref int Either(int[] a, int[] b, int index)
    {
        if ((index & 1) == 0)
            return ref a[index & 3];
        return ref b[index & 1];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ref int ElementOrView(
        int[] values,
        ArrayView1D<int, Stride1D.Dense> view,
        int index)
    {
        if ((index & 1) == 0)
            return ref values[index & 3];
        return ref view[index];
    }

    /// <summary>
    /// A helper returns a reference to an element of a local array, written
    /// through directly and through a ref local.
    /// </summary>
    public static void ReturnRefKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[4];
        local[index.X & 3] = index.X * 10;
        At(local, index.X & 3) += 1;
        ref int next = ref At(local, (index.X + 1) & 3);
        next += 7;
        output[index] = local[index.X & 3] * 10 + local[(index.X + 1) & 3];
    }

    /// <summary>
    /// A helper returns a reference to a field of an element of a local array
    /// of structures.
    /// </summary>
    public static void FieldReturnRefKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        Pair[] local = new Pair[2];
        local[index.X & 1].A = index.X;
        FieldAt(local, index.X & 1) = index.X * 10 + 2;
        FieldAt(local, index.X & 1) += 1;
        output[index] = local[index.X & 1].A * 100 + local[index.X & 1].B;
    }

    /// <summary>
    /// A helper takes and returns references to an element of a local array
    /// and to a field of an element of a local array of structures, and a
    /// returned reference is passed to another helper.
    /// </summary>
    public static void PassRefKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[4];
        Pair[] pairs = new Pair[2];
        local[index.X & 3] = index.X;
        pairs[index.X & 1].A = index.X * 2;
        Same(ref local[index.X & 3]) += 5;
        Same(ref pairs[index.X & 1].A) += 1;
        Increment(ref At(local, index.X & 3));
        output[index] = local[index.X & 3] * 100 + pairs[index.X & 1].A;
    }

    /// <summary>
    /// A helper returns a reference to an element of one of two local arrays
    /// on two paths.
    /// </summary>
    public static void TwoArraysReturnRefKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] a = new int[4];
        int[] b = new int[2];
        Either(a, b, index.X) = index.X + 1;
        output[index] = a[index.X & 3] * 10 + b[index.X & 1];
    }

    /// <summary>
    /// A helper returns a reference to an element of a local array on one path
    /// and to an element of a view on another (CPU, CUDA and ROCm only: Metal
    /// and OpenCL reject pointers that can point to global and local memory).
    /// </summary>
    [RequiresCapability(BackendCapability.GenericAddressSpace)]
    public static void ArrayOrViewReturnRefKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[4];
        local[index.X & 3] = index.X;
        output[index] = index.X * 10;
        ElementOrView(local, output, index.X) += 1;
        output[index] += local[index.X & 3];
    }

    /// <summary>
    /// Pin a local array with fixed and write through the pointer.
    /// </summary>
    public static unsafe void FixedKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[4];
        fixed (int* p = local)
            p[index.X & 3] = index.X * 10;
        output[index] = local[index.X & 3];
    }

    // The field stays unassigned, so that it holds the null array
#pragma warning disable CS0649
    private struct ArrayHolder
    {
        public int[]? Values;
    }
#pragma warning restore CS0649

    private static unsafe int FirstOrMinusOne(int[]? values)
    {
        fixed (int* p = values)
            return p == null ? -1 : p[0];
    }

    /// <summary>
    /// Pin an empty array and the unassigned (null) array of a default
    /// structure in a helper, which both yield a null pointer.
    /// </summary>
    public static void FixedNullKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[2];
        local[index.X & 1] = index.X;
        ArrayHolder holder = default;
        output[index] = FirstOrMinusOne(local) +
            FirstOrMinusOne(new int[0]) +
            FirstOrMinusOne(holder.Values);
    }

    private static unsafe void Fill(int[] values, int start)
    {
        fixed (int* p = values)
        {
            for (int i = 0; i < values.Length; ++i)
                p[i] = start + i;
        }
    }

    private static unsafe int SumLowBytes(int[] values)
    {
        int sum = 0;
        fixed (int* p = values)
        {
            byte* bytes = (byte*)p;
            for (int i = 0; i < values.Length; ++i)
                sum += bytes[i * sizeof(int)];
        }
        return sum;
    }

    /// <summary>
    /// Pin an array whose length is not a constant in helpers, through an int
    /// pointer and through a byte pointer cast from it, and compare the pointer
    /// pinned on an empty array with null.
    /// </summary>
    public static unsafe void FixedSelectKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] values = (index.X & 1) == 0 ? new int[4] : new int[2];
        Fill(values, index.X);
        output[index] = SumLowBytes(values);
        fixed (int* p = new int[0])
            output[index + 4] = p == null ? -7 : 1;
    }

    private static unsafe int SumThroughVoid(int[] values)
    {
        int sum = 0;
        fixed (void* p = values)
        {
            int* ints = (int*)p;
            for (int i = 0; i < values.Length; ++i)
                sum += ints[i];
        }
        return sum;
    }

    /// <summary>
    /// Pin an array whose length is not a constant through a void pointer,
    /// which is cast from the pointer to the first element.
    /// </summary>
    public static void FixedVoidKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] values = (index.X & 1) == 0 ? new int[4] : new int[2];
        Fill(values, index.X);
        output[index] = SumThroughVoid(values);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static unsafe void Advance(int** pointer) => *pointer += 1;

    /// <summary>
    /// Copy the pointer pinned on a local array into a pointer local whose
    /// address is passed to a helper that is not inlined, which advances it to
    /// the second element (CPU, CUDA and ROCm only: Metal and OpenCL reject
    /// pointers to local memory stored in memory whose address escapes to a
    /// helper).
    /// </summary>
    [RequiresCapability(BackendCapability.GenericAddressSpace)]
    public static unsafe void FixedPointerHelperKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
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

    internal unsafe struct PointerHolder
    {
        public int* P;
        public int Step;
    }

    private static unsafe PointerHolder Hold(int* pointer, int step)
    {
        PointerHolder holder;
        holder.P = pointer;
        holder.Step = step;
        return holder;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static unsafe void Advance(PointerHolder* holder) =>
        holder->P += holder->Step;

    /// <summary>
    /// Hold the pointer pinned on a local array in a structure built by an
    /// inlined helper, whose address is passed to a helper that is not inlined
    /// (CPU, CUDA and ROCm only: Metal and OpenCL reject pointers to local
    /// memory stored in memory whose address escapes to a helper).
    /// </summary>
    [RequiresCapability(BackendCapability.GenericAddressSpace)]
    public static unsafe void FixedPointerHolderKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[2];
        local[0] = index.X;
        local[1] = index.X + 20;
        fixed (int* f = local)
        {
            PointerHolder holder = Hold(f, 1);
            Advance(&holder);
            output[index] = *holder.P;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static unsafe int ReadHeld(PointerHolder holder) =>
        holder.P[holder.Step];

    /// <summary>
    /// Pass a structure holding the pointer pinned on a local array by value
    /// to a helper that is not inlined.
    /// </summary>
    [RequiresCapability(BackendCapability.GenericAddressSpace)]
    public static unsafe void HolderArgumentKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[2];
        local[0] = index.X;
        local[1] = index.X + 20;
        fixed (int* f = local)
        {
            PointerHolder holder = Hold(f, 1);
            output[index] = ReadHeld(holder);
        }
    }

    /// <summary>
    /// Assign the pointer pinned on a local array to a field of a structure
    /// loaded from a view and store the structure back (CPU, CUDA and ROCm
    /// only: Metal and OpenCL reject pointers to local memory stored to global
    /// memory).
    /// </summary>
    [RequiresCapability(BackendCapability.GenericAddressSpace)]
    public static unsafe void StoredHolderKernel(
        Index1D index,
        ArrayView1D<PointerHolder, Stride1D.Dense> holders,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[2];
        local[0] = index.X;
        local[1] = index.X + 60;
        fixed (int* f = local)
        {
            PointerHolder holder = holders[index];
            holder.P = f;
            holder.Step = 1;
            holders[index] = holder;
            output[index] = holders[index].P[holders[index].Step];
        }
    }

    /// <summary>
    /// Hold the pointer pinned on a local array in a structure built by an
    /// inlined helper, and advance it through a void pointer to the field of
    /// the structure whose address does not escape, which stays in local
    /// memory on every backend.
    /// </summary>
    public static unsafe void HolderLocalKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[2];
        local[0] = index.X;
        local[1] = index.X + 20;
        fixed (int* f = local)
        {
            PointerHolder holder = Hold(f, 1);
            PointerHolder* h = &holder;
            void** field = (void**)&h->P;
            *field = (int*)*field + h->Step;
            output[index] = *h->P;
        }
    }

    /// <summary>
    /// Advance the pointer pinned on a local array through the address of a
    /// pointer local, which stays in local memory.
    /// </summary>
    public static unsafe void FixedPointerLocalKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[2];
        local[0] = index.X;
        local[1] = index.X + 30;
        fixed (int* f = local)
        {
            int* p = f;
            int** pp = &p;
            *pp += 1;
            output[index] = **pp;
        }
    }
}
