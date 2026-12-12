// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: TransformCalls.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: TransformCalls
// Two Transform calls with different lambdas and two Initialize calls with equal types
// in one program: every call is the call site of its own kernels, so each gives its
// own correct result. A Transform with a target longer than its source throws.

using System;
using ILGPU;
using ILGPU.Initialization;
using ILGPU.Runtime;

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        const int n = 1025;
        using var source = stream.Allocate1D<int>(n);
        using var first = stream.Allocate1D<int>(n);
        using var second = stream.Allocate1D<float>(n);
        stream.Initialize(source.View, 7);
        stream.Initialize(first.View, 3);
        stream.Synchronize();
        Console.WriteLine($"initialize {Count(source.GetAsArray1D(), 7)} " +
            $"{Count(first.GetAsArray1D(), 3)}");

        stream.Initialize(source.View, index => (int)index);
        stream.Transform(source.View, first.View, value => value * 2 + 1);
        stream.Transform(source.View, second.View, value => value * 0.5f);
        stream.Synchronize();

        var a = first.GetAsArray1D();
        var b = second.GetAsArray1D();
        int okA = 0, okB = 0;
        for (int i = 0; i < n; ++i)
        {
            if (a[i] == i * 2 + 1) ++okA;
            if (b[i] == i * 0.5f) ++okB;
        }
        Console.WriteLine($"transform {okA} {okB}");

        try
        {
            using var shortSource = stream.Allocate1D<int>(4);
            stream.Transform(shortSource.View, first.View, value => value + 1);
            Console.WriteLine("longer target accepted");
        }
        catch (ArgumentOutOfRangeException exception)
        {
            Console.WriteLine($"longer target rejected {exception.ParamName}");
        }
    }

    static int Count<T>(T[] values, T expected) where T : IEquatable<T>
    {
        int count = 0;
        foreach (var value in values)
        {
            if (value.Equals(expected)) ++count;
        }
        return count;
    }
}
