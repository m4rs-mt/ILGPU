// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: UnsignedResultSignedUse.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: UnsignedResultSignedUse
// Results of unsigned divisions, remainders, shifts, Min, Max and conversions
// converted to the signed type of the same size and then divided, compared,
// shifted and widened as signed values, compared with the host's. The C-family
// backends compute these operations in unsigned types, whose results would be
// divided, compared, shifted and widened as unsigned values.
// Expected output:
//   mismatches 0

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Rows = 15;

    public static void UnsignedResultSignedUseKernel(
        Index1D index,
        ArrayView1D<uint, Stride1D.Dense> u32,
        ArrayView1D<ulong, Stride1D.Dense> u64,
        ArrayView1D<byte, Stride1D.Dense> u8,
        ArrayView1D<ushort, Stride1D.Dense> u16,
        ArrayView1D<int, Stride1D.Dense> i32,
        ArrayView1D<long, Stride1D.Dense> i64,
        ArrayView1D<long, Stride1D.Dense> result)
    {
        // Every row loads its operands, so that no two rows share a value
        int offset = index * Rows;
        result[offset + 0] = (int)Math.Min(u32[index], u32[index + 1]) / i32[index];
        result[offset + 1] = (int)Math.Max(u32[index], u32[index + 1]);
        result[offset + 2] = (int)(u32[index] / u32[index + 1]) / i32[index];
        result[offset + 3] = (int)(u32[index] % u32[index + 1]) / i32[index];
        result[offset + 4] = (int)(u32[index] >> 1) / i32[index];
        result[offset + 5] = (int)(u32[index] / u32[index + 1]) < i32[index] ? 1 : 0;
        result[offset + 6] = (int)(u32[index] / u32[index + 1]);
        result[offset + 7] = (long)(float)(int)(u32[index] / u32[index + 1]);
        result[offset + 8] = (int)(u32[index] / u32[index + 1]) >> 1;
        result[offset + 9] = (sbyte)Math.Min(u8[index], u8[index + 1]);
        result[offset + 10] = (short)Math.Max(u16[index], u16[index + 1]);
        result[offset + 11] = (long)(u64[index] / u64[index + 1]) / i64[index];
        result[offset + 12] = (long)Math.Min(u64[index], u64[index + 1]) / i64[index];
        result[offset + 13] = (int)(uint)i64[index] / i32[index];
        result[offset + 14] = (int)(uint)(u32[index] * 0.5f) / i32[index];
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

        uint[] u32 = [0xFFFFFFF0u, 3u, 0x80000001u, 1u, 0xFFFFFFFFu];
        ulong[] u64 =
            [0xFFFFFFFFFFFFFFF0ul, 3ul, 0x8000000000000001ul, 1ul, ulong.MaxValue];
        byte[] u8 = [200, 250, 10, 128, 255];
        ushort[] u16 = [40000, 50000, 5, 32768, 65535];
        int[] i32 = [-5, -3, 7, -2, 1];
        long[] i64 = [-1L, 0x1FFFFFFF0L, 7L, -2L, 1L];
        int lanes = u32.Length - 1;

        using var u32Buffer = stream.Allocate1D(u32);
        using var u64Buffer = stream.Allocate1D(u64);
        using var u8Buffer = stream.Allocate1D(u8);
        using var u16Buffer = stream.Allocate1D(u16);
        using var i32Buffer = stream.Allocate1D(i32);
        using var i64Buffer = stream.Allocate1D(i64);
        using var results = stream.Allocate1D<long>(lanes * Kernels.Rows);
        stream.Launch(
            (Index1D)lanes,
            index => Kernels.UnsignedResultSignedUseKernel(
                index,
                u32Buffer.View,
                u64Buffer.View,
                u8Buffer.View,
                u16Buffer.View,
                i32Buffer.View,
                i64Buffer.View,
                results.View));
        stream.Synchronize();

        var values = results.GetAsArray1D();
        int mismatches = 0;
        for (int k = 0; k < lanes; ++k)
        {
            uint a = u32[k], b = u32[k + 1];
            ulong la = u64[k], lb = u64[k + 1];
            int s = i32[k];
            long ls = i64[k];
            long[] expected =
            [
                (int)Math.Min(a, b) / s,
                (int)Math.Max(a, b),
                (int)(a / b) / s,
                (int)(a % b) / s,
                (int)(a >> 1) / s,
                (int)(a / b) < s ? 1 : 0,
                (int)(a / b),
                (long)(float)(int)(a / b),
                (int)(a / b) >> 1,
                (sbyte)Math.Min(u8[k], u8[k + 1]),
                (short)Math.Max(u16[k], u16[k + 1]),
                (long)(la / lb) / ls,
                (long)Math.Min(la, lb) / ls,
                (int)(uint)ls / s,
                (int)(uint)(a * 0.5f) / s,
            ];
            for (int j = 0; j < Kernels.Rows; ++j)
            {
                long value = values[k * Kernels.Rows + j];
                if (value != expected[j])
                {
                    Console.WriteLine(
                        $"lane {k} row {j}: {value}, expected {expected[j]}");
                    ++mismatches;
                }
            }
        }
        Console.WriteLine($"mismatches {mismatches}");
    }
}
