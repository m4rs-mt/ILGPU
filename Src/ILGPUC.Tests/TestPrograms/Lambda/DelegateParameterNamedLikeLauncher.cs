// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: DelegateParameterNamedLikeLauncher.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: DelegateParameterNamedLikeLauncher
// A host method launching a kernel that captures a delegate parameter also
// captures variables named like the leading parameters of the generated
// launchers (config, userExtent), which the lambda reads; userExtent is also
// the launch extent. The generated dispatch stub must not clash with them.
// Expected output: -1 -2 -3 -4 / 20 40 60 80 (one line each)

using System;
using ILGPU;
using ILGPU.Runtime;

static class Host
{
    public static void Apply(
        AcceleratorStream stream, ArrayView<int> config, int userExtent, Func<int, int> op)
    {
        stream.Launch(
            userExtent,
            index => config[index] = op(config[index]) + userExtent - userExtent);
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

        using var buffer = stream.Allocate1D<int>(new[] { 1, 2, 3, 4 });

        Host.Apply(stream, buffer.View, 4, v => -v);
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", buffer.GetAsArray1D()));

        Host.Apply(stream, buffer.View, 4, v => v * -20);
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", buffer.GetAsArray1D()));
    }
}
