// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SharedClosureMutation.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: SharedClosureMutation
// One lambda changes a captured variable and another lambda of the same closure
// reads it, so both delegates must keep their own lambda and refer to the same
// closure object. The kernel reads the variable again after the delegates ran.
// total = k = 3 at the start, one value per thread i = 0..3:
// MutateThenRead: add(i); a = read(1); add(i); b = read(1)
//                 (a * 100 + b) * 100 + total        40403 50605 60807 71009
// ReadThenMutate: a = read(10); add(i); b = read(10); add(i); the read lambda is
//                 created first, (a * 1000 + b) * 100 + total
//                                                    3003003 3004005 3005007 3006009
// Locals:         both delegates in locals, add(i); a = read(); add(i)
//                 a * 100 + read()                   303 405 507 609

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    static int MutateThenRead(Action<int> add, Func<int, int> read, int x)
    {
        add(x);
        int a = read(1);
        add(x);
        return a * 100 + read(1);
    }

    static int ReadThenMutate(Func<int, int> read, Func<int, int> add, int x)
    {
        int a = read(10);
        add(x);
        int b = read(10);
        add(x);
        return a * 1000 + b;
    }

    public static void MutateThenReadKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int k)
    {
        int total = k;
        int result = MutateThenRead(x => total += x, x => total + x, index.X);
        data[index] = result * 100 + total;
    }

    public static void ReadThenMutateKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int k)
    {
        int total = k;
        int result = ReadThenMutate(x => total * x, x => total += x, index.X);
        data[index] = result * 100 + total;
    }

    public static void LocalsKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int k)
    {
        int total = k;
        Action<int> add = x => total += x;
        Func<int> read = () => total;
        add(index.X);
        int a = read();
        add(index.X);
        data[index] = a * 100 + read();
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

        using var buffer0 = stream.Allocate1D<int>(4);
        using var buffer1 = stream.Allocate1D<int>(4);
        using var buffer2 = stream.Allocate1D<int>(4);
        var view0 = buffer0.View;
        var view1 = buffer1.View;
        var view2 = buffer2.View;
        stream.Launch(
            (Index1D)4,
            index => Kernels.MutateThenReadKernel(index, view0, 3));
        stream.Launch(
            (Index1D)4,
            index => Kernels.ReadThenMutateKernel(index, view1, 3));
        stream.Launch((Index1D)4, index => Kernels.LocalsKernel(index, view2, 3));
        stream.Synchronize();

        foreach (var buffer in new[] { buffer0, buffer1, buffer2 })
        {
            foreach (var v in buffer.GetAsArray1D())
                Console.WriteLine(v);
        }
    }
}
