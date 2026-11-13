// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ImplicitFloat64Conversions.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: kernel arguments that convert implicitly to double kernel
// parameters at the launch site. Each line prints the name of a parameter and
// the value the kernel received.
// Expected output: intToDouble 3, floatToDouble 2.5, longToDouble -7

using System;
using System.Globalization;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void DoubleKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> output,
        double intToDouble,
        double floatToDouble,
        double longToDouble)
    {
        output[0] = intToDouble;
        output[1] = floatToDouble;
        output[2] = longToDouble;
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

        using var output = stream.Allocate1D<double>(3);
        var view = output.View;
        long minusSeven = -7;
        stream.Launch(
            (Index1D)1,
            i => Kernels.DoubleKernel(i, view, 3, 2.5f, minusSeven));
        stream.Synchronize();

        var values = output.GetAsArray1D();
        string[] names = ["intToDouble", "floatToDouble", "longToDouble"];
        for (int i = 0; i < names.Length; ++i)
        {
            Console.WriteLine(
                names[i] + " " + values[i].ToString(CultureInfo.InvariantCulture));
        }
    }
}
