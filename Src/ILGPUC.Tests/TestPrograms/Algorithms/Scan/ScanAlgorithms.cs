// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ScanAlgorithms.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ScanAlgorithms (with ScanChecks.cs)
// Runs inclusive and exclusive scans on the default device for lengths that end inside
// a warp, a group and a tile (ScanChecks.Run) and prints the mismatches against a CPU
// reference for each length. n = 1000 on a CPU device with more cores than SIMD lanes
// launches more tiles than threads per group (the old multi-pass scan threw). A target
// that is longer than the source is rejected.
// Expected output: "n <n> mismatches 0" for n in 1, 2, 31, 64, 65, 1000, 1048579,
// then "longer target rejected target".

using System;
using ILGPU;
using ILGPU.Runtime;
using ILGPU.ScanReduce;

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        foreach (int n in new[] { 1, 2, 31, 64, 65, 1000, 1_048_579 })
        {
            int mismatches = ScanChecks.Run(accelerator, stream, n);
            Console.WriteLine($"n {n} mismatches {mismatches}");
        }

        try
        {
            using var source = stream.Allocate1D<int>(4);
            using var target = stream.Allocate1D<int>(8);
            stream.InclusiveScan(source.View, target.View, 0, (a, b) => a + b);
            Console.WriteLine("longer target accepted");
        }
        catch (ArgumentOutOfRangeException exception)
        {
            Console.WriteLine($"longer target rejected {exception.ParamName}");
        }
    }
}
