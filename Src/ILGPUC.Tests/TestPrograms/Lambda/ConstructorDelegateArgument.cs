// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ConstructorDelegateArgument.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: ConstructorDelegateArgument
// Constructors of a structure and of a sealed class take a Func parameter and
// are called with a non-capturing lambda and with a lambda capturing a kernel
// parameter. Each call is bound to a copy of the constructor that invokes the
// lambda directly, like the calls of methods.
// Expected output: 0 3 6 9 / 10 11 12 13 / 0 5 10 15 (one line each)

using System;
using ILGPU;
using ILGPU.Runtime;

struct Mapped
{
    public int Value;

    public Mapped(int x, Func<int, int> f) => Value = f(x);
}

sealed class Box
{
    public int Value;

    public Box(int x, Func<int, int> f) => Value = f(x);
}

static class Kernels
{
    public static void ConstructorDelegateArgumentKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, ArrayView1D<int, Stride1D.Dense> captured, ArrayView1D<int, Stride1D.Dense> boxed, int k)
    {
        var mapped = new Mapped(index.X, x => x * 3);
        data[index] = mapped.Value;
        var shifted = new Mapped(index.X, x => x + k);
        captured[index] = shifted.Value;
        var box = new Box(index.X, x => x * 5);
        boxed[index] = box.Value;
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

        using var data = stream.Allocate1D<int>(4);
        using var captured = stream.Allocate1D<int>(4);
        using var boxed = stream.Allocate1D<int>(4);
        var dataView = data.View;
        var capturedView = captured.View;
        var boxedView = boxed.View;
        stream.Launch((Index1D)4, index => Kernels.ConstructorDelegateArgumentKernel(index, dataView, capturedView, boxedView, 10));
        stream.Synchronize();

        Console.WriteLine(string.Join(" ", data.GetAsArray1D()));
        Console.WriteLine(string.Join(" ", captured.GetAsArray1D()));
        Console.WriteLine(string.Join(" ", boxed.GetAsArray1D()));
    }
}
