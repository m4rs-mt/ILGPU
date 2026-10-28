// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: HalfNativeIntConversions.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: HalfNativeIntConversions
// Conversions between Half and the native-sized integers nint and nuint (the
// explicit, checked and generic conversions) match System.Half on the host.
// Checked conversions and the generic conversions of nint are applied to finite
// values in range. The conversions of nuint and ConvertToInteger saturate, so NaN
// converts to 0 and infinities to the bounds of the integer type. Each lane prints
// the integer results and the bits of the Half results (-1 for NaN).

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    internal const int NumResults = 14;

    internal static long Bits(Half value) =>
        Half.IsNaN(value) ? -1 : BitConverter.HalfToUInt16Bits(value);

    internal static long Result(Half h, int i, int k)
    {
        var c = Half.IsFinite(h) ? h : Half.Zero;
        var a = Half.Abs(c);
        return k switch
        {
            0 => (long)(nint)c,
            1 => checked((long)(nint)c),
            2 => (long)(nuint)a,
            3 => checked((long)(nuint)a),
            4 => (long)nint.CreateSaturating(c),
            5 => (long)nuint.CreateSaturating(h),
            6 => (long)nint.CreateTruncating(c),
            7 => (long)nuint.CreateTruncating(a),
            8 => Bits((Half)(nint)i),
            9 => Bits((Half)(nuint)(uint)i),
            10 => Bits(Half.CreateChecked((nint)i)),
            11 => Bits(Half.CreateSaturating((nuint)(uint)i)),
            12 => Bits(Half.CreateTruncating((nint)i * 3)),
            _ => (long)Half.ConvertToInteger<nint>(h),
        };
    }

    public static void HalfNativeIntConversionsKernel(
        Index1D index,
        ArrayView1D<Half, Stride1D.Dense> halfs,
        ArrayView1D<int, Stride1D.Dense> ints,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        for (int k = 0; k < NumResults; ++k)
            output[index * NumResults + k] = Result(halfs[index], ints[index], k);
    }
}

static class Program
{
    internal static readonly Half[] X =
    [
        (Half)1.5f, (Half)(-2.5f), Half.MaxValue, Half.MinValue, Half.NaN,
        Half.PositiveInfinity, Half.NegativeInfinity, Half.NegativeZero, (Half)1000.75f,
        (Half)0.1f, (Half)300.0f, (Half)(-300.0f),
    ];

    internal static readonly int[] Y =
    [
        0, 1, -1, 65519, 65520, -70000, 2049, int.MaxValue, int.MinValue, 255, 12345,
        -2051,
    ];

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var halfs = stream.Allocate1D(X);
        using var ints = stream.Allocate1D(Y);
        using var output = stream.Allocate1D<long>(Kernels.NumResults * X.Length);
        stream.Launch((Index1D)X.Length, index => Kernels.HalfNativeIntConversionsKernel(index, halfs.View, ints.View, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}
