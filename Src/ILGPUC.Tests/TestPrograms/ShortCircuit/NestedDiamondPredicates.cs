// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NestedDiamondPredicates.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: NestedDiamondPredicates
// Nested and sequential conditional expressions that if-conversion turns into
// predicates, with a different value in every arm. The predicates of the outer
// diamonds read the phis of the inner ones. Input: -5, 0, 5, 11, 20.
// Expected output (one line per kernel):
// -6 -1 21 36 63
// -6 -1 9 15 24
// -6 -1 6 36 63

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void NestedKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int a = data[index];
        int result;
        if (a > 0)
        {
            int inner = a > 10 ? a + 1 : a + 2;
            result = inner * 3;
        }
        else
        {
            result = a - 1;
        }
        data[index] = result;
    }

    public static void SequentialKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int a = data[index];
        int b = 2;
        int first = a / b > 0 ? a + 1 : a + 2;
        data[index] = first > 5 ? first + 3 : first - 3;
    }

    public static void NestedPredicateKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int a = data[index];
        int result;
        if (a > 0)
        {
            int inner = a > 10 ? a + 1 : a + 2;
            result = inner > 8 ? inner * 3 : inner - 1;
        }
        else
        {
            result = a - 1;
        }
        data[index] = result;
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

        int[] ints = [-5, 0, 5, 11, 20];
        using var nested = stream.Allocate1D(ints);
        using var sequential = stream.Allocate1D(ints);
        using var nestedPredicate = stream.Allocate1D(ints);

        stream.Launch((Index1D)5, index =>
            Kernels.NestedKernel(index, nested.View));
        stream.Launch((Index1D)5, index =>
            Kernels.SequentialKernel(index, sequential.View));
        stream.Launch((Index1D)5, index =>
            Kernels.NestedPredicateKernel(index, nestedPredicate.View));
        stream.Synchronize();

        Console.WriteLine(string.Join(" ", nested.GetAsArray1D()));
        Console.WriteLine(string.Join(" ", sequential.GetAsArray1D()));
        Console.WriteLine(string.Join(" ", nestedPredicate.GetAsArray1D()));
    }
}
