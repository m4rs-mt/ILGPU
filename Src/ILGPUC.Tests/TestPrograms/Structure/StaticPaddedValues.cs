// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StaticPaddedValues.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: Structure StaticPaddedValues
// A kernel reads static readonly values whose kernel types hold padding fields:
// a structure holding a fixed buffer, whose elements behind the first one are
// held as padding fields, tuples that the runtime pads in front of their nested
// tuples, a structure holding an explicitly sized structure and a generic
// structure holding a tuple.
// Expected output: the fields of the values, the values .NET reads.

using System;
using System.Runtime.InteropServices;
using ILGPU;
using ILGPU.Runtime;

unsafe struct FixedHolder { public fixed int Buffer[4]; public int Tail; }

[StructLayout(LayoutKind.Sequential, Size = 16)]
struct Sized16 { public int A; }

struct SizedHolder { public byte B; public Sized16 E; public short C; }

struct Generic<T> { public int A; public T Value; }

static unsafe class Kernels
{
    static readonly FixedHolder Fixed = MakeFixed();
    static readonly (byte, (byte, byte, byte)) Bytes = (1, (2, 3, 4));
    static readonly (bool, (int, int), short) Mixed = (true, (5, 6), 120);
    static readonly SizedHolder Sized = new() { B = 7, E = new Sized16 { A = 8 }, C = 9 };
    static readonly Generic<(int, int)> Pair = new() { A = 10, Value = (11, 12) };

    static FixedHolder MakeFixed()
    {
        var value = new FixedHolder { Tail = 9 };
        for (int i = 0; i < 4; ++i)
            value.Buffer[i] = i + 1;
        return value;
    }

    public static void StaticKernel(Index1D index, ArrayView<int> output)
    {
        var f = Fixed;
        output[0] = f.Buffer[0];
        output[1] = f.Buffer[1];
        output[2] = f.Buffer[2];
        output[3] = f.Buffer[3];
        output[4] = f.Tail;
        output[5] = Bytes.Item1;
        output[6] = Bytes.Item2.Item1;
        output[7] = Bytes.Item2.Item3;
        output[8] = Mixed.Item1 ? 1 : 0;
        output[9] = Mixed.Item2.Item2;
        output[10] = Mixed.Item3;
        output[11] = Sized.B;
        output[12] = Sized.E.A;
        output[13] = Sized.C;
        output[14] = Pair.A;
        output[15] = Pair.Value.Item2;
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

        using var output = stream.Allocate1D<int>(16);
        stream.Launch((Index1D)1, index => Kernels.StaticKernel(index, output.View));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", output.GetAsArray1D()));
    }
}
