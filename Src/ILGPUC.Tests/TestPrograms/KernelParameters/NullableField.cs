// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NullableField.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: NullableField
// Structs with an int? field passed to kernel methods and captured by an inline
// kernel, which the GPU launchers pass like other values. The CPU launcher
// cannot access the fields of Nullable<T>, so the CPU build fails with ILGPU1200.

using System;
using ILGPU;
using ILGPU.Runtime;

struct Holder
{
    public int? Value;
    public int B;
}

struct Generic<T>
{
    public T Value;
    public int B;
}

static class Kernels
{
    public static void HolderKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output, Holder h)
    {
        output[0] = h.Value.HasValue ? 1 : 0;
        output[1] = h.Value.GetValueOrDefault() + h.B;
    }

    public static void GenericKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output, Generic<int?> g)
    {
        output[0] = g.Value.HasValue ? 1 : 0;
        output[1] = g.Value.GetValueOrDefault() + g.B;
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
        using var output = stream.Allocate1D<int>(2);
        var view = output.View;

        var h = new Holder { Value = 3, B = 10 };
        stream.Launch((Index1D)1, i => Kernels.HolderKernel(i, view, h));
        stream.Launch((Index1D)1, i => view[0] = h.Value.GetValueOrDefault());
        var g = new Generic<int?> { Value = 3, B = 10 };
        stream.Launch((Index1D)1, i => Kernels.GenericKernel(i, view, g));
        stream.Synchronize();
        var result = output.GetAsArray1D();
        Console.WriteLine($"result {result[0]} {result[1]}");
    }
}
