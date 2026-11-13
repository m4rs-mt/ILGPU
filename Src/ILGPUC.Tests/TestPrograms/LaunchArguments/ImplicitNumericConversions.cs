// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ImplicitNumericConversions.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: kernel arguments whose types differ from the types of their
// kernel parameters and convert to them implicitly: literals, locals and
// constant expressions, passed in order and by name. Each line prints the
// name of a parameter and the value the kernel received.
// Expected output: intToFloat 3, intToLong -5, longToFloat 7, byteToInt 200,
// sbyteToInt -3, charToInt 65, constToFloat 8, localToFloat 9, named 4,
// optional 6

using System;
using System.Globalization;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void ScalarKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> output,
        float intToFloat,
        long intToLong,
        float longToFloat,
        int byteToInt,
        int sbyteToInt,
        int charToInt,
        float constToFloat,
        float localToFloat)
    {
        output[0] = intToFloat;
        output[1] = intToLong;
        output[2] = longToFloat;
        output[3] = byteToInt;
        output[4] = sbyteToInt;
        output[5] = charToInt;
        output[6] = constToFloat;
        output[7] = localToFloat;
    }

    public static void NamedKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> output,
        float named,
        float optional = 6)
    {
        output[0] = named;
        output[1] = optional;
    }
}

static class Program
{
    const int Two = 2;

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var scalars = stream.Allocate1D<float>(8);
        var scalarView = scalars.View;
        long seven = 7;
        byte twoHundred = 200;
        sbyte minusThree = -3;
        int nine = 9;
        stream.Launch(
            (Index1D)1,
            i => Kernels.ScalarKernel(
                i,
                scalarView,
                3,
                -5,
                seven,
                twoHundred,
                minusThree,
                'A',
                Two * 4,
                nine));
        stream.Synchronize();
        Print(
            scalars.GetAsArray1D(),
            "intToFloat",
            "intToLong",
            "longToFloat",
            "byteToInt",
            "sbyteToInt",
            "charToInt",
            "constToFloat",
            "localToFloat");

        using var named = stream.Allocate1D<float>(2);
        var namedView = named.View;
        stream.Launch(
            (Index1D)1,
            i => Kernels.NamedKernel(i, named: 4, output: namedView));
        stream.Synchronize();
        Print(named.GetAsArray1D(), "named", "optional");
    }

    static void Print(float[] values, params string[] names)
    {
        for (int i = 0; i < names.Length; ++i)
        {
            Console.WriteLine(
                names[i] + " " + values[i].ToString(CultureInfo.InvariantCulture));
        }
    }
}
