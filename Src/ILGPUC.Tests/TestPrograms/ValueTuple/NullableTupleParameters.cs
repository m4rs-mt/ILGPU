// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NullableTupleParameters.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: ValueTuple NullableTupleParameters
// A kernel reads kernel parameters of tuples holding Nullable<T> values, such as
// (byte, int?), with and without values, and of a structure holding a
// Nullable<T> value, also from tuple literals of int values, such as (31, 32) for
// a (byte, int?) tuple. The runtime lays out a Nullable<T> as a boolean followed
// by the value and reorders the fields of tuples by size.
// Expected output: the fields the kernel read.

using System;
using ILGPU;
using ILGPU.Runtime;

struct Pair { public int A; public long B; }

struct WithNullable { public byte A; public long? B; public short C; }

static class Kernels
{
    public static void ParameterKernel(
        Index1D index,
        ArrayView<long> output,
        (byte, int?) small,
        (short, long?) wide,
        (byte, Pair?) pair,
        WithNullable holder)
    {
        output[0] = small.Item1;
        output[1] = small.Item2 ?? -1;
        output[2] = wide.Item1;
        output[3] = wide.Item2 ?? -2;
        output[4] = pair.Item1;
        output[5] = pair.Item2.HasValue ? pair.Item2.GetValueOrDefault().B : -3;
        output[6] = holder.A;
        output[7] = holder.B ?? -4;
        output[8] = holder.C;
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
        using var output = stream.Allocate1D<long>(9);

        (byte, int?) small = (11, 12);
        (short, long?) wide = (13, null);
        (byte, Pair?) pair = (15, new Pair { A = 16, B = 17L << 35 });
        var holder = new WithNullable { A = 18, B = 19L << 33, C = 20 };
        stream.Launch((Index1D)1, index => Kernels.ParameterKernel(index, output.View, small, wide, pair, holder));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", output.GetAsArray1D()));

        small = (21, null);
        wide = (23, 24L << 34);
        pair = (25, null);
        holder = new WithNullable { A = 28, B = null, C = 30 };
        stream.Launch((Index1D)1, index => Kernels.ParameterKernel(index, output.View, small, wide, pair, holder));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", output.GetAsArray1D()));

        stream.Launch((Index1D)1, index => Kernels.ParameterKernel(index, output.View, (31, 32), (33, 34), (35, null), new WithNullable { A = 38, B = 39, C = 40 }));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", output.GetAsArray1D()));
    }
}
