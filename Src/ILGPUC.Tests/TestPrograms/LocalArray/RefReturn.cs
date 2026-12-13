// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RefReturn.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: LocalArray RefReturn
// References to elements of local arrays returned from helpers that are not
// inlined, which failed the native Metal and OpenCL builds as the helpers
// returned them as generic pointers. Thread t:
// - ReturnRefKernel: increments local[t] = 10 * t through a returned
//   reference, adds 7 to local[t + 1] through a returned reference held in a
//   ref local, then writes local[t] * 10 + local[t + 1];
// - FieldReturnRefKernel: assigns 10 * t + 2 to field B of local[t & 1] of a
//   local array of structures through a returned reference, increments it
//   through another one, then writes A * 100 + B with A = t;
// - PassRefKernel: adds 5 to local[t] = t and 1 to field A = 2 * t of
//   pairs[t & 1] through references a helper takes and returns, increments
//   local[t] with a helper taking a returned reference, then writes
//   local[t] * 100 + pairs[t & 1].A;
// - TwoArraysReturnRefKernel: assigns t + 1 through a reference to a[t] for
//   even and to b[t & 1] for odd threads returned from one helper, then writes
//   a[t] * 10 + b[t & 1].
// Expected output: 17 117 217 317, 3 113 223 333, 601 703 805 907,
// 10 2 30 4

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
    static ref int At(int[] values, int index) => ref values[index];

    [MethodImpl(MethodImplOptions.NoInlining)]
    static ref int FieldAt(Pair[] pairs, int index) => ref pairs[index].B;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static ref int Same(ref int value) => ref value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Increment(ref int value) => value += 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static ref int Either(int[] a, int[] b, int index)
    {
        if ((index & 1) == 0)
            return ref a[index & 3];
        return ref b[index & 1];
    }

    public static void ReturnRefKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[4];
        local[index.X & 3] = index.X * 10;
        At(local, index.X & 3) += 1;
        ref int next = ref At(local, (index.X + 1) & 3);
        next += 7;
        output[index] = local[index.X & 3] * 10 + local[(index.X + 1) & 3];
    }

    public static void FieldReturnRefKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        Pair[] local = new Pair[2];
        local[index.X & 1].A = index.X;
        FieldAt(local, index.X & 1) = index.X * 10 + 2;
        FieldAt(local, index.X & 1) += 1;
        output[index] = local[index.X & 1].A * 100 + local[index.X & 1].B;
    }

    public static void PassRefKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[4];
        Pair[] pairs = new Pair[2];
        local[index.X & 3] = index.X;
        pairs[index.X & 1].A = index.X * 2;
        Same(ref local[index.X & 3]) += 5;
        Same(ref pairs[index.X & 1].A) += 1;
        Increment(ref At(local, index.X & 3));
        output[index] = local[index.X & 3] * 100 + pairs[index.X & 1].A;
    }

    public static void TwoArraysReturnRefKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] a = new int[4];
        int[] b = new int[2];
        Either(a, b, index.X) = index.X + 1;
        output[index] = a[index.X & 3] * 10 + b[index.X & 1];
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

        using var element = stream.Allocate1D<int>(4);
        using var field = stream.Allocate1D<int>(4);
        using var pass = stream.Allocate1D<int>(4);
        using var twoArrays = stream.Allocate1D<int>(4);
        stream.Launch(
            (Index1D)4,
            index => Kernels.ReturnRefKernel(index, element.View));
        stream.Launch(
            (Index1D)4,
            index => Kernels.FieldReturnRefKernel(index, field.View));
        stream.Launch(
            (Index1D)4,
            index => Kernels.PassRefKernel(index, pass.View));
        stream.Launch(
            (Index1D)4,
            index => Kernels.TwoArraysReturnRefKernel(index, twoArrays.View));
        stream.Synchronize();

        foreach (var v in element.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in field.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in pass.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in twoArrays.GetAsArray1D())
            Console.WriteLine(v);
    }
}
