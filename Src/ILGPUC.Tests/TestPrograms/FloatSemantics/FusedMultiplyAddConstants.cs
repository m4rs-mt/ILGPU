// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FusedMultiplyAddConstants.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: FusedMultiplyAddConstants
// MathF.FusedMultiplyAdd with constant factors, and with three constants, rounds once
// like the fma functions of the GPU backends and the host: 0.1f * 3 + (-0.3f) is
// -7.45058e-9 with one rounding, while the product rounded first gives 0.
// Expected output: -1308622848 (the bits of the result) twice.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void FusedMultiplyAddConstantsKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> c,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        // Constant factors and a runtime addend, and three constants
        output[0] = (int)Interop.FloatAsInt(MathF.FusedMultiplyAdd(0.1f, 3.0f, c[0]));
        output[1] = (int)Interop.FloatAsInt(MathF.FusedMultiplyAdd(0.1f, 3.0f, -0.3f));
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

        using var c = stream.Allocate1D(new[] { -0.3f });
        using var output = stream.Allocate1D<int>(2);
        stream.Launch(
            (Index1D)1,
            index => Kernels.FusedMultiplyAddConstantsKernel(index, c.View, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}
