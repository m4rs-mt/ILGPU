// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SharedClosureDelegates.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: SharedClosureDelegates
// Lambdas that capture variables of the same scope share one closure object. Their
// delegates are passed to helpers together, so that every delegate must keep its own
// lambda although all of them refer to the same closure. Resolving all of them to the
// last lambda created on the closure computes x * k (or the last lambda) everywhere.
// k = 3, one value per thread i = 0..3, two decimal places per delegate:
// TwoLambdas:      (i + k, i * k)                      300 403 506 609
// ThreeLambdas:    (i + k, i * k, i - k + 10)          30007 40308 50609 60910
// NestedScopes:    (i + 2k, i * (i + 1), i + (i + 1) + 2k), lambdas on the outer and
//                  the inner closure                   60007 70209 80611 91213
// SwappedForward:  helper forwards (f, g) as (g, f)    3 304 605 906
// SameLambdaTwice: (f, i * k, f), f = i + k            30003 40304 50605 60906
// Conditional:     f = i + k (even i) or i * k (odd i), f(i) and Apply(f, i)
//                                                      303 303 505 909

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    static int Apply(Func<int, int> f, int x) => f(x);

    static int Apply2(Func<int, int> f, Func<int, int> g, int x) => f(x) * 100 + g(x);

    static int Apply3(Func<int, int> f, Func<int, int> g, Func<int, int> h, int x) =>
        (f(x) * 100 + g(x)) * 100 + h(x);

    static int Swap(Func<int, int> f, Func<int, int> g, int x) => Apply2(g, f, x);

    public static void TwoLambdasKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int k)
    {
        data[index] = Apply2(x => x + k, x => x * k, index.X);
    }

    public static void ThreeLambdasKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int k)
    {
        data[index] = Apply3(x => x + k, x => x * k, x => x - k + 10, index.X);
    }

    public static void NestedScopesKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int k)
    {
        int scale = k * 2;
        if (index.X >= 0)
        {
            int bias = index.X + 1;
            data[index] = Apply3(
                x => x + scale,
                x => x * bias,
                x => x + bias + scale,
                index.X);
        }
    }

    public static void SwappedForwardKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int k)
    {
        data[index] = Swap(x => x + k, x => x * k, index.X);
    }

    public static void SameLambdaTwiceKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int k)
    {
        Func<int, int> f = x => x + k;
        data[index] = Apply3(f, x => x * k, f, index.X);
    }

    public static void ConditionalKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int k)
    {
        Func<int, int> f = index.X % 2 == 0 ? x => x + k : x => x * k;
        data[index] = f(index.X) * 100 + Apply(f, index.X);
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

        var buffers = new MemoryBuffer1D<int, Stride1D.Dense>[6];
        for (int i = 0; i < buffers.Length; ++i)
            buffers[i] = stream.Allocate1D<int>(4);
        var view0 = buffers[0].View;
        var view1 = buffers[1].View;
        var view2 = buffers[2].View;
        var view3 = buffers[3].View;
        var view4 = buffers[4].View;
        var view5 = buffers[5].View;
        stream.Launch((Index1D)4, index => Kernels.TwoLambdasKernel(index, view0, 3));
        stream.Launch((Index1D)4, index => Kernels.ThreeLambdasKernel(index, view1, 3));
        stream.Launch((Index1D)4, index => Kernels.NestedScopesKernel(index, view2, 3));
        stream.Launch((Index1D)4, index => Kernels.SwappedForwardKernel(index, view3, 3));
        stream.Launch((Index1D)4, index => Kernels.SameLambdaTwiceKernel(index, view4, 3));
        stream.Launch((Index1D)4, index => Kernels.ConditionalKernel(index, view5, 3));
        stream.Synchronize();

        foreach (var buffer in buffers)
        {
            foreach (var v in buffer.GetAsArray1D())
                Console.WriteLine(v);
            buffer.Dispose();
        }
    }
}
