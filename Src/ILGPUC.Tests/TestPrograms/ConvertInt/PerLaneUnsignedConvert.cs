// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: PerLaneUnsignedConvert.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: PerLaneUnsignedConvert
// Per-lane conversions whose IR is marked unsigned (unsigned source or unsigned
// target) while the result type is signed, or vice versa, a uniform unsigned
// conversion and a per-lane sign extension. On the CPU, every result lands in
// a lane buffer of the signless storage type of the IR value. 19 threads cover
// a full and a partial batch of SIMD lanes.
// Every line is "<i>: <byte->long> <ushort->int> <uint->long> <byte->short>
// <int->ulong> <uint->float> <float->uint> <uint->ulong> <ushort->long>
// <uniform uint->long> <sbyte->long>".
// Expected output: see PerLaneUnsignedConvert_ProducesCorrectOutput.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void UnsignedConvertKernel(
        Index1D i,
        ArrayView<byte> bytes,
        ArrayView<ushort> ushorts,
        ArrayView<uint> uints,
        ArrayView<int> ints,
        ArrayView<float> floats,
        ArrayView<long> byteToLong,
        ArrayView<int> ushortToInt,
        ArrayView<long> uintToLong,
        ArrayView<short> byteToShort,
        ArrayView<ulong> intToULong,
        ArrayView<float> uintToFloat,
        ArrayView<uint> floatToUInt,
        ArrayView<ulong> uintToULong,
        ArrayView<long> ushortToLong)
    {
        byteToLong[i] = bytes[i] + 1L;
        ushortToInt[i] = ushorts[i] + 1;
        uintToLong[i] = uints[i] + 1L;
        byteToShort[i] = (short)(bytes[i] + 1);
        intToULong[i] = (ulong)ints[i] + 1UL;
        uintToFloat[i] = uints[i] + 0.5f;
        floatToUInt[i] = (uint)floats[i] + 1U;
        uintToULong[i] = uints[i] + 1UL;
        ushortToLong[i] = ushorts[i] + 1L;
    }

    // Separate kernel: Metal allows at most 31 buffer arguments per kernel
    public static void UniformAndSignedConvertKernel(
        Index1D i,
        ArrayView<sbyte> sbytes,
        ArrayView<long> sbyteToLong,
        ArrayView<long> uniformToLong,
        uint uniform)
    {
        sbyteToLong[i] = sbytes[i] * 2L;
        uniformToLong[i] = uniform + (long)(int)i;
    }
}

static class Program
{
    const int Length = 19;

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        var bytes = new byte[Length];
        var ushorts = new ushort[Length];
        var uints = new uint[Length];
        var ints = new int[Length];
        var floats = new float[Length];
        var sbytes = new sbyte[Length];
        for (int i = 0; i < Length; i++)
        {
            bytes[i] = (byte)(250 + i);
            ushorts[i] = (ushort)(65530 + i);
            uints[i] = 4000000000U + (uint)i * 256U;
            ints[i] = i - 3;
            floats[i] = 3000000000.0f + i * 1024.0f;
            sbytes[i] = (sbyte)(i * 13 - 120);
        }

        using var bytesBuffer = stream.Allocate1D(bytes);
        using var ushortsBuffer = stream.Allocate1D(ushorts);
        using var uintsBuffer = stream.Allocate1D(uints);
        using var intsBuffer = stream.Allocate1D(ints);
        using var floatsBuffer = stream.Allocate1D(floats);
        using var byteToLong = stream.Allocate1D<long>(Length);
        using var ushortToInt = stream.Allocate1D<int>(Length);
        using var uintToLong = stream.Allocate1D<long>(Length);
        using var byteToShort = stream.Allocate1D<short>(Length);
        using var intToULong = stream.Allocate1D<ulong>(Length);
        using var uintToFloat = stream.Allocate1D<float>(Length);
        using var floatToUInt = stream.Allocate1D<uint>(Length);
        using var uintToULong = stream.Allocate1D<ulong>(Length);
        using var ushortToLong = stream.Allocate1D<long>(Length);
        using var uniformToLong = stream.Allocate1D<long>(Length);
        using var sbytesBuffer = stream.Allocate1D(sbytes);
        using var sbyteToLong = stream.Allocate1D<long>(Length);

        stream.Launch((Index1D)Length, i => Kernels.UnsignedConvertKernel(
            i,
            bytesBuffer.View,
            ushortsBuffer.View,
            uintsBuffer.View,
            intsBuffer.View,
            floatsBuffer.View,
            byteToLong.View,
            ushortToInt.View,
            uintToLong.View,
            byteToShort.View,
            intToULong.View,
            uintToFloat.View,
            floatToUInt.View,
            uintToULong.View,
            ushortToLong.View));
        stream.Launch((Index1D)Length, i => Kernels.UniformAndSignedConvertKernel(
            i,
            sbytesBuffer.View,
            sbyteToLong.View,
            uniformToLong.View,
            4000000000U));
        stream.Synchronize();

        var r0 = byteToLong.GetAsArray1D();
        var r1 = ushortToInt.GetAsArray1D();
        var r2 = uintToLong.GetAsArray1D();
        var r3 = byteToShort.GetAsArray1D();
        var r4 = intToULong.GetAsArray1D();
        var r5 = uintToFloat.GetAsArray1D();
        var r6 = floatToUInt.GetAsArray1D();
        var r7 = uintToULong.GetAsArray1D();
        var r8 = ushortToLong.GetAsArray1D();
        var r9 = uniformToLong.GetAsArray1D();
        var r10 = sbyteToLong.GetAsArray1D();
        for (int i = 0; i < Length; i++)
        {
            Console.WriteLine(
                $"{i}: {r0[i]} {r1[i]} {r2[i]} {r3[i]} {r4[i]} " +
                $"{(ulong)r5[i]} {r6[i]} {r7[i]} {r8[i]} {r9[i]} {r10[i]}");
        }
    }
}
