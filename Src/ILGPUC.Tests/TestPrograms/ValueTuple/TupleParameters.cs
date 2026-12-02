// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: TupleParameters.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: ValueTuple TupleParameters
// A kernel reads kernel parameters of tuples whose fields the runtime reorders by
// size, such as (int, long), whose long comes first, of a long tuple whose Rest
// tuple is reordered, of a structure holding such a tuple, and of structures
// holding views next to padded and reordered tuples, which are passed field by
// field. A second kernel writes through the views of these structures.
// Expected output: the fields the kernel read, then the values written through
// the views.

using System;
using ILGPU;
using ILGPU.Runtime;

struct WithReordered { public byte A; public (int, long) T; public short B; }

struct WithView { public ArrayView<int> V; public (int, (int, int)) T; public int B; }

struct WithViewReordered { public int A; public (int, int) P; public ArrayView<long> V; public (byte, short, long, byte) T; public byte B; }

static class Kernels
{
    public static void ParameterKernel(
        Index1D index,
        (int, long) pair,
        (byte, short, long, byte) quad,
        (byte, int, int, int, int, int, int, long, short) longTuple,
        WithReordered nested,
        WithView withView,
        WithViewReordered withViewReordered,
        ArrayView<long> output)
    {
        output[0] = pair.Item1;
        output[1] = pair.Item2;
        output[2] = quad.Item1;
        output[3] = quad.Item2;
        output[4] = quad.Item3;
        output[5] = quad.Item4;
        output[6] = longTuple.Item1;
        output[7] = longTuple.Item7;
        output[8] = longTuple.Item8;
        output[9] = longTuple.Item9;
        output[10] = nested.A;
        output[11] = nested.T.Item1;
        output[12] = nested.T.Item2;
        output[13] = nested.B;
        output[14] = withView.V[1];
        output[15] = withView.T.Item1;
        output[16] = withView.T.Item2.Item1;
        output[17] = withView.T.Item2.Item2;
        output[18] = withView.B;
        output[19] = withViewReordered.A;
        output[20] = withViewReordered.P.Item1;
        output[21] = withViewReordered.P.Item2;
        output[22] = withViewReordered.V[0];
        output[23] = withViewReordered.T.Item1;
        output[24] = withViewReordered.T.Item2;
        output[25] = withViewReordered.T.Item3;
        output[26] = withViewReordered.T.Item4;
        output[27] = withViewReordered.B;
    }

    public static void ViewWriteKernel(
        Index1D index,
        WithView withView,
        WithViewReordered withViewReordered)
    {
        withView.V[index] = withView.T.Item2.Item2 * 10 + withView.B + index;
        withViewReordered.V[index] = withViewReordered.T.Item3 + withViewReordered.P.Item2 * 100 + index;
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

        using var ints = stream.Allocate1D<int>(2);
        using var longs = stream.Allocate1D<long>(2);
        using var output = stream.Allocate1D<long>(28);
        ints.View.CopyFromCPU(stream, new[] { 31, 32 });
        longs.View.CopyFromCPU(stream, new[] { 41L << 33, 42L });

        var pair = (11, 12L << 40);
        var quad = ((byte)13, (short)14, 15L << 35, (byte)16);
        var longTuple = ((byte)17, 18, 19, 20, 21, 22, 23, 24L << 36, (short)25);
        var nested = new WithReordered { A = 26, T = (27, 28L << 37), B = 29 };
        var withView = new WithView { V = ints.View, T = (33, (34, 35)), B = 36 };
        var withViewReordered = new WithViewReordered
        {
            A = 43,
            P = (44, 45),
            V = longs.View,
            T = (46, 47, 48L << 39, 49),
            B = 50,
        };
        stream.Launch((Index1D)1, index => Kernels.ParameterKernel(
            index, pair, quad, longTuple, nested, withView, withViewReordered, output.View));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", output.GetAsArray1D()));

        stream.Launch((Index1D)2, index => Kernels.ViewWriteKernel(index, withView, withViewReordered));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", ints.GetAsArray1D()));
        Console.WriteLine(string.Join(" ", longs.GetAsArray1D()));
    }
}
