// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: UnsafeMembers.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: PointerArithmetic UnsafeMembers
// Kernels move references by bytes with Unsafe.AddByteOffset and
// Unsafe.SubtractByteOffset, also by negative offsets and into the halves of an int,
// compare references with Unsafe.AreSame, and leave a local uninitialized with
// Unsafe.SkipInit before writing it. The byte offsets are also applied to shared
// memory, to a local array and to an int local, which keeps their address spaces.
// Expected output: 54321 65432 76543 87654, 17 27 37 47, 131079 196615 262151 327687,
// 13 5 13 5, 10 23 36 49, 11 22 33 44, 9900200 9901211 9902222 9903233,
// 65541 131077 196613 262149

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    /// <summary>
    /// Moves references forward and back by nint and nuint byte offsets.
    /// </summary>
    public static void ByteOffsetKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> source,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        ref int first = ref source[0];
        ref int last = ref source[index + 4];
        int k = index.X;
        int a = Unsafe.AddByteOffset(ref first, (nint)(4 * k));
        int b = Unsafe.AddByteOffset(ref first, (nuint)(4 * k + 4));
        int c = Unsafe.SubtractByteOffset(ref last, (nint)8);
        int d = Unsafe.SubtractByteOffset(ref last, (nuint)4);
        int e = Unsafe.SubtractByteOffset(ref first, (nint)(-4 * (k + 4)));
        output[index] = a + 10 * b + 100 * c + 1000 * d + 10000 * e;
    }

    /// <summary>
    /// Reads and writes the halves of an int through references moved by two
    /// bytes.
    /// </summary>
    public static void HalfWordKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        ref short low = ref Unsafe.As<int, short>(ref data[index]);
        ref short high = ref Unsafe.AddByteOffset(ref low, (nint)2);
        int h = high;
        int l = Unsafe.SubtractByteOffset(ref high, (nuint)2);
        high = (short)(h + 1);
        output[index] = 10 * h + l;
    }

    /// <summary>
    /// Moves references into shared memory by byte offsets, reads and writes
    /// through them (in groups of up to 1024 threads).
    /// </summary>
    public static void SharedByteOffsetKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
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
        output[index] = shared[g] + b;
    }

    /// <summary>
    /// Moves references into a local array by byte offsets, reads and writes
    /// through them.
    /// </summary>
    public static void LocalByteOffsetKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[4];
        for (int i = 0; i < 4; ++i)
            local[i] = index.X * 10 + i;
        ref int first = ref local[0];
        int a = Unsafe.AddByteOffset(ref first, (nint)(4 * (index.X & 3)));
        int b = Unsafe.SubtractByteOffset(ref local[3], (nint)4);
        Unsafe.AddByteOffset(ref first, (nuint)4) = 99;
        output[index] = a + 100 * b + 100000 * local[1];
    }

    /// <summary>
    /// Writes the upper half of an int local through a reference moved by two
    /// bytes.
    /// </summary>
    public static void LocalHalfWordKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int value = 5;
        ref short low = ref Unsafe.As<int, short>(ref value);
        Unsafe.AddByteOffset(ref low, (nint)2) = (short)(index.X + 1);
        output[index] = value;
    }

    /// <summary>
    /// Compares references to view elements.
    /// </summary>
    public static void AreSameKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int k = index.X;
        int result = Unsafe.AreSame(ref data[k], ref data[k]) ? 1 : 0;
        if (Unsafe.AreSame(ref data[k], ref data[k ^ 1]))
            result += 2;
        if (Unsafe.AreSame(ref Unsafe.Add(ref data[0], k), ref data[k]))
            result += 4;
        if (Unsafe.AreSame(ref data[k & ~1], ref data[k]))
            result += 8;
        output[index] = result;
    }

    /// <summary>
    /// Writes a local that Unsafe.SkipInit left uninitialized.
    /// </summary>
    public static void SkipInitKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        Unsafe.SkipInit(out int value);
        value = index.X * 3;
        data[index] += value;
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

        using (var source = stream.Allocate1D(new int[] { 1, 2, 3, 4, 5, 6, 7, 8 }))
        using (var output = stream.Allocate1D<int>(4))
        {
            stream.Launch((Index1D)4, index => Kernels.ByteOffsetKernel(
                index, source.View, output.View));
            stream.Synchronize();
            foreach (var v in output.GetAsArray1D())
                Console.WriteLine(v);
        }
        using (var data = stream.Allocate1D(new int[] { 65543, 131079, 196615, 262151 }))
        using (var output = stream.Allocate1D<int>(4))
        {
            stream.Launch((Index1D)4, index => Kernels.HalfWordKernel(
                index, data.View, output.View));
            stream.Synchronize();
            foreach (var v in output.GetAsArray1D())
                Console.WriteLine(v);
            foreach (var v in data.GetAsArray1D())
                Console.WriteLine(v);
        }
        using (var data = stream.Allocate1D<int>(4))
        using (var output = stream.Allocate1D<int>(4))
        {
            stream.Launch((Index1D)4, index => Kernels.AreSameKernel(
                index, data.View, output.View));
            stream.Synchronize();
            foreach (var v in output.GetAsArray1D())
                Console.WriteLine(v);
        }
        using (var data = stream.Allocate1D(new int[] { 10, 20, 30, 40 }))
        {
            stream.Launch((Index1D)4, index => Kernels.SkipInitKernel(index, data.View));
            stream.Synchronize();
            foreach (var v in data.GetAsArray1D())
                Console.WriteLine(v);
        }
        using (var output = stream.Allocate1D<int>(4))
        {
            stream.Launch((Index1D)4, index => Kernels.SharedByteOffsetKernel(
                index, output.View));
            stream.Synchronize();
            foreach (var v in output.GetAsArray1D())
                Console.WriteLine(v);
        }
        using (var output = stream.Allocate1D<int>(4))
        {
            stream.Launch((Index1D)4, index => Kernels.LocalByteOffsetKernel(
                index, output.View));
            stream.Synchronize();
            foreach (var v in output.GetAsArray1D())
                Console.WriteLine(v);
        }
        using (var output = stream.Allocate1D<int>(4))
        {
            stream.Launch((Index1D)4, index => Kernels.LocalHalfWordKernel(
                index, output.View));
            stream.Synchronize();
            foreach (var v in output.GetAsArray1D())
                Console.WriteLine(v);
        }
    }
}
