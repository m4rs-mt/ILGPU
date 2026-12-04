// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SelectedLocalBytes.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ReinterpretCast SelectedLocalBytes
// References and pointers selected between a local holding a view element and
// other int locals, read as bytes and as ints or written as bytes. Apple's GPU
// compiler crashed while creating the pipelines of such kernels on Metal
// (XPC_ERROR_CONNECTION_INTERRUPTED). Each kernel runs on the values 257, 514,
// 771 and 1028 (low bytes 1 to 4) and prints one line.
// Expected output:
//   25721 123 77123 143 (byte reads of the selected references)
//   12631 5145147 17751 10290287 (byte writes through the selected pointers)

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

struct SelectedTriple
{
    public int A;
    public int B;
    public int C;
}

static class Kernels
{
    public static void ReadKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        SelectedTriple triple = default;
        triple.A = 1;
        triple.B = 2;
        triple.C = 3;
        int value = data[index];
        bool even = (index & 1) == 0;
        ref int first = ref even ? ref value : ref triple.C;
        ref int second = ref even ? ref triple.B : ref value;
        ref int third = ref even ? ref value : ref triple.A;
        data[index] = Unsafe.As<int, byte>(ref first) +
            Unsafe.As<int, byte>(ref second) * 10 + third * 100;
    }

    public static unsafe void WriteKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int other = 1;
        int value = data[index];
        bool even = (index & 1) == 0;
        int* first = even ? &value : &other;
        int* second = even ? &other : &value;
        *(byte*)first = 7;
        data[index] = *second * 10000 + value * 10 + other;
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

        int[] values = [257, 514, 771, 1028];
        using var read = stream.Allocate1D(values);
        stream.Launch((Index1D)4, index => Kernels.ReadKernel(index, read.View));
        using var write = stream.Allocate1D(values);
        stream.Launch((Index1D)4, index => Kernels.WriteKernel(index, write.View));
        stream.Synchronize();

        Console.WriteLine(string.Join(" ", read.GetAsArray1D()));
        Console.WriteLine(string.Join(" ", write.GetAsArray1D()));
    }
}
