// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpExclusiveScanIdentityRuntime.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WarpExclusiveScanIdentityRuntime
// The first lane of an exclusive warp scan receives the identity of the scan, also
// one that is not the neutral element of the operation, and +0.0 and -0.0 keep
// their signs. 4 threads, inputs read from runtime buffers:
// - ExclusiveScan(+) of [1, 2, 3, 4] from 5: lane 0 receives 5
// - ExclusiveScan(*) of [0, 2, 3, 4] from 5: 5 0 0 0
// - ExclusiveScan(+) of floats [-0, -0, 1, 2] from +0.0 and from -0.0, and of
//   halves [-0, 1, 2, 3] from +0.0: lane 0 receives +0, -0 and +0
// Expected output: 5, 5 0 0 0, +0, -0 and +0 (one line per kernel)

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void AddFromFiveKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        output[index] = Warp.ExclusiveScan(input[index], 5, (a, b) => a + b);
    }

    public static void MulFromFiveKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        output[index] = Warp.ExclusiveScan(input[index], 5, (a, b) => a * b);
    }

    public static void AddFromPositiveZeroKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> input,
        ArrayView1D<float, Stride1D.Dense> output)
    {
        output[index] = Warp.ExclusiveScan(input[index], 0.0f, (a, b) => a + b);
    }

    public static void AddFromNegativeZeroKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> input,
        ArrayView1D<float, Stride1D.Dense> output)
    {
        output[index] = Warp.ExclusiveScan(input[index], -0.0f, (a, b) => a + b);
    }

    public static void AddHalfFromPositiveZeroKernel(
        Index1D index,
        ArrayView1D<Half, Stride1D.Dense> input,
        ArrayView1D<Half, Stride1D.Dense> output)
    {
        output[index] = Warp.ExclusiveScan(input[index], Half.Zero, (a, b) => a + b);
    }
}

static class Program
{
    static string Signed(float value) =>
        (float.IsNegative(value) ? "-" : "+") + Math.Abs(value);

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        int[] addData = [1, 2, 3, 4];
        int[] mulData = [0, 2, 3, 4];
        float[] floatData = [-0.0f, -0.0f, 1.0f, 2.0f];
        Half[] halfData = [(Half)(-0.0f), (Half)1.0f, (Half)2.0f, (Half)3.0f];
        using var addInput = stream.Allocate1D(addData);
        using var mulInput = stream.Allocate1D(mulData);
        using var floatInput = stream.Allocate1D(floatData);
        using var halfInput = stream.Allocate1D(halfData);
        using var added = stream.Allocate1D<int>(4);
        using var multiplied = stream.Allocate1D<int>(4);
        using var fromPositive = stream.Allocate1D<float>(4);
        using var fromNegative = stream.Allocate1D<float>(4);
        using var halves = stream.Allocate1D<Half>(4);
        stream.Launch(
            (Index1D)4,
            index => Kernels.AddFromFiveKernel(index, addInput.View, added.View));
        stream.Launch(
            (Index1D)4,
            index => Kernels.MulFromFiveKernel(
                index, mulInput.View, multiplied.View));
        stream.Launch(
            (Index1D)4,
            index => Kernels.AddFromPositiveZeroKernel(
                index, floatInput.View, fromPositive.View));
        stream.Launch(
            (Index1D)4,
            index => Kernels.AddFromNegativeZeroKernel(
                index, floatInput.View, fromNegative.View));
        stream.Launch(
            (Index1D)4,
            index => Kernels.AddHalfFromPositiveZeroKernel(
                index, halfInput.View, halves.View));
        stream.Synchronize();

        Console.WriteLine(added.GetAsArray1D()[0]);
        Console.WriteLine(string.Join(" ", multiplied.GetAsArray1D()));
        Console.WriteLine(Signed(fromPositive.GetAsArray1D()[0]));
        Console.WriteLine(Signed(fromNegative.GetAsArray1D()[0]));
        Console.WriteLine(Signed((float)halves.GetAsArray1D()[0]));
    }
}
