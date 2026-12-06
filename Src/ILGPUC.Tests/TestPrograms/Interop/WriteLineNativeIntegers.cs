// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WriteLineNativeIntegers.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: WriteLineNativeIntegers
// A kernel writes native integers made from integers, which are untyped
// pointers in the IR, with their signedness. One of them is written twice.
// Another kernel writes native integers that are not made from integers in
// the kernel: elements of a view and the field of an element.

using System;
using ILGPU;
using ILGPU.Runtime;

struct Tagged
{
    public int Tag;
    public nuint Value;
}

static class Kernels
{
    public static void NativeIntegersKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int value = data[index];
        nint native = (nint)value;
        if (index.X == 0)
        {
            Interop.WriteLine(
                "{0} {1} {2} {3}",
                native,
                (nuint)value,
                (nint)(value * 3L),
                native);
        }
        data[index] = value + 1;
    }

    public static void NativeIntegerValuesKernel(
        Index1D index,
        ArrayView1D<nint, Stride1D.Dense> values,
        ArrayView1D<Tagged, Stride1D.Dense> fields)
    {
        if (index.X == 0)
        {
            Interop.WriteLine(
                "{0} {1} {2}",
                values[index],
                values[index + 1],
                fields[index].Value);
        }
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

        using var buffer = stream.Allocate1D(new[] { -2, 7 });
        var view = buffer.View;
        stream.Launch((Index1D)2, index => Kernels.NativeIntegersKernel(index, view));
        stream.Synchronize();

        using var values = stream.Allocate1D(new nint[] { 7, -3 });
        var valuesView = values.View;
        using var fields = stream.Allocate1D(
            new[] { new Tagged { Tag = 1, Value = unchecked((nuint)(-5)) } });
        var fieldsView = fields.View;
        stream.Launch(
            (Index1D)1,
            index => Kernels.NativeIntegerValuesKernel(index, valuesView, fieldsView));
        stream.Synchronize();

        foreach (var v in buffer.GetAsArray1D())
            Console.WriteLine(v);
    }
}
