// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ShortCircuitFlag.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ShortCircuitFlag
// Kernel stores the results of && and || over view loads in bool locals, branches on
// them and passes their negations to a non-inlined function.
// Inputs a: [1,1,0,0], b: [1,0,1,0]
// Expected output (&& branch, || branch, !&&, !|| per thread):
// 1 1 0 0 0 1 1 0 0 1 1 0 0 0 1 1

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int ToInt(bool value) => value ? 1 : 0;

    public static void ShortCircuitFlagKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> a,
        ArrayView1D<int, Stride1D.Dense> b,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        bool both = a[index] > 0 && b[index] > 0;
        bool either = a[index] > 0 || b[index] > 0;
        if (both)
            output[index * 4] = 1;
        else
            output[index * 4] = 0;
        if (either)
            output[index * 4 + 1] = 1;
        else
            output[index * 4 + 1] = 0;
        output[index * 4 + 2] = ToInt(!both);
        output[index * 4 + 3] = ToInt(!either);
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

        using var a = stream.Allocate1D(new int[] { 1, 1, 0, 0 });
        using var b = stream.Allocate1D(new int[] { 1, 0, 1, 0 });
        using var output = stream.Allocate1D<int>(16);
        stream.Launch(
            (Index1D)4,
            index => Kernels.ShortCircuitFlagKernel(index, a.View, b.View, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}
