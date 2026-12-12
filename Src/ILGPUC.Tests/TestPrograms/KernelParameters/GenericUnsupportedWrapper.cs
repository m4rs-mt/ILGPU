// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GenericUnsupportedWrapper.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: GenericUnsupportedWrapper
// Generic methods that launch a kernel method with their T value, an inline
// kernel capturing it and a kernel method with a struct of T, called with a
// delegate type, a class and a struct with a delegate field. The launch sites
// only show T, so the build rejects the five instantiations with ILGPU1103
// instead of failing while compiling the kernels.

using System;
using ILGPU;
using ILGPU.Runtime;

class Box
{
    public int X;
}

struct WithOp
{
    public Func<int, int> Op;
    public int B;
}

struct Holder<T>
{
    public T Value;
    public int B;
}

static class Kernels
{
    public static void GenericKernel<T>(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output, T value, int marker)
    {
        output[0] = value is null ? 0 : 1;
        output[1] = marker;
    }

    public static void HolderKernel<T>(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output, Holder<T> h)
    {
        output[0] = h.Value is null ? 0 : 1;
        output[1] = h.B;
    }
}

static class Program
{
    static void RunKernel<T>(
        AcceleratorStream stream, ArrayView1D<int, Stride1D.Dense> view, T value)
    {
        stream.Launch((Index1D)1, i => Kernels.GenericKernel(i, view, value, 42));
    }

    static void RunInline<T>(
        AcceleratorStream stream, ArrayView1D<int, Stride1D.Dense> view, T value)
    {
        stream.Launch((Index1D)1, i =>
        {
            view[0] = value is null ? 0 : 1;
            view[1] = 42;
        });
    }

    static void RunHolder<T>(
        AcceleratorStream stream, ArrayView1D<int, Stride1D.Dense> view, T value)
    {
        var h = new Holder<T> { Value = value, B = 42 };
        stream.Launch((Index1D)1, i => Kernels.HolderKernel(i, view, h));
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        using var output = stream.Allocate1D<int>(2);
        var view = output.View;

        RunKernel<Func<int, int>>(stream, view, x => x + 1);
        RunKernel(stream, view, new WithOp { Op = x => x + 1, B = 2 });
        RunInline<Func<int, int>>(stream, view, x => x + 1);
        RunInline(stream, view, new Box { X = 5 });
        RunHolder<Func<int, int>>(stream, view, x => x + 1);
        stream.Synchronize();
        var result = output.GetAsArray1D();
        Console.WriteLine($"result {result[0]} {result[1]}");
    }
}
