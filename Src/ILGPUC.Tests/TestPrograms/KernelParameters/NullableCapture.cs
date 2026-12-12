// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NullableCapture.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: NullableCapture
// An inline kernel capturing an int? local. Launchers cannot pass
// Nullable<T>, so the build rejects the capture with ILGPU1103.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        using var output = stream.Allocate1D<int>(2);
        var view = output.View;

        int? value = 3;
        stream.Launch((Index1D)1, i =>
        {
            view[0] = value.HasValue ? 1 : 0;
            view[1] = value.GetValueOrDefault();
        });
        stream.Synchronize();
        var result = output.GetAsArray1D();
        Console.WriteLine($"capture {result[0]} {result[1]}");
    }
}
