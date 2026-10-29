// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: DivergentAddress.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: DivergentAddress
// Integers that differ per thread are converted to pointers: every lane of the CPU
// backend converts its own integer, and the strides of the address computations are
// constants in one kernel and values that only the launch knows in the others.
// With input = [10, 20, ..., 80], thread t reads:
//   ConstantStrideKernel   input[t]                   (long address, stride 4)
//   NativeStrideKernel     input[t]                   (nint address, constant stride 4)
//   NativeShiftKernel      input[t]                   (nint address, constant shift 2)
//   VariableStrideKernel   input[t]                   (nint address, stride 4 passed)
//   ReverseKernel          input[7 - t]               (address moved backward)
//   SelectKernel           input[t] for even t, input[0] for odd t (pointer phi)
//   ByteOffsetKernel       input[t ^ 1]               (byte offset, no stride)
// Expected output: one line per kernel.

using System;
using ILGPU;
using ILGPU.Runtime;

static unsafe class Kernels
{
    public static void ConstantStrideKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output,
        int stride)
    {
        fixed (int* first = &input[0])
        {
            long address = (long)first + (long)index.X * 4;
            output[index] = *(int*)address;
        }
    }

    public static void NativeStrideKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output,
        int stride)
    {
        fixed (int* first = &input[0])
        {
            nint address = (nint)first + (nint)index.X * 4;
            output[index] = *(int*)address;
        }
    }

    public static void NativeShiftKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output,
        int stride)
    {
        fixed (int* first = &input[0])
        {
            nint address = (nint)first + ((nint)index.X << 2);
            output[index] = *(int*)address;
        }
    }

    public static void VariableStrideKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output,
        int stride)
    {
        fixed (int* first = &input[0])
        {
            nint address = (nint)first + (nint)index.X * stride;
            output[index] = *(int*)address;
        }
    }

    public static void ReverseKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output,
        int stride)
    {
        fixed (int* last = &input[7])
        {
            nint address = (nint)last - (nint)index.X * stride;
            output[index] = *(int*)address;
        }
    }

    public static void SelectKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output,
        int stride)
    {
        fixed (int* first = &input[0])
        {
            int* p = first;
            if ((index.X & 1) == 0)
                p = (int*)((nint)first + (nint)index.X * stride);
            output[index] = *p;
        }
    }

    public static void ByteOffsetKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output,
        int stride)
    {
        fixed (int* first = &input[0])
        {
            byte* b = (byte*)first;
            output[index] = *(int*)(b + (nint)(index.X ^ 1) * stride);
        }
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

        using var input = stream.Allocate1D(new[] { 10, 20, 30, 40, 50, 60, 70, 80 });
        using var output = stream.Allocate1D<int>(56);
        var v0 = output.View.SubView(0, 8);
        var v1 = output.View.SubView(8, 8);
        var v2 = output.View.SubView(16, 8);
        var v3 = output.View.SubView(24, 8);
        var v4 = output.View.SubView(32, 8);
        var v5 = output.View.SubView(40, 8);
        var v6 = output.View.SubView(48, 8);
        int stride = sizeof(int);
        stream.Launch((Index1D)8, index => Kernels.ConstantStrideKernel(index, input.View, v0, stride));
        stream.Launch((Index1D)8, index => Kernels.VariableStrideKernel(index, input.View, v1, stride));
        stream.Launch((Index1D)8, index => Kernels.ReverseKernel(index, input.View, v2, stride));
        stream.Launch((Index1D)8, index => Kernels.SelectKernel(index, input.View, v3, stride));
        stream.Launch((Index1D)8, index => Kernels.ByteOffsetKernel(index, input.View, v4, stride));
        stream.Launch((Index1D)8, index => Kernels.NativeStrideKernel(index, input.View, v5, stride));
        stream.Launch((Index1D)8, index => Kernels.NativeShiftKernel(index, input.View, v6, stride));
        stream.Synchronize();

        var result = output.GetAsArray1D();
        for (int i = 0; i < 7; i++)
            Console.WriteLine(string.Join(" ", result[(8 * i)..(8 * i + 8)]));
    }
}
