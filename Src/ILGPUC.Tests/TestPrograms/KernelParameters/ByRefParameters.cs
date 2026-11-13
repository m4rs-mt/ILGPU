// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ByRefParameters.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ByRefParameters
// Kernel methods with in, ref readonly, ref and out parameters, called by
// launch lambdas. Kernel arguments are copied by value, so the build rejects
// each of the four launches with ILGPU1103.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void InKernel(
        Index1D index, ArrayView1D<float, Stride1D.Dense> output, in float value) =>
        output[0] = value;

    public static void RefReadOnlyKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> output,
        ref readonly float value) =>
        output[0] = value;

    public static void RefKernel(
        Index1D index, ArrayView1D<float, Stride1D.Dense> output, ref float value) =>
        output[0] = value;

    public static void OutKernel(
        Index1D index, ArrayView1D<float, Stride1D.Dense> output, out float value)
    {
        value = 5;
        output[0] = 5;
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
        using var output = stream.Allocate1D<float>(1);
        var view = output.View;

        float four = 4;
        stream.Launch((Index1D)1, i => Kernels.InKernel(i, view, in four));
        stream.Launch((Index1D)1, i => Kernels.RefReadOnlyKernel(i, view, in four));
        stream.Launch((Index1D)1, i => Kernels.RefKernel(i, view, ref four));
        stream.Launch((Index1D)1, i => Kernels.OutKernel(i, view, out four));
        stream.Synchronize();
        Console.WriteLine($"byref {output.GetAsArray1D()[0]}");
    }
}
