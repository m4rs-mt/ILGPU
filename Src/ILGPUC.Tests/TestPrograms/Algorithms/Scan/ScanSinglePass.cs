// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ScanSinglePass.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ScanSinglePass
// Scans use the single-pass kernel only on Cuda. This program launches the kernel
// itself (ScanKernels.SinglePassScan) with the co-resident group count that the scan
// uses, so that it also runs on other accelerators: each group takes a ticket in the
// order in which the groups start and waits only for groups that started before it.
// Expected output: "<kind> n <n> mismatches 0" for inclusive and exclusive scans of
// n in 1, 1000, 1048579.

using System;
using ILGPU;
using ILGPU.CodeGeneration.Algorithms;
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

        foreach (int n in new[] { 1, 1000, 1_048_579 })
        {
            var input = new int[n];
            for (int i = 0; i < n; ++i)
                input[i] = (i * 7 + 3) % 11 - 5;
            using var source = stream.Allocate1D<int>(n);
            using var target = stream.Allocate1D<int>(n);
            using var carry = stream.Allocate1D<int>(1);
            using var counters = stream.Allocate1D<int>(2);
            source.View.CopyFromCPU(stream, input);

            foreach (bool inclusive in new[] { true, false })
            {
                counters.View.MemSetToZero(stream);
                long tileSize = ScanKernels.GetTileSize(
                    n,
                    AlgorithmSupport.GetCoResidentNumGroups(stream, n));
                int numTiles = ScanKernels.GetNumTiles(n, tileSize);
                if (inclusive)
                {
                    RunInclusive(stream, source.View, target.View, carry.View,
                        counters.View, n, tileSize, numTiles, (a, b) => a + b);
                }
                else
                {
                    RunExclusive(stream, source.View, target.View, carry.View,
                        counters.View, n, tileSize, numTiles, (a, b) => a + b);
                }
                stream.Synchronize();

                var actual = target.GetAsArray1D();
                int mismatches = 0, sum = 0;
                for (int i = 0; i < n; ++i)
                {
                    if (inclusive) sum += input[i];
                    if (actual[i] != sum) ++mismatches;
                    if (!inclusive) sum += input[i];
                }
                string kind = inclusive ? "inclusive" : "exclusive";
                Console.WriteLine($"{kind} n {n} mismatches {mismatches}");
            }
        }
    }

    static void RunInclusive(
        AcceleratorStream stream,
        ArrayView<int> source,
        ArrayView<int> target,
        ArrayView<int> carry,
        ArrayView<int> counters,
        long n,
        long tileSize,
        int numTiles,
        Func<int, int, int> operation)
    {
        var dense = source.AsDense();
        var denseTarget = target.AsDense();
        stream.Launch(KernelConfig.ForGroups(numTiles), _ =>
            ScanKernels.SinglePassScan<
                int,
                Stride1D.Dense,
                Stride1D.Dense,
                ScanPredicates.InclusiveScan>(
                dense, denseTarget, carry, counters, n, tileSize, 0, operation));
    }

    static void RunExclusive(
        AcceleratorStream stream,
        ArrayView<int> source,
        ArrayView<int> target,
        ArrayView<int> carry,
        ArrayView<int> counters,
        long n,
        long tileSize,
        int numTiles,
        Func<int, int, int> operation)
    {
        var dense = source.AsDense();
        var denseTarget = target.AsDense();
        stream.Launch(KernelConfig.ForGroups(numTiles), _ =>
            ScanKernels.SinglePassScan<
                int,
                Stride1D.Dense,
                Stride1D.Dense,
                ScanPredicates.ExclusiveScan>(
                dense, denseTarget, carry, counters, n, tileSize, 0, operation));
    }
}
