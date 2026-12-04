// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Initializers.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: LocalArray Initializers
// Kernels read and write local arrays created with array initializers of
// primitive types and enums, which the C# compiler copies from constant data
// with RuntimeHelpers.InitializeArray: one kernel reads integer, bool and enum
// tables, also of enums with byte and ulong underlying types, one reads a float
// table, and one writes into initialized arrays, also in a loop that creates a
// fresh array in every iteration, and reads a two-element array, which the C#
// compiler fills with element stores. Every thread reads its own elements.
// Expected output: the results of the kernels in .NET
using System;
using ILGPU;
using ILGPU.Runtime;

enum Level : byte
{
    Low = 1,
    High = 200,
}

enum Wide : ulong
{
    None = 0,
    Middle = 1UL << 40,
    Top = ulong.MaxValue,
}

static class Kernels
{
    public static void IntegerTablesKernel(
        Index1D index, ArrayView1D<long, Stride1D.Dense> o)
    {
        int i = index;
        byte[] u8 = [1, 200, 3, 255, 5];
        sbyte[] s8 = [-1, 2, -128, 127, -5];
        short[] s16 = [-300, 2, short.MinValue, short.MaxValue, 5];
        ushort[] u16 = [1, 65535, 3, 40000, 5];
        char[] c16 = ['a', 'Z', '0', '\u00e9', '\uffff'];
        int[] s32 = [-1, 100000, int.MinValue, int.MaxValue, 7];
        uint[] u32 = [1, 4000000000, 3, uint.MaxValue, 5];
        long[] s64 = [-1, 1L << 40, long.MinValue, long.MaxValue, 9];
        ulong[] u64 = [1, ulong.MaxValue, 3, 1UL << 63, 5];
        bool[] flags = [true, false, false, true, true];
        DayOfWeek[] days =
        [
            DayOfWeek.Monday,
            DayOfWeek.Sunday,
            DayOfWeek.Saturday,
            DayOfWeek.Friday,
            DayOfWeek.Tuesday,
        ];
        Level[] levels = [Level.High, Level.Low, Level.High, Level.High, Level.Low];
        Wide[] wides = [Wide.Top, Wide.None, Wide.Middle, Wide.Top, Wide.None];
        o[i] = u8[i];
        o[5 + i] = s8[i];
        o[10 + i] = s16[i];
        o[15 + i] = u16[i];
        o[20 + i] = c16[i];
        o[25 + i] = s32[i];
        o[30 + i] = u32[i];
        o[35 + i] = s64[i];
        o[40 + i] = (long)u64[i];
        o[45 + i] = flags[i] ? 1 : 0;
        o[50 + i] = (long)days[i];
        o[55 + i] = (long)levels[i];
        o[60 + i] = (long)wides[i];
    }

    public static void FloatTableKernel(
        Index1D index, ArrayView1D<float, Stride1D.Dense> o)
    {
        int i = index;
        float[] values = [1.5f, -2.25f, 3.0e38f, 0.1f, 1024f];
        o[i] = values[i];
    }

    public static void WritesKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> o)
    {
        int i = index;
        int[] table = [5, 6, 7, 8];
        table[i & 3] += 10 * (i + 1);
        int sum = 0;
        for (int k = 0; k < 3; ++k)
        {
            int[] fresh = [1, 2, 3, 4];
            fresh[(i + k) & 3] += 100 * (k + 1);
            sum += fresh[0] + fresh[1] * 2 + fresh[2] * 3 + fresh[3] * 4;
        }
        int[] two = [3, 4];
        o[i] = table[0] + table[1] * 2 + table[2] * 3 + table[3] * 4;
        o[5 + i] = sum;
        o[10 + i] = two[i & 1];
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

        using var output0 = stream.Allocate1D<long>(65);
        stream.Launch(
            (Index1D)5,
            index => Kernels.IntegerTablesKernel(index, output0.View));
        stream.Synchronize();
        foreach (var v in output0.GetAsArray1D())
            Console.WriteLine(v);

        using var output1 = stream.Allocate1D<float>(5);
        stream.Launch(
            (Index1D)5,
            index => Kernels.FloatTableKernel(index, output1.View));
        stream.Synchronize();
        foreach (var v in output1.GetAsArray1D())
            Console.WriteLine(v);

        using var output2 = stream.Allocate1D<int>(15);
        stream.Launch(
            (Index1D)5,
            index => Kernels.WritesKernel(index, output2.View));
        stream.Synchronize();
        foreach (var v in output2.GetAsArray1D())
            Console.WriteLine(v);
    }
}
