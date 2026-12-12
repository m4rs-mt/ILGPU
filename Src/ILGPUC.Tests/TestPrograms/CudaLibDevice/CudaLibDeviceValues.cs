// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CudaLibDeviceValues.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: CudaLibDeviceValues
// CudaLibDevice functions run on the CUDA backend and return the values of the CUDA
// math API: Atan2(y, x) takes the y coordinate first, Sad(int, int, uint) has an
// unsigned result, Pow(x, int) is pow(x, (double)n), the out parameters of sincosf,
// frexp, modff and remquo receive their results, and the half round trip is exact
// for values of binary16. Every line is one result; the inexact results are scaled
// by 1000 and rounded half up.

using System;
using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Cuda;

static class Kernels
{
    internal const int NumResults = 19;

    static long Scaled(double value) => (long)Math.Floor(value * 1000.0 + 0.5);

    public static void CudaLibDeviceValuesKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        if (!CudaLibDevice.IsSupported)
            return;

        // Atan2(y, x): atan2(1, 0) is pi / 2 and atan2(0, 1) is 0.
        output[0] = Scaled(CudaLibDevice.Atan2(1.0f, 0.0f));
        output[1] = Scaled(CudaLibDevice.Atan2(0.0f, 1.0f));
        output[2] = Scaled(CudaLibDevice.Atan2(1.0, 0.0));

        // The sum |-5 - 3| + 4000000000 does not fit into an int.
        output[3] = CudaLibDevice.Sad(-5, 3, 4000000000u);

        // Pow(x, int) with negative and positive exponents.
        output[4] = Scaled(CudaLibDevice.Pow(2.0f, 10));
        output[5] = Scaled(CudaLibDevice.Pow(2.0, -2));
        output[6] = Scaled(CudaLibDevice.Pow(0.5f, 3));

        // Out parameters.
        CudaLibDevice.SinCos(1.0f, out float sin, out float cos);
        output[7] = Scaled(sin);
        output[8] = Scaled(cos);
        double mantissa = CudaLibDevice.Frexp(-12.0, out int exponent);
        output[9] = Scaled(mantissa);
        output[10] = exponent;
        float fraction = CudaLibDevice.Modf(3.25f, out float integral);
        output[11] = Scaled(fraction);
        output[12] = Scaled(integral);
        float remainder = CudaLibDevice.RemQuo(7.0f, 2.0f, out int quotient);
        output[13] = Scaled(remainder);
        output[14] = quotient & 7;
        CudaLibDevice.SinCosPi(0.5, out double sinPi, out double cosPi);
        output[15] = Scaled(sinPi);
        output[16] = Scaled(cosPi);

        // 0.1 rounds to the nearest value of binary16, 0.0999755859375, and 1.5 is a
        // value of binary16 that the round trip returns unchanged.
        output[17] = Scaled(CudaLibDevice.HalfToFloat(
            CudaLibDevice.FloatToHalfRoundEven(0.1f)));
        output[18] = Scaled(CudaLibDevice.HalfToFloat(
            CudaLibDevice.FloatToHalfRoundEven(1.5f)));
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

        using var output = stream.Allocate1D<long>(Kernels.NumResults);
        stream.Launch(
            (Index1D)1,
            index => Kernels.CudaLibDeviceValuesKernel(index, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}
