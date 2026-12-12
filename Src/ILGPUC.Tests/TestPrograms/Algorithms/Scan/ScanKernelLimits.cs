// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ScanKernelLimits.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ScanKernelLimits (Metal, with ScanChecks.cs and AlgorithmKernelLimits.cs)
// Every algorithm kernel of the program is loaded again with a limit of 96 threads
// per group (three warps), below the limit of the device: the scans launch with groups
// that fit the loaded kernels, and their chunk loops stay uniform for lengths whose
// tiles end inside a chunk and inside a warp.
// Expected output: max 96 auto 96, group 96, then "n <n> mismatches 0" for n in 65,
// 1000, 100003, 1048579.

using System;
using System.Linq;
using ILGPU;
using ILGPU.Initialization;
using ILGPU.Runtime;
using ILGPU.Runtime.Metal;

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = (MetalAccelerator)context
            .GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        var kernels = AlgorithmKernelLimits.Limit(accelerator, 96);
        Console.WriteLine(
            $"max {kernels.Max(k => k.MaxNumThreadsPerGroup)} " +
            $"auto {kernels.Max(k => k.AutoGroupSize)}");

        using (var groups = stream.Allocate1D<int>(1000))
        {
            stream.Initialize(groups.View, index => Group.Dimension);
            stream.Synchronize();
            Console.WriteLine($"group {groups.GetAsArray1D().Max()}");
        }

        foreach (int n in new[] { 65, 1000, 100_003, 1_048_579 })
        {
            int mismatches = ScanChecks.Run(accelerator, stream, n);
            Console.WriteLine($"n {n} mismatches {mismatches}");
        }
    }
}
