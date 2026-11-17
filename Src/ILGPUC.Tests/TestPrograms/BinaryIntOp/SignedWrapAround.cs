// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SignedWrapAround.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: SignedWrapAround
// Signed integer arithmetic that wraps around, as C# defines it in unchecked
// code, followed by comparisons that a compiler could fold if it assumed that
// signed overflow cannot happen. One digit per input value.
// Expected output:
//   AddWrapCompare 1110000100
//   MulWrapDivBack 1101001101
//   LongShlMulSign 0001000011
//   NegMinValue 1111101111
//   HashCompare 1000100111
//   UIntHash 1000101111

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void SignedWrapAroundKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int w = input[index];
        int o = index * 6;
        int sum = w + int.MaxValue;
        output[o] = sum < w ? 1 : 0;
        int product = w * 65536;
        output[o + 1] = product / 65536 == w ? 1 : 0;
        long shifted = (long)w << 40;
        output[o + 2] = shifted * 1048576L < 0 ? 1 : 0;
        int negated = -w;
        output[o + 3] = negated > 0 || w >= 0 ? 1 : 0;
        ulong hash = (ulong)(long)w * 0x9E3779B97F4A7C15ul;
        output[o + 4] = hash > 0x7FFFFFFFFFFFFFFFul ? 1 : 0;
        uint u = (uint)w;
        uint mixed = u * 2654435761u + (u << 13) + uint.MaxValue;
        output[o + 5] = mixed > 0x7FFFFFFFu ? 1 : 0;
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
        int[] values = [1, 7, 40000, -1, -40000, int.MinValue, 0, 3, -32769, -2];
        using var input = stream.Allocate1D(values);
        using var output = stream.Allocate1D<int>(values.Length * 6);
        stream.Launch((Index1D)values.Length, index =>
            Kernels.SignedWrapAroundKernel(index, input.View, output.View));
        stream.Synchronize();
        var r = output.GetAsArray1D();
        string[] names = ["AddWrapCompare", "MulWrapDivBack", "LongShlMulSign", "NegMinValue", "HashCompare", "UIntHash"];
        for (int k = 0; k < names.Length; ++k)
        {
            var digits = new char[values.Length];
            for (int i = 0; i < values.Length; ++i)
                digits[i] = (char)('0' + r[i * 6 + k]);
            Console.WriteLine($"{names[k]} {new string(digits)}");
        }
    }
}
