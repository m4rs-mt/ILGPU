// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: HelperReturnBetweenLoops.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: HelperReturnBetweenLoops
// Helpers with an early return between two loops, before a loop and after a loop,
// inlined once into a kernel, into the else arm of an if/else and into both arms of one.
// BetweenLoops(n) returns s = 0 + 1 + ... + (n - 1) if s > 20 and 3 s otherwise,
// BeforeLoop(n) returns 10 n if n > 5 and 1 + 2 + ... + n otherwise, AfterLoop(n)
// returns 2 s if s > 10 and s + 1 otherwise; lane i.
// Expected output (one per line):
//   BetweenLoops:     3 9 18 30 45 21 28 36
//   BeforeLoop:       0 1 3 6 10 15 60 70
//   AfterLoop:        1 1 2 4 7 11 30 42
//   BetweenLoopsArm:  3 9 18 30 1 1 1 1
//   ReturnsBothArms:  2 4 7 11 14 59 69 79

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    static int BetweenLoops(int n)
    {
        int sum = 0;
        for (int k = 0; k < n; k++)
            sum += k;
        if (sum > 20)
            return sum;
        for (int k = 0; k < n; k++)
            sum += 2 * k;
        return sum;
    }

    static int BeforeLoop(int n)
    {
        if (n > 5)
            return n * 10;
        int sum = 0;
        for (int k = 0; k < n; k++)
            sum += k + 1;
        return sum;
    }

    static int AfterLoop(int n)
    {
        int sum = 0;
        for (int k = 0; k < n; k++)
            sum += k;
        if (sum > 10)
            return sum * 2;
        return sum + 1;
    }

    public static void BetweenLoopsKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int i = index;
        output[i] = BetweenLoops(i + 2);
    }

    public static void BeforeLoopKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int i = index;
        output[i] = BeforeLoop(i);
    }

    public static void AfterLoopKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int i = index;
        output[i] = AfterLoop(i);
    }

    public static void BetweenLoopsArmKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int i = index;
        int result;
        if (i > 3)
            result = 1;
        else
            result = BetweenLoops(i + 2);
        output[i] = result;
    }

    public static void ReturnsBothArmsKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int i = index;
        int result;
        if (i > 3)
            result = BeforeLoop(i + 1) - 1;
        else
            result = AfterLoop(i + 2);
        output[i] = result;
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

        using var betweenLoops = stream.Allocate1D<int>(8);
        using var beforeLoop = stream.Allocate1D<int>(8);
        using var afterLoop = stream.Allocate1D<int>(8);
        using var betweenLoopsArm = stream.Allocate1D<int>(8);
        using var returnsBothArms = stream.Allocate1D<int>(8);
        stream.Launch((Index1D)8, index => Kernels.BetweenLoopsKernel(index, betweenLoops.View));
        stream.Launch((Index1D)8, index => Kernels.BeforeLoopKernel(index, beforeLoop.View));
        stream.Launch((Index1D)8, index => Kernels.AfterLoopKernel(index, afterLoop.View));
        stream.Launch((Index1D)8, index => Kernels.BetweenLoopsArmKernel(index, betweenLoopsArm.View));
        stream.Launch((Index1D)8, index => Kernels.ReturnsBothArmsKernel(index, returnsBothArms.View));
        stream.Synchronize();

        foreach (var v in betweenLoops.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in beforeLoop.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in afterLoop.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in betweenLoopsArm.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in returnsBothArms.GetAsArray1D())
            Console.WriteLine(v);
    }
}
