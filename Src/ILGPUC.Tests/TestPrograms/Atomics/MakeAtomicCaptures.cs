// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MakeAtomicCaptures.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: MakeAtomicCaptures
// Custom atomics built with Atomic.MakeAtomic whose operations capture variables: a
// kernel parameter, locals (one assigned after the lambda was created, one that
// differs per thread), a struct, a view and several variables at once. Four threads
// apply each operation to a slot that starts at 1, with k = 3 and weights = { 5, 7 }.
// Expected output: 25 33 29 41 57 11 49

using System;
using ILGPU;
using ILGPU.Runtime;

struct Scale
{
    public int Factor;
    public int Bias;
}

static class Kernels
{
    static int CompareExchange(ref int target, int compare, int value) =>
        Atomic.CompareExchange(ref target, compare, value);

    // 1 + 4 * (2 * 3)
    public static void MakeAtomicCaptureParameterKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int k)
    {
        Atomic.MakeAtomic(
            ref data[0],
            2,
            (current, value) => current + value * k,
            (ref int target, int compare, int value) =>
                Atomic.CompareExchange(ref target, compare, value));
    }

    // 1 + 4 * (2 * (3 + 1)), and 1 + 4 * (2 * 3 + 1) with the factor assigned after
    // the lambda was created
    public static void MakeAtomicCaptureLocalKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int k)
    {
        int scale = k + 1;
        Atomic.MakeAtomic(
            ref data[0],
            2,
            (current, value) => current + value * scale,
            CompareExchange);

        int factor = 0;
        MakeAtomicOperation<int> operation =
            (current, value) => current + value * factor + 1;
        factor = k;
        Atomic.MakeAtomic(ref data[1], 2, operation, CompareExchange);
    }

    // 1 + 4 * (2 * 3 + 4)
    public static void MakeAtomicCaptureStructKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int k)
    {
        var scale = new Scale { Factor = k, Bias = 4 };
        Atomic.MakeAtomic(
            ref data[0],
            2,
            (current, value) => current + value * scale.Factor + scale.Bias,
            CompareExchange);
    }

    // 1 + 4 * (2 * 7)
    public static void MakeAtomicCaptureViewKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> weights)
    {
        Atomic.MakeAtomic(
            ref data[0],
            2,
            (current, value) => current + value * weights[1],
            CompareExchange);
    }

    // 1 + (1 + 0) + (1 + 1) + (1 + 2) + (1 + 3)
    public static void MakeAtomicCapturePerThreadKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int lane = index;
        Atomic.MakeAtomic(
            ref data[0],
            1,
            (current, value) => current + value + lane,
            CompareExchange);
    }

    // 1 + 4 * (2 * 3 + 5 + (3 - 2))
    public static void MakeAtomicCaptureSeveralKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> weights,
        int k)
    {
        int bias = k - 2;
        Atomic.MakeAtomic(
            ref data[0],
            2,
            (current, value) => current + value * k + weights[0] + bias,
            CompareExchange);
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

        const int k = 3;
        using var data = stream.Allocate1D(new int[] { 1, 1, 1, 1, 1, 1, 1 });
        using var weights = stream.Allocate1D(new int[] { 5, 7 });
        var view = data.View;
        var parameterSlot = view.SubView(0, 1);
        var localSlots = view.SubView(1, 2);
        var structSlot = view.SubView(3, 1);
        var viewSlot = view.SubView(4, 1);
        var perThreadSlot = view.SubView(5, 1);
        var severalSlot = view.SubView(6, 1);
        var weightsView = weights.View;
        stream.Launch((Index1D)4, index => Kernels.MakeAtomicCaptureParameterKernel(index, parameterSlot, k));
        stream.Launch((Index1D)4, index => Kernels.MakeAtomicCaptureLocalKernel(index, localSlots, k));
        stream.Launch((Index1D)4, index => Kernels.MakeAtomicCaptureStructKernel(index, structSlot, k));
        stream.Launch((Index1D)4, index => Kernels.MakeAtomicCaptureViewKernel(index, viewSlot, weightsView));
        stream.Launch((Index1D)4, index => Kernels.MakeAtomicCapturePerThreadKernel(index, perThreadSlot));
        stream.Launch((Index1D)4, index => Kernels.MakeAtomicCaptureSeveralKernel(index, severalSlot, weightsView, k));
        stream.Synchronize();

        foreach (var v in data.GetAsArray1D())
            Console.WriteLine(v);
    }
}
