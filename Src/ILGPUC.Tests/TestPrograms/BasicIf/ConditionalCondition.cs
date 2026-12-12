// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ConditionalCondition.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: ConditionalCondition
// Conditionals whose condition is itself a conditional, c = p > 3 ? q > 0 : q < -5,
// over p in {-9, 9} and q in {-9, 0, 9}: c ? 11 : 22, !c ? 1 : 2, a stored !c, a
// select used twice, and c ? 11 : 22 with per-lane p and q. The generated source
// must evaluate the inner conditional first.
// Expected output: one line per kernel with the six results in that order.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void SelectConditionKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output,
        int p,
        int q)
    {
        bool c = p > 3 ? q > 0 : q < -5;
        output[index] = c ? 11 : 22;
    }

    public static void NotSelectConditionKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output,
        int p,
        int q)
    {
        bool c = p > 3 ? q > 0 : q < -5;
        output[index] = !c ? 1 : 2;
    }

    public static void NotSelectBoolStoreKernel(
        Index1D index,
        ArrayView1D<bool, Stride1D.Dense> output,
        int p,
        int q)
    {
        output[index] = !(p > 3 ? q > 0 : q < -5);
    }

    public static void SharedSelectConditionKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output,
        int p,
        int q)
    {
        bool c = p > 3 ? q > 0 : q < -5;
        int value = c ? 11 : 22;
        output[index] = value * value + value;
    }

    public static void PerLaneSelectConditionKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> p,
        ArrayView1D<int, Stride1D.Dense> q,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        bool c = p[index] > 3 ? q[index] > 0 : q[index] < -5;
        output[index] = c ? 11 : 22;
    }
}

static class Program
{
    static readonly int[] Ps = [-9, -9, -9, 9, 9, 9];
    static readonly int[] Qs = [-9, 0, 9, -9, 0, 9];

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var ints = stream.Allocate1D<int>(4);
        using var bools = stream.Allocate1D<bool>(4);

        var results = new string[Ps.Length];
        for (int i = 0; i < Ps.Length; ++i)
        {
            int p = Ps[i], q = Qs[i];
            stream.Launch((Index1D)4, index =>
                Kernels.SelectConditionKernel(index, ints.View, p, q));
            stream.Synchronize();
            results[i] = ints.GetAsArray1D()[0].ToString();
        }
        Console.WriteLine(string.Join(" ", results));

        for (int i = 0; i < Ps.Length; ++i)
        {
            int p = Ps[i], q = Qs[i];
            stream.Launch((Index1D)4, index =>
                Kernels.NotSelectConditionKernel(index, ints.View, p, q));
            stream.Synchronize();
            results[i] = ints.GetAsArray1D()[0].ToString();
        }
        Console.WriteLine(string.Join(" ", results));

        for (int i = 0; i < Ps.Length; ++i)
        {
            int p = Ps[i], q = Qs[i];
            stream.Launch((Index1D)4, index =>
                Kernels.NotSelectBoolStoreKernel(index, bools.View, p, q));
            stream.Synchronize();
            results[i] = bools.GetAsArray1D()[0] ? "1" : "0";
        }
        Console.WriteLine(string.Join(" ", results));

        for (int i = 0; i < Ps.Length; ++i)
        {
            int p = Ps[i], q = Qs[i];
            stream.Launch((Index1D)4, index =>
                Kernels.SharedSelectConditionKernel(index, ints.View, p, q));
            stream.Synchronize();
            results[i] = ints.GetAsArray1D()[0].ToString();
        }
        Console.WriteLine(string.Join(" ", results));

        using var ps = stream.Allocate1D(Ps);
        using var qs = stream.Allocate1D(Qs);
        using var lanes = stream.Allocate1D<int>(Ps.Length);
        stream.Launch((Index1D)Ps.Length, index =>
            Kernels.PerLaneSelectConditionKernel(index, ps.View, qs.View, lanes.View));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", lanes.GetAsArray1D()));
    }
}
