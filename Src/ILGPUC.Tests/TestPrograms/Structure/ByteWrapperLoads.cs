// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ByteWrapperLoads.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ByteWrapperLoads
// User structures that wrap a single unsigned small integer (byte, ushort or char, also
// nested) have the IR type of that integer. Loading such a value and widening it, here
// through conversion operators, copies of locals and local array elements, must
// zero-extend the values above the signed range of the type, while the wrapper of a
// signed byte keeps its sign. The helpers are not inlined, so that the wrappers are
// loaded from parameters and locals; without the zero-extension of the wrappers, every
// row above the signed range of its type is negative. The results are compared with
// the host's.
// Expected output:
//   mismatches 0

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

struct ByteBox
{
    public byte Value;

    public static implicit operator int(ByteBox box) => box.Value;
}

struct UShortBox
{
    public ushort Value;

    public static implicit operator int(UShortBox box) => box.Value;
}

struct CharBox
{
    public char Value;

    public static implicit operator int(CharBox box) => box.Value;
}

struct NestedBox
{
    public ByteBox Inner;

    public static implicit operator int(NestedBox box) => box.Inner;
}

struct SByteBox
{
    public sbyte Value;

    public static implicit operator int(SByteBox box) => box.Value;
}

static class Kernels
{
    public const int Rows = 11;

    // Passing the local by reference keeps it in memory, so that every load of
    // it reads the byte from there
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int ReadByRef(ref ByteBox box) => box.Value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Widen(ByteBox box) => box;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static long WidenToLong(ByteBox box) => box;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int WidenNested(NestedBox box) => box;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int WidenCopy(ByteBox box)
    {
        ByteBox copy = box;
        return copy;
    }

    public static void WrapperKernel(
        Index1D index, ArrayView1D<long, Stride1D.Dense> results)
    {
        int offset = index * Rows;
        ByteBox box = new ByteBox { Value = (byte)(200 + index.X) };
        results[offset + 0] = Widen(box);
        results[offset + 1] = WidenToLong(box);
        results[offset + 2] = WidenNested(new NestedBox { Inner = box });
        results[offset + 3] = WidenCopy(box);
        ByteBox[] array = new ByteBox[2];
        array[1] = box;
        results[offset + 4] = array[1];
        results[offset + 5] = (int)(uint)(int)box;
        results[offset + 6] = new UShortBox { Value = (ushort)(40000 + index.X) };
        results[offset + 7] = new CharBox { Value = (char)(50000 + index.X) };
        results[offset + 8] = new SByteBox { Value = (sbyte)(-56 - index.X) };
        results[offset + 9] = (int)box + 1;
        results[offset + 10] = ReadByRef(ref box);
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

        const int Threads = 3;
        using var results = stream.Allocate1D<long>(Threads * Kernels.Rows);
        stream.Launch(
            (Index1D)Threads,
            index => Kernels.WrapperKernel(index, results.View));
        stream.Synchronize();

        var values = results.GetAsArray1D();
        int mismatches = 0;
        for (int k = 0; k < Threads; ++k)
        {
            long[] expected =
            [
                200 + k, 200 + k, 200 + k, 200 + k, 200 + k, 200 + k,
                40000 + k, 50000 + k, -56 - k, 201 + k, 200 + k,
            ];
            for (int j = 0; j < Kernels.Rows; ++j)
            {
                if (values[k * Kernels.Rows + j] != expected[j])
                {
                    Console.WriteLine(
                        $"index {k} row {j}: {values[k * Kernels.Rows + j]}, " +
                        $"expected {expected[j]}");
                    ++mismatches;
                }
            }
        }
        Console.WriteLine($"mismatches {mismatches}");
    }
}
