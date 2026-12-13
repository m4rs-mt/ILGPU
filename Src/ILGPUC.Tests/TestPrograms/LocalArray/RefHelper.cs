// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RefHelper.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: LocalArray RefHelper
// References to elements of local arrays passed to helpers that are not
// inlined, which Metal and OpenCL rejected as generic pointers into local
// memory. Thread t:
// - RefHelperKernel: increments local[t] = 10 * t through a reference at an
//   index that is not a constant, then writes local[t] * 10 + local[t + 1];
// - InHelperKernel: doubles local[t] = t + 5, read through an in reference;
// - ConstantRefHelperKernel: increments local[0] = t directly and through a
//   helper that forwards the reference, then writes local[0] * 10 + local[1]
//   with local[1] = 7;
// - FieldRefHelperKernel: increments field B = 10 * t of local[t & 1] of a
//   local array of structures, then writes A * 100 + B with A = t;
// - TwoArraysRefHelperKernel: increments a[t] = t and b[t & 1] = 10 * t with
//   one helper, then adds b[t & 1] to a[t] and increments b[t & 1] with a
//   second helper, then writes a[t] * 100 + b[t & 1];
// - ArrayAndLocalRefHelperKernel: increments local[t] = t and a plain local
//   variable 20 * t with the same helper, then writes local[t] * 100 plus the
//   variable.
// Expected output: 10 110 210 310, 10 12 14 16, 27 37 47 57, 1 111 221 331,
// 202 1312 2422 3532, 101 221 341 461

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

struct Pair
{
    public int A;
    public int B;
}

static class Kernels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Increment(ref int value) => value += 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Forward(ref int value) => Increment(ref value);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Twice(in int value) => value * 2;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void AddAndIncrement(ref int target, ref int value)
    {
        target += value;
        value += 1;
    }

    public static void RefHelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[4];
        local[index.X & 3] = index.X * 10;
        Increment(ref local[index.X & 3]);
        output[index] = local[index.X & 3] * 10 + local[(index.X + 1) & 3];
    }

    public static void InHelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[4];
        local[index.X & 3] = index.X + 5;
        output[index] = Twice(in local[index.X & 3]);
    }

    public static void ConstantRefHelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[2];
        local[0] = index.X;
        local[1] = 7;
        Increment(ref local[0]);
        Forward(ref local[0]);
        output[index] = local[0] * 10 + local[1];
    }

    public static void FieldRefHelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        Pair[] local = new Pair[2];
        local[index.X & 1].A = index.X;
        local[index.X & 1].B = index.X * 10;
        Increment(ref local[index.X & 1].B);
        output[index] = local[index.X & 1].A * 100 + local[index.X & 1].B;
    }

    public static void TwoArraysRefHelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] a = new int[4];
        int[] b = new int[2];
        a[index.X & 3] = index.X;
        b[index.X & 1] = index.X * 10;
        Increment(ref a[index.X & 3]);
        Increment(ref b[index.X & 1]);
        AddAndIncrement(ref a[index.X & 3], ref b[index.X & 1]);
        output[index] = a[index.X & 3] * 100 + b[index.X & 1];
    }

    public static void ArrayAndLocalRefHelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[4];
        int value = index.X * 20;
        local[index.X & 3] = index.X;
        Increment(ref local[index.X & 3]);
        Increment(ref value);
        output[index] = local[index.X & 3] * 100 + value;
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

        using var reference = stream.Allocate1D<int>(4);
        using var readOnly = stream.Allocate1D<int>(4);
        using var constant = stream.Allocate1D<int>(4);
        using var field = stream.Allocate1D<int>(4);
        using var twoArrays = stream.Allocate1D<int>(4);
        using var arrayAndLocal = stream.Allocate1D<int>(4);
        stream.Launch(
            (Index1D)4,
            index => Kernels.RefHelperKernel(index, reference.View));
        stream.Launch(
            (Index1D)4,
            index => Kernels.InHelperKernel(index, readOnly.View));
        stream.Launch(
            (Index1D)4,
            index => Kernels.ConstantRefHelperKernel(index, constant.View));
        stream.Launch(
            (Index1D)4,
            index => Kernels.FieldRefHelperKernel(index, field.View));
        stream.Launch(
            (Index1D)4,
            index => Kernels.TwoArraysRefHelperKernel(index, twoArrays.View));
        stream.Launch(
            (Index1D)4,
            index => Kernels.ArrayAndLocalRefHelperKernel(index, arrayAndLocal.View));
        stream.Synchronize();

        foreach (var v in reference.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in readOnly.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in constant.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in field.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in twoArrays.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in arrayAndLocal.GetAsArray1D())
            Console.WriteLine(v);
    }
}
