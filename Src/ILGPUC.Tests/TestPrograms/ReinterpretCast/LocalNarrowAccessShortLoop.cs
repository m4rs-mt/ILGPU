// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LocalNarrowAccessShortLoop.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: ReinterpretCast LocalNarrowAccessShortLoop
// Narrow accesses of locals that Metal widens to the whole local:
// - ShortKernel: bytes of short locals, which Metal reads and writes as
//   16-bit values.
// - LoopKernel: a byte store through a pointer that moves from one int local
//   to another in a loop whose number of iterations depends on the input,
//   which Metal stores through a volatile pointer.
// Each kernel runs on two values and prints one line per value.
// Expected output (short: bytes, sbytes, the short with its byte 0 and with its
// byte 1 set to 0xA5)
//   52 18 52 18 4773 -23244
//   171 137 -85 -119 -30299 -23125
// (loop: the two locals after the loop)
//   305419776 305419897
//   -1985229568 -1985229520

using System;
using ILGPU;
using ILGPU.Runtime;

static unsafe class Kernels
{
    public static void ShortKernel(
        Index1D index,
        ArrayView1D<short, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        short value = input[index];
        short low = value, high = value;
        byte* bytes = (byte*)&value;
        sbyte* sbytes = (sbyte*)&value;
        ((byte*)&low)[0] = 0xA5;
        ((byte*)&high)[1] = 0xA5;
        int o = index * 6;
        output[o + 0] = bytes[0];
        output[o + 1] = bytes[1];
        output[o + 2] = sbytes[0];
        output[o + 3] = sbytes[1];
        output[o + 4] = low;
        output[o + 5] = high;
    }

    public static void LoopKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int first = input[index];
        int second = first + 1;
        int* current = &first;
        int count = (input[index] & 3) + 1;
        for (int i = 0; i < count; ++i)
        {
            *(byte*)current = (byte)(0x10 * i);
            current = &second;
        }
        output[index * 2] = first;
        output[index * 2 + 1] = second;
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

        short[] shorts = [0x1234, unchecked((short)0x89AB)];
        int[] ints = [0x12345678, unchecked((int)0x89ABCDEF)];
        using var shortInput = stream.Allocate1D(shorts);
        using var intInput = stream.Allocate1D(ints);
        using var shortOutput = stream.Allocate1D<int>(12);
        using var loopOutput = stream.Allocate1D<int>(4);
        stream.Launch((Index1D)2, index => Kernels.ShortKernel(index, shortInput.View, shortOutput.View));
        stream.Launch((Index1D)2, index => Kernels.LoopKernel(index, intInput.View, loopOutput.View));
        stream.Synchronize();

        Print(shortOutput.GetAsArray1D(), 6);
        Print(loopOutput.GetAsArray1D(), 2);
    }
}
