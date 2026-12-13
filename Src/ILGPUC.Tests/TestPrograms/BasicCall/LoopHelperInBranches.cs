// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LoopHelperInBranches.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: LoopHelperInBranches
// Helpers with a loop inlined into the arms of if/else branches that merge a value: into
// the else arm, into the then arm, into both arms (the same helper and two different
// ones) and into the arms of nested branches.
// Sum(n) = 0 + 1 + ... + (n - 1), SumEven(n) = 1 + 0 + 2 + ... + 2 (n - 1); lane i.
// Expected output (one per line):
//   ElseArm:        20 30 7 7 7 7 7 7
//   ThenArm:        5 5 3 9 18 30 45 63
//   SameHelper:     20 30 8 10 13 17 22 28
//   TwoHelpers:     20 30 10 14 20 28 38 50
//   NestedBranches: 5 9 14 7 13 21 15 21

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    static int Sum(int n)
    {
        int sum = 0;
        for (int k = 0; k < n; k++)
            sum += k;
        return sum;
    }

    static int SumEven(int n)
    {
        int sum = 1;
        for (int k = 0; k < n; k++)
            sum += 2 * k;
        return sum;
    }

    public static void ElseArmKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int i = index;
        int result;
        if (i > 1)
            result = 7;
        else
            result = Sum(i + 5) * 2;
        output[i] = result;
    }

    public static void ThenArmKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int i = index;
        int result;
        if (i > 1)
            result = Sum(i) * 3;
        else
            result = 5;
        output[i] = result;
    }

    public static void SameHelperKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int i = index;
        int result;
        if (i > 1)
            result = Sum(i) + 7;
        else
            result = Sum(i + 5) * 2;
        output[i] = result;
    }

    public static void TwoHelpersKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int i = index;
        int result;
        if (i > 1)
            result = SumEven(i) + 7;
        else
            result = Sum(i + 5) * 2;
        output[i] = result;
    }

    public static void NestedBranchesKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int i = index;
        int result;
        if (i > 2)
        {
            if (i > 5)
                result = Sum(i);
            else
                result = SumEven(i);
        }
        else
        {
            result = Sum(i + 4) - 1;
        }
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

        using var elseArm = stream.Allocate1D<int>(8);
        using var thenArm = stream.Allocate1D<int>(8);
        using var sameHelper = stream.Allocate1D<int>(8);
        using var twoHelpers = stream.Allocate1D<int>(8);
        using var nestedBranches = stream.Allocate1D<int>(8);
        stream.Launch((Index1D)8, index => Kernels.ElseArmKernel(index, elseArm.View));
        stream.Launch((Index1D)8, index => Kernels.ThenArmKernel(index, thenArm.View));
        stream.Launch((Index1D)8, index => Kernels.SameHelperKernel(index, sameHelper.View));
        stream.Launch((Index1D)8, index => Kernels.TwoHelpersKernel(index, twoHelpers.View));
        stream.Launch((Index1D)8, index => Kernels.NestedBranchesKernel(index, nestedBranches.View));
        stream.Synchronize();

        foreach (var v in elseArm.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in thenArm.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in sameHelper.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in twoHelpers.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in nestedBranches.GetAsArray1D())
            Console.WriteLine(v);
    }
}
