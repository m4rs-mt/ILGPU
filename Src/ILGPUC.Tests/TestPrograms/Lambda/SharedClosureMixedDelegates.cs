// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SharedClosureMixedDelegates.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: SharedClosureMixedDelegates
// Delegates of lambdas that share one closure are passed to helpers together with
// method groups, static lambdas and local functions, and an operation lambda is
// passed with a compare-exchange lambda over the same scope to a compare-and-swap
// loop. Every delegate must keep its own target.
// k = 3, one value per thread i = 0..3, two decimal places per delegate:
// MethodGroups:           (2i, i + k, i * k)           300 20403 40506 60609
// MethodGroupsMid:        (i + k, 2i, i * k)           30000 40203 50406 60609
// StaticLambdas:          (i + 1, i + k, i * k)        10300 20403 30506 40609
// StaticOnlyLambdas:      (i + 1, 2i)                  100 202 304 406
// LocalFunctions:         (i + k, i * k, i - k + 10)   30007 40308 50609 60910
// LocalFunctionAndLambda: (i + k, i * k)               300 403 506 609
// OperationAndCompareExchange: i + 2k                  6 7 8 9

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    static int Apply2(Func<int, int> f, Func<int, int> g, int x) => f(x) * 100 + g(x);

    static int Apply3(Func<int, int> f, Func<int, int> g, Func<int, int> h, int x) =>
        (f(x) * 100 + g(x)) * 100 + h(x);

    static int Twice(int x) => 2 * x;

    static int Update(
        ref int target,
        int value,
        MakeAtomicOperation<int> operation,
        CompareExchangeOperation<int> compareExchange)
    {
        int current = target;
        while (true)
        {
            int expected = current;
            current = compareExchange(ref target, expected, operation(expected, value));
            if (current == expected)
                return expected;
        }
    }

    public static void MethodGroupsKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int k)
    {
        data[index] = Apply3(Twice, x => x + k, x => x * k, index.X);
    }

    public static void MethodGroupsMidKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int k)
    {
        data[index] = Apply3(x => x + k, Twice, x => x * k, index.X);
    }

    public static void StaticLambdasKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int k)
    {
        data[index] = Apply3(static x => x + 1, x => x + k, x => x * k, index.X);
    }

    public static void StaticOnlyLambdasKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        data[index] = Apply2(static x => x + 1, static x => x * 2, index.X);
    }

    public static void LocalFunctionsKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int k)
    {
        int Add(int x) => x + k;
        int Mul(int x) => x * k;
        data[index] = Apply3(Add, Mul, x => x - k + 10, index.X);
    }

    public static void LocalFunctionAndLambdaKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int k)
    {
        int Add(int x) => x + k;
        data[index] = Apply2(Add, x => x * k, index.X);
    }

    public static void OperationAndCompareExchangeKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int k)
    {
        data[index] = index.X;
        Update(
            ref data[index],
            2,
            (current, value) => current + value * k,
            (ref int target, int compare, int value) =>
                k >= 0 ? Atomic.CompareExchange(ref target, compare, value) : compare);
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

        var buffers = new MemoryBuffer1D<int, Stride1D.Dense>[7];
        for (int i = 0; i < buffers.Length; ++i)
            buffers[i] = stream.Allocate1D<int>(4);
        var view0 = buffers[0].View;
        var view1 = buffers[1].View;
        var view2 = buffers[2].View;
        var view3 = buffers[3].View;
        var view4 = buffers[4].View;
        var view5 = buffers[5].View;
        var view6 = buffers[6].View;
        stream.Launch((Index1D)4, index => Kernels.MethodGroupsKernel(index, view0, 3));
        stream.Launch((Index1D)4, index => Kernels.MethodGroupsMidKernel(index, view1, 3));
        stream.Launch((Index1D)4, index => Kernels.StaticLambdasKernel(index, view2, 3));
        stream.Launch((Index1D)4, index => Kernels.StaticOnlyLambdasKernel(index, view3));
        stream.Launch((Index1D)4, index => Kernels.LocalFunctionsKernel(index, view4, 3));
        stream.Launch((Index1D)4, index => Kernels.LocalFunctionAndLambdaKernel(index, view5, 3));
        stream.Launch((Index1D)4, index => Kernels.OperationAndCompareExchangeKernel(index, view6, 3));
        stream.Synchronize();

        foreach (var buffer in buffers)
        {
            foreach (var v in buffer.GetAsArray1D())
                Console.WriteLine(v);
            buffer.Dispose();
        }
    }
}
