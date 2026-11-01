// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SmallUnsignedLoads.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: SmallUnsignedLoads
// Kernel reads byte, ushort and char values of 128 and more from parameters,
// views, references, local arrays, fields of parameters and of view elements,
// static readonly fields and helper results, and merges them in a conditional.
// Each value is stored widened, compared with 100, divided by 3 and shifted
// right by 1, which needs the value extended with zeros. A static sbyte field
// extends with its sign.
// Expected output:
//   mismatches 0

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

struct Packed
{
    public byte B;
    public ushort U;
    public char C;
}

static class Constants
{
    public static readonly byte B = 200;
    public static readonly ushort U = 40000;
    public static readonly char C = '鱀';
    public static readonly sbyte S = -56;
}

static class Kernels
{
    public const int Paths = 19;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static byte LoadByte(ArrayView1D<byte, Stride1D.Dense> view, int index) =>
        view[index];

    [MethodImpl(MethodImplOptions.NoInlining)]
    static byte NarrowByte(int value) => (byte)(value + 199);

    static void Store(ArrayView1D<long, Stride1D.Dense> output, int o, int value)
    {
        output[o] = value;
        output[o + 1] = value > 100 ? 1 : 0;
        output[o + 2] = value / 3;
        output[o + 3] = value >> 1;
    }

    public static void SmallUnsignedLoadsKernel(
        Index1D index,
        ArrayView1D<byte, Stride1D.Dense> bytes,
        ArrayView1D<ushort, Stride1D.Dense> ushorts,
        ArrayView1D<char, Stride1D.Dense> chars,
        ArrayView1D<Packed, Stride1D.Dense> packedView,
        Packed packed,
        byte pb,
        ushort pu,
        char pc,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int o = index * Paths * 4;
        ref byte reference = ref bytes[index];
        byte[] localBytes = new byte[2];
        ushort[] localUShorts = new ushort[2];
        char[] localChars = new char[2];
        localBytes[1] = bytes[index];
        localUShorts[1] = ushorts[index];
        localChars[1] = chars[index];

        Store(output, o, pb);
        Store(output, o + 4, pu);
        Store(output, o + 8, pc);
        Store(output, o + 12, bytes[index]);
        Store(output, o + 16, ushorts[index]);
        Store(output, o + 20, chars[index]);
        Store(output, o + 24, reference);
        Store(output, o + 28, localBytes[1]);
        Store(output, o + 32, localUShorts[1]);
        Store(output, o + 36, localChars[1]);
        Store(output, o + 40, packed.B);
        Store(output, o + 44, packed.U);
        Store(output, o + 48, packed.C);
        Store(output, o + 52, packedView[index].B);
        Store(output, o + 56, Constants.B);
        Store(output, o + 60, Constants.U);
        Store(output, o + 64, LoadByte(bytes, index));
        Store(output, o + 68, NarrowByte(index));
        Store(output, o + 72, index % 2 == 0 ? bytes[index] : Constants.S);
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

        byte[] byteValues = [200, 128, 255, 7];
        ushort[] ushortValues = [40000, 32768, 65535, 7];
        char[] charValues = ['鱀', '耀', '￿', '\u0007'];
        var packedValues = new Packed[4];
        for (int i = 0; i < 4; ++i)
            packedValues[i].B = byteValues[i];
        var packed = new Packed { B = 200, U = 40000, C = '鱀' };

        using var bytes = stream.Allocate1D(byteValues);
        using var ushorts = stream.Allocate1D(ushortValues);
        using var chars = stream.Allocate1D(charValues);
        using var packedView = stream.Allocate1D(packedValues);
        using var output = stream.Allocate1D<long>(4 * Kernels.Paths * 4);
        stream.Launch(
            (Index1D)4,
            index => Kernels.SmallUnsignedLoadsKernel(
                index,
                bytes.View,
                ushorts.View,
                chars.View,
                packedView.View,
                packed,
                200,
                40000,
                '鱀',
                output.View));
        stream.Synchronize();

        var data = output.GetAsArray1D();
        int mismatches = 0;
        for (int i = 0; i < 4; ++i)
        {
            int[] expected =
            [
                200, 40000, 40000,
                byteValues[i], ushortValues[i], charValues[i],
                byteValues[i],
                byteValues[i], ushortValues[i], charValues[i],
                200, 40000, 40000,
                byteValues[i],
                200, 40000,
                byteValues[i], (byte)(i + 199),
                i % 2 == 0 ? byteValues[i] : -56,
            ];
            for (int p = 0; p < Kernels.Paths; ++p)
            {
                int value = expected[p];
                long[] values = [value, value > 100 ? 1 : 0, value / 3, value >> 1];
                for (int k = 0; k < 4; ++k)
                {
                    long actual = data[(i * Kernels.Paths + p) * 4 + k];
                    if (actual == values[k])
                        continue;
                    ++mismatches;
                    Console.WriteLine(
                        $"FAIL lane {i} path {p} part {k} exp={values[k]} " +
                        $"act={actual}");
                }
            }
        }
        Console.WriteLine($"mismatches {mismatches}");
    }
}
