// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LocalNarrowAccessIndirect.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: ReinterpretCast LocalNarrowAccessIndirect
// Narrow accesses of locals that Metal must not or may widen to the type of a
// pointer it cannot trace back to the local:
// - HelperKernel: helpers that are not inlined read and write a byte through
//   an int* or a byte* parameter. The callers pass int pointers at unaligned
//   byte offsets of a long local, where an int would reach past the end of
//   the local, at an aligned offset, to an int local and to a short local.
//   Metal widened the byte store through the int* parameter to a misaligned
//   int read-modify-write and lost the store at offset 6. The kernel also
//   writes a byte of an int field of a structure pointer at offset 5.
// - ArrayKernel: bytes and shorts of the elements of a local int array at
//   constant and variable indices.
// Each kernel runs on two values and prints one line per value.
// Expected output (helpers: the long, the int, a byte of the short, the byte
// at offset 7 of the long):
//   97456464971146735 19088759 171 1
//   -118716317148338928 -19088777 84 254
// (array: the elements after the writes, then the bytes and shorts read)
//   -1523296648 2023099426 322262800 165 16 22136 4917
//   -1515467503 2023135157 -1968386320 165 17 -26699 -30036

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

struct NarrowPair
{
    public int A;
    public int B;
}

static unsafe class Kernels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void SetByte(int* pointer, byte value) => *(byte*)pointer = value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int ByteOf(int* pointer) => *(byte*)pointer;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void SetBytePointer(byte* pointer, byte value) => *pointer = value;

    public static void HelperKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> data,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        long value = data[index];
        int small = (int)(value >> 32);
        short tiny = (short)(value >> 16);
        byte* bytes = (byte*)&value;
        SetByte((int*)(bytes + 1), 0xA5);
        SetByte((int*)(bytes + 6), 0x5A);
        SetByte((int*)(bytes + 4), 0x23);
        SetBytePointer(bytes + 3, 0x77);
        *(byte*)&((NarrowPair*)(bytes + 5))->A = 0x3C;
        SetByte(&small, 0x77);
        int o = index * 4;
        output[o + 0] = value;
        output[o + 1] = small;
        output[o + 2] = ByteOf((int*)&tiny);
        output[o + 3] = ByteOf((int*)(bytes + 7));
    }

    public static void ArrayKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] values = new int[3];
        values[0] = data[index];
        values[1] = data[index] ^ 0x5A5A5A5A;
        values[2] = data[index] + 0x01010101;
        int k = (index + 2) % 3;
        Unsafe.Add(ref Unsafe.As<int, byte>(ref values[0]), 3) = 0xA5;
        Unsafe.As<int, byte>(ref values[k]) = (byte)(0x10 + index.X);
        Unsafe.Add(ref Unsafe.As<int, short>(ref values[1]), 1) = 0x7896;
        int o = index * 7;
        output[o + 0] = values[0];
        output[o + 1] = values[1];
        output[o + 2] = values[2];
        output[o + 3] = Unsafe.Add(ref Unsafe.As<int, byte>(ref values[0]), 3);
        output[o + 4] = Unsafe.As<int, byte>(ref values[k]);
        output[o + 5] = Unsafe.As<int, short>(ref values[(k + 1) % 3]);
        output[o + 6] = Unsafe.Add(ref Unsafe.As<int, short>(ref values[2]), 1);
    }
}

static class Program
{
    static void Print<T>(T[] values, int count) where T : struct
    {
        for (int i = 0; i < values.Length; i += count)
            Console.WriteLine(string.Join(" ", values[i..(i + count)]));
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        long[] longs = [0x0123456789ABCDEF, unchecked((long)0xFEDCBA9876543210)];
        int[] ints = [0x12345678, unchecked((int)0x89ABCDEF)];
        using var longInput = stream.Allocate1D(longs);
        using var intInput = stream.Allocate1D(ints);
        using var helpers = stream.Allocate1D<long>(8);
        using var arrays = stream.Allocate1D<int>(14);
        stream.Launch((Index1D)2, index => Kernels.HelperKernel(index, longInput.View, helpers.View));
        stream.Launch((Index1D)2, index => Kernels.ArrayKernel(index, intInput.View, arrays.View));
        stream.Synchronize();

        Print(helpers.GetAsArray1D(), 4);
        Print(arrays.GetAsArray1D(), 7);
    }
}
