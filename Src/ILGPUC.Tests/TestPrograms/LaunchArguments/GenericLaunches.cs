// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GenericLaunches.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: int literals passed to float parameters of a generic kernel
// with explicit type arguments, directly, where one of them has the type of
// the type argument, and from a generic wrapper. Each line prints the scaled
// values and the offsets the kernel wrote.
// Expected output: explicit 3 6 offsets 1 1 | wrapper 3 6 offsets 0 0

using System;
using System.Globalization;
using System.Linq;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void ScaleKernel<T>(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> output,
        ArrayView1D<T, Stride1D.Dense> offsets,
        T offset,
        float scale)
        where T : unmanaged
    {
        output[index] = (index + 1) * scale;
        offsets[index] = offset;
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

        using var output = stream.Allocate1D<float>(2);
        var view = output.View;
        using var offsets = stream.Allocate1D<float>(2);
        var offsetView = offsets.View;

        stream.Launch(
            (Index1D)2,
            i => Kernels.ScaleKernel<float>(i, view, offsetView, 1, 3));
        stream.Synchronize();
        Print("explicit", output.GetAsArray1D(), offsets.GetAsArray1D());

        Wrapper(stream, view, offsetView);
        Print("wrapper", output.GetAsArray1D(), offsets.GetAsArray1D());
    }

    static void Wrapper<T>(
        AcceleratorStream stream,
        ArrayView1D<float, Stride1D.Dense> output,
        ArrayView1D<T, Stride1D.Dense> offsets)
        where T : unmanaged
    {
        stream.Launch(
            (Index1D)2,
            i => Kernels.ScaleKernel<T>(i, output, offsets, default, 3));
        stream.Synchronize();
    }

    static void Print(string label, float[] values, float[] offsets) =>
        Console.WriteLine(
            label + " " + Format(values) + " offsets " + Format(offsets));

    static string Format(float[] values) =>
        string.Join(
            " ",
            values.Select(v => v.ToString(CultureInfo.InvariantCulture)));
}
