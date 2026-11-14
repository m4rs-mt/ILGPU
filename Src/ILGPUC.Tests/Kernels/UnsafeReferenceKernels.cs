// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: UnsafeReferenceKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using System.Runtime.CompilerServices;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Kernel definitions for references made writable with Unsafe.AsRef, for
/// references and pointers moved with Unsafe.Add and Unsafe.Subtract, for
/// references moved by bytes, compared with Unsafe.AreSame, and for locals left
/// uninitialized with Unsafe.SkipInit.
/// </summary>
static class UnsafeReferenceKernels
{
    private static int ReadIn(in int value) => Unsafe.AsRef(in value) + 1;

    /// <summary>
    /// A view element read through a readonly reference in a helper.
    /// </summary>
    public static void AsRefInKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = ReadIn(in data[index]);

    /// <summary>
    /// A view element written through a readonly reference.
    /// </summary>
    public static void AsRefWriteKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        ref readonly int r = ref data[index];
        Unsafe.AsRef(in r) = index.X;
    }

    /// <summary>
    /// A local written through a readonly reference.
    /// </summary>
    public static void AsRefLocalKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int value = data[index];
        ref readonly int r = ref value;
        Unsafe.AsRef(in r) += 7;
        data[index] = value;
    }

    /// <summary>
    /// An element of shared memory read through a readonly reference in a helper
    /// (in groups of up to 1024 threads).
    /// </summary>
    public static void AsRefSharedKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        var shared = Group.GetSharedMemory<int>(1024);
        shared[Group.Index] = data[index];
        Group.Barrier();
        data[index] = ReadIn(in shared[Group.Index ^ 1]);
    }

    /// <summary>
    /// A pointer to a view element converted into a reference.
    /// </summary>
    public static unsafe void AsRefPointerKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int* p = (int*)Unsafe.AsPointer(ref data[index]);
        Unsafe.AsRef<int>(p) += 3;
    }

    /// <summary>
    /// References moved back by int, nint and nuint offsets.
    /// </summary>
    public static void SubtractKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        ref int next = ref data[index + 2];
        data[index] = Unsafe.Subtract(ref next, 2) +
            Unsafe.Subtract(ref next, (nint)1) +
            Unsafe.Subtract(ref next, (nuint)index.X);
    }

    /// <summary>
    /// References moved forward by nint and nuint offsets.
    /// </summary>
    public static void AddNativeIntKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = Unsafe.Add(ref data[0], (nint)index.X) +
            Unsafe.Add(ref data[0], (nuint)index.X);

    /// <summary>
    /// Untyped pointers moved by elements of int.
    /// </summary>
    public static unsafe void VoidPointerKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        void* first = Unsafe.AsPointer(ref data[0]);
        void* next = Unsafe.AsPointer(ref data[index + 1]);
        data[index] = *(int*)Unsafe.Add<int>(first, index.X) +
            *(int*)Unsafe.Subtract<int>(next, 1);
    }

    private static ref int SubtractBy(ref int r, nint n) =>
        ref Unsafe.Subtract(ref r, n);

    private static ref int SubtractByU(ref int r, nuint n) =>
        ref Unsafe.Subtract(ref r, n);

    private static ref int AddBy(ref int r, nint n) => ref Unsafe.Add(ref r, n);

    private static ref int AddByU(ref int r, nuint n) => ref Unsafe.Add(ref r, n);

    /// <summary>
    /// References moved by native integers that are parameters or results of
    /// arithmetic instead of casts of integers, and back by a nuint that wrapped
    /// around from a negative int.
    /// </summary>
    public static void NativeOffsetKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int k = index.X;
        data[index] = SubtractBy(ref data[k + 4], (nint)k) +
            SubtractByU(ref data[k + 4], (nuint)(k + 1)) +
            AddBy(ref data[0], (nint)k) +
            AddByU(ref data[0], (nuint)k + 1) +
            Unsafe.Subtract(ref data[k], (nuint)~k);
    }

    /// <summary>
    /// References moved forward by nint and nuint byte offsets.
    /// </summary>
    public static void AddByteOffsetKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = Unsafe.AddByteOffset(ref data[0], (nint)(4 * index.X)) +
            Unsafe.AddByteOffset(ref data[0], (nuint)(4 * index.X));

    /// <summary>
    /// References moved back by nint and nuint byte offsets.
    /// </summary>
    public static void SubtractByteOffsetKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        ref int next = ref data[index + 2];
        data[index] = Unsafe.SubtractByteOffset(ref next, (nint)8) +
            Unsafe.SubtractByteOffset(ref next, (nuint)4);
    }

    /// <summary>
    /// The upper half of an int written through a reference moved by two bytes.
    /// </summary>
    public static void HalfWordByteOffsetKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        ref short low = ref Unsafe.As<int, short>(ref data[index]);
        Unsafe.AddByteOffset(ref low, (nint)2) = (short)index.X;
    }

    /// <summary>
    /// References into shared memory moved forward and back by byte offsets and
    /// written through (in groups of up to 1024 threads).
    /// </summary>
    public static void SharedByteOffsetKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        var shared = Group.GetSharedMemory<int>(1024);
        int g = Group.Index;
        shared[g] = index.X + 1;
        Group.Barrier();
        ref int slot = ref Unsafe.AddByteOffset(ref shared[0], (nint)(4 * g));
        int a = slot;
        ref int first = ref Unsafe.SubtractByteOffset(ref slot, (nuint)(4 * g));
        int b = Unsafe.AddByteOffset(ref first, (nint)(4 * g));
        Unsafe.AddByteOffset(ref first, (nuint)(4 * g)) = a * 10;
        Group.Barrier();
        data[index] = shared[g] + b;
    }

    /// <summary>
    /// References into a local array moved forward and back by byte offsets and
    /// written through.
    /// </summary>
    public static void LocalByteOffsetKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int[] local = new int[4];
        for (int i = 0; i < 4; ++i)
            local[i] = index.X * 10 + i;
        ref int first = ref local[0];
        int a = Unsafe.AddByteOffset(ref first, (nint)(4 * (index.X & 3)));
        int b = Unsafe.SubtractByteOffset(ref local[3], (nint)4);
        Unsafe.AddByteOffset(ref first, (nuint)4) = 99;
        data[index] = a + 100 * b + 100000 * local[1];
    }

    /// <summary>
    /// The upper half of an int local written through a reference moved by two
    /// bytes.
    /// </summary>
    public static void LocalHalfWordByteOffsetKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int value = 5;
        ref short low = ref Unsafe.As<int, short>(ref value);
        Unsafe.AddByteOffset(ref low, (nint)2) = (short)(index.X + 1);
        data[index] = value;
    }

    /// <summary>
    /// References to view elements and to shared memory compared with each other
    /// (in groups of up to 1024 threads).
    /// </summary>
    public static void AreSameKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        var shared = Group.GetSharedMemory<int>(1024);
        bool sameElement = Unsafe.AreSame(ref data[index], ref data[index ^ 1]);
        bool sameShared = Unsafe.AreSame(ref shared[Group.Index], ref shared[0]);
        data[index] = (sameElement ? 1 : 0) + (sameShared ? 2 : 0);
    }

    /// <summary>
    /// A local left uninitialized with Unsafe.SkipInit and written afterwards.
    /// </summary>
    public static void SkipInitKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        Unsafe.SkipInit(out int value);
        value = index.X + 1;
        data[index] = value;
    }
}
