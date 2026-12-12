// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ImplicitUserConversions.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: kernel arguments that convert to their kernel parameters
// through user-defined implicit operators, to a float, to a structure and from
// a buffer to its view, and the constant 0 passed to an enum parameter with a
// long underlying type. Each line prints the name of a parameter and the value
// the kernel received. The enum parameter comes first, so that a launcher that
// passes its zero as a 4-byte argument shifts the arguments after it.
// Expected output: userToFloat 2.5, userToStruct 1.25, zeroToEnum 0

using System;
using System.Globalization;
using ILGPU;
using ILGPU.Runtime;

struct Tenths
{
    public int Value;

    public static implicit operator float(Tenths tenths) => tenths.Value / 10f;
}

struct Meters
{
    public float Value;
}

struct Centimeters
{
    public int Value;

    public static implicit operator Meters(Centimeters centimeters) =>
        new Meters { Value = centimeters.Value / 100f };
}

enum Mode : long
{
    None,
    Wide = 1L << 40,
}

static class Kernels
{
    public static void UserKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> output,
        Mode zeroToEnum,
        float userToFloat,
        Meters userToStruct)
    {
        output[0] = userToFloat;
        output[1] = userToStruct.Value;
        output[2] = (long)zeroToEnum;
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

        using var output = stream.Allocate1D<float>(3);
        var tenths = new Tenths { Value = 25 };
        var centimeters = new Centimeters { Value = 125 };
        stream.Launch(
            (Index1D)1,
            i => Kernels.UserKernel(i, output, 0, tenths, centimeters));
        stream.Synchronize();

        var values = output.GetAsArray1D();
        string[] names = ["userToFloat", "userToStruct", "zeroToEnum"];
        for (int i = 0; i < names.Length; ++i)
        {
            Console.WriteLine(
                names[i] + " " + values[i].ToString(CultureInfo.InvariantCulture));
        }
    }
}
