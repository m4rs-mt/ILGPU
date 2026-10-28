// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: HalfNativeIntNonFinite.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: HalfNativeIntNonFinite
// Known limitation: nint.CreateSaturating(Half) is compiled from the framework, which
// converts the half-precision value with the plain conversion to nint. On the host
// that conversion saturates (NaN to 0, infinities to the bounds of nint), but the
// plain conversion of a kernel is the conversion of the device: it saturates only if
// the device does so (Metal converts infinities and NaN to 0). nuint.CreateSaturating
// and Half.ConvertToInteger<nint> saturate on all backends (see
// HalfNativeIntConversions). Each lane prints the results of nint.CreateSaturating,
// nuint.CreateSaturating and Half.ConvertToInteger<nint>.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    internal const int NumResults = 3;

    internal static long Result(Half h, int k) =>
        k switch
        {
            0 => (long)nint.CreateSaturating(h),
            1 => (long)nuint.CreateSaturating(h),
            _ => (long)Half.ConvertToInteger<nint>(h),
        };

    public static void HalfNativeIntNonFiniteKernel(
        Index1D index,
        ArrayView1D<Half, Stride1D.Dense> halfs,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        for (int k = 0; k < NumResults; ++k)
            output[index * NumResults + k] = Result(halfs[index], k);
    }
}

static class Program
{
    internal static readonly Half[] X =
    [
        Half.NaN, Half.PositiveInfinity, Half.NegativeInfinity, Half.MaxValue,
        Half.MinValue, (Half)1.5f,
    ];

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var halfs = stream.Allocate1D(X);
        using var output = stream.Allocate1D<long>(Kernels.NumResults * X.Length);
        stream.Launch((Index1D)X.Length, index => Kernels.HalfNativeIntNonFiniteKernel(index, halfs.View, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}
