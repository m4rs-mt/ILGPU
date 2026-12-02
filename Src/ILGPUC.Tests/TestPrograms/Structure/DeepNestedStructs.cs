// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: DeepNestedStructs.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: DeepNestedStructs
// A kernel reads, writes and takes references to the fields of a structure
// nested four times, copies nested structures out of it and assigns them.
// Expected output: the values .NET computes for the same code, 2 lines per
// index.

using System;
using ILGPU;
using ILGPU.Runtime;

struct Level4 { public int A; public int B; }
struct Level3 { public int A; public Level4 B; }
struct Level2 { public int A; public Level3 B; }
struct Level1 { public int A; public Level2 B; }

static class Kernels
{
    public static void DeepNestedKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int x = index.X;
        var s = new Level1
        {
            A = x,
            B = new Level2
            {
                A = 1,
                B = new Level3 { A = 2, B = new Level4 { A = 3, B = x + 4 } },
            },
        };
        int read = s.B.B.B.B;
        s.B.B.B.A = x * 2;
        ref var level3 = ref s.B.B;
        level3.A += 1;
        output[index * 2] = read * 1000 + s.B.B.B.A * 100 + s.B.B.A * 10 + s.A;

        Level3 copy = s.B.B;
        copy.B.B += 10;
        s.B.B.B = new Level4 { A = x * 5, B = x * 6 };
        level3.B.B += 1;
        output[index * 2 + 1] = copy.B.B * 1000 + s.B.B.B.A * 100 + s.B.B.B.B * 10 + copy.A;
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

        using var buffer = stream.Allocate1D<int>(8);
        stream.Launch((Index1D)4, index => Kernels.DeepNestedKernel(index, buffer.View));
        stream.Synchronize();

        foreach (var value in buffer.GetAsArray1D())
            Console.WriteLine(value);
    }
}
