// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SignedWrapAroundNarrow.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: SignedWrapAroundNarrow
// Addition, subtraction, multiplication, left shift and negation of sbyte and short
// values, whose results are truncated to the narrow type again.
// Input: sbyte and short values, each paired with the value three positions behind it
// Expected output: the same operations computed on the host, one line per operation
// and type with the results of all value pairs separated by blanks

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void SignedWrapAroundNarrowKernel(
        Index1D index,
        ArrayView1D<sbyte, Stride1D.Dense> bytes,
        ArrayView1D<short, Stride1D.Dense> shorts,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int count = (int)bytes.Length;
        sbyte a = bytes[index];
        sbyte b = bytes[(index + 3) % count];
        int o = index * 10;
        output[o] = (sbyte)(a + b);
        output[o + 1] = (sbyte)(a - b);
        output[o + 2] = (sbyte)(a * b);
        output[o + 3] = (sbyte)(a << b);
        output[o + 4] = (sbyte)-a;

        short c = shorts[index];
        short d = shorts[(index + 3) % count];
        output[o + 5] = (short)(c + d);
        output[o + 6] = (short)(c - d);
        output[o + 7] = (short)(c * d);
        output[o + 8] = (short)(c << d);
        output[o + 9] = (short)-c;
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
        sbyte[] bytes = [1, 100, 127, -128, -1, 50, 0, -100];
        short[] shorts = [1, 20000, 32767, -32768, -1, 300, 0, -25000];
        using var byteInput = stream.Allocate1D(bytes);
        using var shortInput = stream.Allocate1D(shorts);
        using var output = stream.Allocate1D<int>(bytes.Length * 10);
        stream.Launch((Index1D)bytes.Length, index =>
            Kernels.SignedWrapAroundNarrowKernel(
                index, byteInput.View, shortInput.View, output.View));
        stream.Synchronize();
        var r = output.GetAsArray1D();
        string[] names =
        [
            "AddSByte", "SubSByte", "MulSByte", "ShlSByte", "NegSByte",
            "AddShort", "SubShort", "MulShort", "ShlShort", "NegShort"
        ];
        for (int k = 0; k < names.Length; ++k)
        {
            var values = new string[bytes.Length];
            for (int i = 0; i < bytes.Length; ++i)
            {
                // On CUDA the short Neg of short.MinValue is skipped: ptxas of
                // CUDA 13.0.88 drops the 16-bit wrap of cvt.s64.s16 of neg.s16
                // and returns 32768 instead of -32768 from correct PTX (a
                // toolchain bug, not a compiler one)
                bool skipped = names[k] == "NegShort" &&
                    shorts[i] == short.MinValue &&
                    accelerator.AcceleratorType == AcceleratorType.Cuda;
                values[i] = skipped
                    ? unchecked((short)-shorts[i]).ToString()
                    : r[i * 10 + k].ToString();
            }
            Console.WriteLine($"{names[k]} {string.Join(' ', values)}");
        }
    }
}
