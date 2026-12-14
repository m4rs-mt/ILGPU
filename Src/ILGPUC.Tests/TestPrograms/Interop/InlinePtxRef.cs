// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InlinePtxRef.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: InlinePtxRef
// Kernels pass Input, Output and Ref arguments to CudaAsm.EmitRef, whose PTX
// code refers to them in any order. Each kernel result is compared with a CPU
// reference of the PTX code, which checks the write-back of outputs and Ref
// arguments, the renumbering of the %n references to the operand numbers of
// asm statements (outputs first, two digits for 13 operands) and the
// zero-extension of unsigned bytes above 127.

using System;
using System.Linq;
using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Cuda;

static class Kernels
{
    public static void OperandsKernel(
        Index1D index, ArrayView1D<long, Stride1D.Dense> data)
    {
        Input<int> input = index.X;
        Output<long> result = default;
        Ref<int> length = data.IntLength;
        CudaAsm.EmitRef(
            "{ .reg .s64 t0; .reg .s64 t2; cvt.s64.s32 t0, %0; " +
            "cvt.s64.s32 t2, %2; sub.s64 %1, t2, t0; add.s32 %2, %2, 1; }",
            ref input,
            ref result,
            ref length);
        data[index] = result.Value + length.Value;
    }

    public static void TypesKernel(
        Index1D index, ArrayView1D<float, Stride1D.Dense> data)
    {
        Ref<float> value = data[index];
        Input<byte> octet = (byte)(250 + index.X);
        Ref<Half> half = (Half)data[index];
        Output<bool> nonZero = default;
        CudaAsm.EmitRef(
            "{ .reg .pred p; cvt.rn.f32.u16 %0, %1; add.f16 %2, %2, %2; " +
            "setp.ne.f32 p, %0, 0.0; selp.u32 %3, 1, 0, p; }",
            ref value,
            ref octet,
            ref half,
            ref nonZero);
        data[index] = value.Value + (float)half.Value + (nonZero.Value ? 1 : 0);
    }

    public static void ManyOperandsKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        Input<int> a0 = data[index];
        Ref<int> a1 = 1;
        Input<int> a2 = 2;
        Output<int> a3 = default;
        Input<int> a4 = 4;
        Ref<long> a5 = 5L;
        Input<int> a6 = 6;
        Input<int> a7 = 7;
        Input<int> a8 = 8;
        Input<int> a9 = 9;
        Input<int> a10 = 10;
        Output<int> a11 = default;
        Ref<byte> a12 = (byte)(200 + index.X);
        CudaAsm.EmitRef(
            "add.s32 %3, %0, %10; add.s32 %11, %1, %9; add.s32 %1, %1, %2; " +
            "add.s64 %5, %5, 1; add.u16 %12, %12, 1; // 100%% done",
            ref a0, ref a1, ref a2, ref a3, ref a4, ref a5, ref a6,
            ref a7, ref a8, ref a9, ref a10, ref a11, ref a12);
        data[index] = a3.Value + a11.Value + a1.Value + (int)a5.Value + a4.Value +
            a6.Value + a7.Value + a8.Value + a12.Value;
    }
}

static class Program
{
    static void Report<T>(string name, T[] actual, T[] expected)
    {
        Console.WriteLine(
            actual.SequenceEqual(expected)
                ? $"{name} ok"
                : $"{name} wrong: {string.Join(" ", actual)} instead of " +
                  string.Join(" ", expected));
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        // result = length - index, length = length + 1.
        using var longs = stream.Allocate1D(new long[4]);
        var longView = longs.View;
        stream.Launch((Index1D)4, index => Kernels.OperandsKernel(index, longView));
        stream.Synchronize();
        Report(
            "operands",
            longs.GetAsArray1D(),
            Enumerable.Range(0, 4).Select(i => (long)(4 - i) + 5).ToArray());

        // value = (float)octet, half = half + half, nonZero = value != 0, with
        // the octets 250 + index that are no signed bytes.
        var floats = new[] { 1.5f, 2.5f, 3.5f, 4.5f };
        using var floatBuffer = stream.Allocate1D(floats);
        var floatView = floatBuffer.View;
        stream.Launch((Index1D)4, index => Kernels.TypesKernel(index, floatView));
        stream.Synchronize();
        Report(
            "types",
            floatBuffer.GetAsArray1D(),
            floats.Select((f, i) => (250 + i) + 2 * f + 1).ToArray());

        // Sums the operands after the PTX code updated them.
        var ints = new[] { 10, 20, 30, 40 };
        using var intBuffer = stream.Allocate1D(ints);
        var intView = intBuffer.View;
        stream.Launch((Index1D)4, index => Kernels.ManyOperandsKernel(index, intView));
        stream.Synchronize();
        Report(
            "many",
            intBuffer.GetAsArray1D(),
            ints.Select((d, i) =>
                (d + 10) + (1 + 9) + (1 + 2) + 6 + 4 + 6 + 7 + 8 + (201 + i))
                .ToArray());
    }
}
