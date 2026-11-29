// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelChecks.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: KernelChecks - pins that the argument checks of views and random
// number generators (ArgumentChecks), which throw on the host, compile in kernels
// (remapped to debug assertions) and pass for valid arguments: the 32-bit and 64-bit
// element indexers of 2D and 3D views, their sub views, the alignment of a view and
// the constructors and period shifts of all XorShift generators.
//
// Views: a view of 8 elements holding 0..7, viewed as 2x4 (linear = y * 2 + x) and
// as 2x2x2 (linear = z * 4 + y * 2 + x).

using System;
using ILGPU;
using ILGPU.Random;
using ILGPU.Runtime;

static class Kernels
{
    public static void ChecksKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        var view2D = data.As2DDenseXView(new LongIndex2D(2, 4));
        var view3D = data.As3DDenseXYView(new LongIndex3D(2, 2, 2));

        // 7 + 5 + 2
        output[0] = view2D[new LongIndex2D(1, 3)] + view2D[1L, 2L] +
            view2D[new Index2D(0, 1)];
        // 7 + 5 + 6
        output[1] = view3D[new LongIndex3D(1, 1, 1)] + view3D[1L, 0L, 1L] +
            view3D[new Index3D(0, 1, 1)];
        // The sub views start at linear index 4
        output[2] = view2D.SubView(new LongIndex2D(0, 2), new LongIndex2D(2, 2))[
            new LongIndex2D(1, 1)];
        output[3] = view3D.SubView(new LongIndex3D(0, 0, 1), new LongIndex3D(2, 2, 1))[
            1L, 1L, 0L];

        var random32 = new XorShift32(12345u);
        random32.ShiftPeriod(5);
        output[4] = random32.NextUInt();

        var random64 = new XorShift64Star(12345ul);
        random64.ShiftPeriod(7);
        output[5] = (long)random64.NextULong();

        var random128 = new XorShift128(1, 2, 3, 4);
        random128.ShiftPeriod(127);
        output[6] = random128.NextUInt();

        var random128Plus = new XorShift128Plus(0, 1);
        random128Plus.ShiftPeriod(0);
        output[7] = (long)random128Plus.NextULong();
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

        using var data = stream.Allocate1D<int>(8);
        data.CopyFromCPU(stream, new[] { 0, 1, 2, 3, 4, 5, 6, 7 });
        using var output = stream.Allocate1D<long>(8);

        stream.Launch(1, index => Kernels.ChecksKernel(index, data.View, output.View));
        stream.Synchronize();
        var values = output.GetAsArray1D();

        // The generators run on the host with the same arguments
        var random32 = new XorShift32(12345u);
        random32.ShiftPeriod(5);
        var random64 = new XorShift64Star(12345ul);
        random64.ShiftPeriod(7);
        var random128 = new XorShift128(1, 2, 3, 4);
        random128.ShiftPeriod(127);
        var random128Plus = new XorShift128Plus(0, 1);
        random128Plus.ShiftPeriod(0);

        Console.WriteLine($"view2D:{values[0]}");
        Console.WriteLine($"view3D:{values[1]}");
        Console.WriteLine($"subView2D:{values[2]}");
        Console.WriteLine($"subView3D:{values[3]}");
        Console.WriteLine($"xorShift32:{values[4] == random32.NextUInt()}");
        Console.WriteLine($"xorShift64Star:{values[5] == (long)random64.NextULong()}");
        Console.WriteLine($"xorShift128:{values[6] == random128.NextUInt()}");
        Console.WriteLine(
            $"xorShift128Plus:{values[7] == (long)random128Plus.NextULong()}");
    }
}
