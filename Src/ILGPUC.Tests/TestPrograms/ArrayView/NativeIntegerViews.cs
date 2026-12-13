// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NativeIntegerViews.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: NativeIntegerViews
// A kernel computes with nint and nuint values loaded from dense views and an
// ArrayView<nint>, including values beyond 32 bits, shifts, an unsigned
// division and IntPtr.Size, and stores the results back. A second view
// parameter of nint is not used.
// Expected output: the values .NET computes for the same code, interleaved
// per index as nuint result, nint result.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void NativeIntegerKernel(
        Index1D index,
        ArrayView1D<nint, Stride1D.Dense> signedInput,
        ArrayView1D<nuint, Stride1D.Dense> unsignedData,
        ArrayView<nint> signedOutput,
        ArrayView1D<nint, Stride1D.Dense> unused)
    {
        nint x = signedInput[index] * 3 - index.X;
        nuint y = unsignedData[index] + (nuint)x;
        nint shifted = x << 40;
        signedOutput[index] = x + (nint)y + (shifted >> 38);
        unsignedData[index] = y / 2 + (nuint)IntPtr.Size;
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

        using var signedInput = stream.Allocate1D<nint>(4);
        using var unsignedData = stream.Allocate1D<nuint>(4);
        using var signedOutput = stream.Allocate1D<nint>(4);
        using var unused = stream.Allocate1D<nint>(4);
        signedInput.View.CopyFromCPU(stream, new nint[] { 1, -2, 3, (nint)(1L << 33) });
        unsignedData.View.CopyFromCPU(stream, new nuint[] { 10, 20, 30, 40 });
        stream.Launch((Index1D)4, index => Kernels.NativeIntegerKernel(
            index, signedInput.View, unsignedData.View, signedOutput.View, unused.View));
        stream.Synchronize();

        var unsignedResults = unsignedData.GetAsArray1D();
        var signedResults = signedOutput.GetAsArray1D();
        for (int i = 0; i < 4; i++)
        {
            Console.WriteLine(unsignedResults[i]);
            Console.WriteLine(signedResults[i]);
        }
    }
}
