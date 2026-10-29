// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpReduceInUniformBranchRuntime.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WarpReduceInUniformBranchRuntime
// Warp reductions and scans in one arm of a conditional expression whose
// condition is the same for every lane (read from a runtime buffer), so that the
// collective is well defined on every backend. 4 threads, input = [1, 2, 3, 4]:
// every lane takes the arm, all-reduces to 10 and scans to 1 3 6 10.
// Expected output: 10 10 10 10 and 1 3 6 10 (one line per kernel)

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void AllReduceInUniformBranchKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int value = input[index];
        output[index] = input[0] > 0
            ? Warp.AllReduce(value, (a, b) => a + b)
            : value;
    }

    public static void InclusiveScanInUniformBranchKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int value = input[index];
        output[index] = input[0] > 0
            ? Warp.InclusiveScan(value, (a, b) => a + b)
            : value;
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

        int[] inputData = [1, 2, 3, 4];
        using var input = stream.Allocate1D(inputData);
        using var allReduced = stream.Allocate1D<int>(4);
        using var scanned = stream.Allocate1D<int>(4);
        stream.Launch(
            (Index1D)4,
            index => Kernels.AllReduceInUniformBranchKernel(
                index, input.View, allReduced.View));
        stream.Launch(
            (Index1D)4,
            index => Kernels.InclusiveScanInUniformBranchKernel(
                index, input.View, scanned.View));
        stream.Synchronize();

        Console.WriteLine(string.Join(" ", allReduced.GetAsArray1D()));
        Console.WriteLine(string.Join(" ", scanned.GetAsArray1D()));
    }
}
