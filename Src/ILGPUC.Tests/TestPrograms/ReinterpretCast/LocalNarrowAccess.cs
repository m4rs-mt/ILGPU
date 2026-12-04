// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LocalNarrowAccess.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: ReinterpretCast LocalNarrowAccess
// Reads and writes bytes, shorts and ints at every offset of int and long
// locals holding view elements. Metal reads and writes the full local and
// shifts and masks the narrow part out of it or into it. Each kernel runs on
// two values and prints one line per value.
// Expected output (int reads: bytes, sbytes, shorts):
//   120 86 52 18 120 86 52 18 22136 4660
//   239 205 171 137 -17 -51 -85 -119 -12817 -30293
// (int writes: a byte 0xA5 at offsets 0 to 3, a short 0x7EEF at offsets 0 and 2)
//   305419941 305440120 312825464 -1523296648 305430255 2129614456
//   -1985229403 -1985239569 -1985622545 -1515467281 -1985249553 2129645039
// (long reads: bytes, sbytes, shorts, ints)
//   239 205 171 137 103 69 35 1 -17 -51 -85 -119 103 69 35 1 -12817 -30293 17767 291 -1985229329 19088743
//   16 50 84 118 152 186 220 254 16 50 84 118 -104 -70 -36 -2 12816 30292 -17768 -292 1985229328 -19088744
// (long writes: a byte 0xA5 at offsets 0 to 7, a short 0x7EEF at offsets 0 to 6,
// an int at offsets 0 and 4)
//   81985529216486821 81985529216476655 81985529216093679 81985529686248943 81985795504459247 82091082332753391 118577276188872175 -6547313122272883217 81985529216466671 81985529036393967 82048785494822383 9146605679206452719 81985528891978256 8526495041129795055
//   -81985529216486747 -81985529216457456 -81985529211178480 -81985528427957744 -81985473381912048 -82008618960670192 -97466652935572976 -6495111398592073200 -81985529216467217 -81985529072111088 -82051126251998704 9146734532195791376 -81985529216486895 8526495045100253712

using System;
using ILGPU;
using ILGPU.Runtime;

static unsafe class Kernels
{
    public static void IntReadKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int value = input[index];
        byte* bytes = (byte*)&value;
        sbyte* sbytes = (sbyte*)&value;
        short* shorts = (short*)&value;
        int o = index * 10;
        output[o + 0] = bytes[0];
        output[o + 1] = bytes[1];
        output[o + 2] = bytes[2];
        output[o + 3] = bytes[3];
        output[o + 4] = sbytes[0];
        output[o + 5] = sbytes[1];
        output[o + 6] = sbytes[2];
        output[o + 7] = sbytes[3];
        output[o + 8] = shorts[0];
        output[o + 9] = shorts[1];
    }

    public static void IntWriteKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int b0 = input[index], b1 = b0, b2 = b0, b3 = b0, s0 = b0, s1 = b0;
        ((byte*)&b0)[0] = 0xA5;
        ((byte*)&b1)[1] = 0xA5;
        ((byte*)&b2)[2] = 0xA5;
        ((byte*)&b3)[3] = 0xA5;
        ((short*)&s0)[0] = 0x7EEF;
        ((short*)&s1)[1] = 0x7EEF;
        int o = index * 6;
        output[o + 0] = b0;
        output[o + 1] = b1;
        output[o + 2] = b2;
        output[o + 3] = b3;
        output[o + 4] = s0;
        output[o + 5] = s1;
    }

    public static void LongReadKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        long value = input[index];
        byte* bytes = (byte*)&value;
        sbyte* sbytes = (sbyte*)&value;
        short* shorts = (short*)&value;
        int* ints = (int*)&value;
        int o = index * 22;
        output[o + 0] = bytes[0];
        output[o + 1] = bytes[1];
        output[o + 2] = bytes[2];
        output[o + 3] = bytes[3];
        output[o + 4] = bytes[4];
        output[o + 5] = bytes[5];
        output[o + 6] = bytes[6];
        output[o + 7] = bytes[7];
        output[o + 8] = sbytes[0];
        output[o + 9] = sbytes[1];
        output[o + 10] = sbytes[2];
        output[o + 11] = sbytes[3];
        output[o + 12] = sbytes[4];
        output[o + 13] = sbytes[5];
        output[o + 14] = sbytes[6];
        output[o + 15] = sbytes[7];
        output[o + 16] = shorts[0];
        output[o + 17] = shorts[1];
        output[o + 18] = shorts[2];
        output[o + 19] = shorts[3];
        output[o + 20] = ints[0];
        output[o + 21] = ints[1];
    }

    public static void LongWriteKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        long b0 = input[index], b1 = b0, b2 = b0, b3 = b0;
        long b4 = b0, b5 = b0, b6 = b0, b7 = b0;
        long s0 = b0, s1 = b0, s2 = b0, s3 = b0, i0 = b0, i1 = b0;
        ((byte*)&b0)[0] = 0xA5;
        ((byte*)&b1)[1] = 0xA5;
        ((byte*)&b2)[2] = 0xA5;
        ((byte*)&b3)[3] = 0xA5;
        ((byte*)&b4)[4] = 0xA5;
        ((byte*)&b5)[5] = 0xA5;
        ((byte*)&b6)[6] = 0xA5;
        ((byte*)&b7)[7] = 0xA5;
        ((short*)&s0)[0] = 0x7EEF;
        ((short*)&s1)[1] = 0x7EEF;
        ((short*)&s2)[2] = 0x7EEF;
        ((short*)&s3)[3] = 0x7EEF;
        ((int*)&i0)[0] = index + 0x76543210;
        ((int*)&i1)[1] = index + 0x76543210;
        int o = index * 14;
        output[o + 0] = b0;
        output[o + 1] = b1;
        output[o + 2] = b2;
        output[o + 3] = b3;
        output[o + 4] = b4;
        output[o + 5] = b5;
        output[o + 6] = b6;
        output[o + 7] = b7;
        output[o + 8] = s0;
        output[o + 9] = s1;
        output[o + 10] = s2;
        output[o + 11] = s3;
        output[o + 12] = i0;
        output[o + 13] = i1;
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

        int[] ints = [0x12345678, unchecked((int)0x89ABCDEF)];
        long[] longs = [0x0123456789ABCDEF, unchecked((long)0xFEDCBA9876543210)];
        using var intInput = stream.Allocate1D(ints);
        using var longInput = stream.Allocate1D(longs);
        using var intReads = stream.Allocate1D<int>(20);
        using var intWrites = stream.Allocate1D<int>(12);
        using var longReads = stream.Allocate1D<long>(44);
        using var longWrites = stream.Allocate1D<long>(28);
        stream.Launch((Index1D)2, index => Kernels.IntReadKernel(index, intInput.View, intReads.View));
        stream.Launch((Index1D)2, index => Kernels.IntWriteKernel(index, intInput.View, intWrites.View));
        stream.Launch((Index1D)2, index => Kernels.LongReadKernel(index, longInput.View, longReads.View));
        stream.Launch((Index1D)2, index => Kernels.LongWriteKernel(index, longInput.View, longWrites.View));
        stream.Synchronize();

        Print(intReads.GetAsArray1D(), 10);
        Print(intWrites.GetAsArray1D(), 6);
        Print(longReads.GetAsArray1D(), 22);
        Print(longWrites.GetAsArray1D(), 14);
    }
}
