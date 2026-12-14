// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ScanEmulated.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ScanEmulated (CPU, with ScanChecks.cs)
// Runs the scans on an emulated CPU device with warps and groups of two threads, so
// every scan kernel runs with groups of two threads: the multi-pass scan launches more
// tiles than threads per group, and its second pass scans the sums of the tiles in
// chunks. Needs more than two processors (the number of tiles follows the number of
// multiprocessors of the device).
// Expected output: tiles above group size True, n 1001 mismatches 0,
// n 65 mismatches 0

using System;
using ILGPU;
using ILGPU.CodeGeneration.Algorithms;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.CPU(2));
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        const int n = 1001;
        int numTiles = ScanKernels.GetNumTiles(
            n,
            ScanKernels.GetTileSize(n, AlgorithmSupport.GetDefaultNumGroups(stream, n)));
        Console.WriteLine(
            $"tiles above group size {numTiles > accelerator.MaxNumThreadsPerGroup}");
        Console.WriteLine($"n {n} mismatches {ScanChecks.Run(accelerator, stream, n)}");
        Console.WriteLine($"n 65 mismatches {ScanChecks.Run(accelerator, stream, 65)}");
    }
}
