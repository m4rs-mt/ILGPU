// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: UnsafeReferences.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: PointerArithmetic UnsafeReferences
// Kernels write through references that Unsafe.AsRef makes writable, convert pointers
// to references, and move references and untyped pointers by elements with
// Unsafe.Subtract and Unsafe.Add, also back by int.MinValue elements.
// Expected output: 160 260 360 460, 21 41 61 81, 13451 23452 33453 43454,
// 22145 43245 64345 85445,
// 17179869184 17179869184 17179869176 17179869176

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

static unsafe class Kernels
{
    private static int ReadIn(in int value) => Unsafe.AsRef(in value) + 1;

    private static void WriteIn(in int target, int value) =>
        Unsafe.AsRef(in target) = value;

    /// <summary>
    /// Writes through a readonly reference to a local and through a readonly
    /// reference to a view element in a helper.
    /// </summary>
    public static void AsRefKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int local = data[index];
        ref readonly int r = ref local;
        Unsafe.AsRef(in r) += 5;
        WriteIn(in data[index], ReadIn(in local) * 10);
    }

    /// <summary>
    /// Converts a pointer to a view element into a reference.
    /// </summary>
    public static void AsRefPointerKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        void* p = Unsafe.AsPointer(ref data[index]);
        ref int r = ref Unsafe.AsRef<int>(p);
        r = r * 2 + 1;
    }

    /// <summary>
    /// Moves references back by int, nint and nuint offsets, and untyped
    /// pointers back and forward by elements of int.
    /// </summary>
    public static void SubtractKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> source,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        ref int last = ref source[index + 4];
        int k = index.X;
        int a = Unsafe.Subtract(ref last, 4);
        int b = Unsafe.Subtract(ref last, (nint)k);
        int c = Unsafe.Subtract(ref last, (nuint)k + 1);
        int d = *(int*)Unsafe.Subtract<int>(Unsafe.AsPointer(ref last), k + 2);
        int e = *(int*)Unsafe.Add<int>(Unsafe.AsPointer(ref source[0]), k);
        output[index] = a + 10 * b + 100 * c + 1000 * d + 10000 * e;
    }

    private static ref int SubtractBy(ref int r, nint n) => ref Unsafe.Subtract(ref r, n);

    private static ref int SubtractByU(ref int r, nuint n) =>
        ref Unsafe.Subtract(ref r, n);

    private static ref int AddBy(ref int r, nint n) => ref Unsafe.Add(ref r, n);

    private static ref int AddByU(ref int r, nuint n) => ref Unsafe.Add(ref r, n);

    /// <summary>
    /// Moves references by native integers that are not casts of integers
    /// (parameters and results of arithmetic), and back by a nuint that wrapped
    /// around from a negative int, which moves forward.
    /// </summary>
    public static void NativeOffsetKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> source,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int k = index.X;
        int a = SubtractBy(ref source[k + 4], (nint)k);
        int b = SubtractByU(ref source[k + 4], (nuint)(k + 1));
        int c = AddBy(ref source[0], (nint)k);
        int d = AddByU(ref source[0], (nuint)k + 1);
        int e = Unsafe.Subtract(ref source[k], (nuint)~k);
        output[index] = a + 10 * b + 100 * c + 1000 * d + 10000 * e;
    }

    /// <summary>
    /// References to view elements moved back by up to int.MinValue elements,
    /// whose negation overflows on 32 bits. The moved references are not read.
    /// </summary>
    public static void SubtractMinValueKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> data)
    {
        byte* b = (byte*)Unsafe.AsPointer(ref data[index]);
        int m = int.MinValue + (index.X >> 1);
        ref long moved = ref Unsafe.Subtract(ref data[index], m);
        data[index] = (byte*)Unsafe.AsPointer(ref moved) - b;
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

        using (var buffer = stream.Allocate1D(new int[] { 10, 20, 30, 40 }))
        {
            stream.Launch((Index1D)4, index => Kernels.AsRefKernel(index, buffer.View));
            stream.Synchronize();
            foreach (var v in buffer.GetAsArray1D())
                Console.WriteLine(v);
        }
        using (var buffer = stream.Allocate1D(new int[] { 10, 20, 30, 40 }))
        {
            stream.Launch((Index1D)4, index => Kernels.AsRefPointerKernel(index, buffer.View));
            stream.Synchronize();
            foreach (var v in buffer.GetAsArray1D())
                Console.WriteLine(v);
        }
        using (var source = stream.Allocate1D(new int[] { 1, 2, 3, 4, 5, 6, 7, 8 }))
        using (var output = stream.Allocate1D<int>(4))
        {
            stream.Launch((Index1D)4, index => Kernels.SubtractKernel(
                index, source.View, output.View));
            stream.Synchronize();
            foreach (var v in output.GetAsArray1D())
                Console.WriteLine(v);
        }
        using (var source = stream.Allocate1D(new int[] { 1, 2, 3, 4, 5, 6, 7, 8 }))
        using (var output = stream.Allocate1D<int>(4))
        {
            stream.Launch((Index1D)4, index => Kernels.NativeOffsetKernel(
                index, source.View, output.View));
            stream.Synchronize();
            foreach (var v in output.GetAsArray1D())
                Console.WriteLine(v);
        }
        using (var buffer = stream.Allocate1D<long>(4))
        {
            stream.Launch((Index1D)4, index => Kernels.SubtractMinValueKernel(index, buffer.View));
            stream.Synchronize();
            foreach (var v in buffer.GetAsArray1D())
                Console.WriteLine(v);
        }
    }
}
