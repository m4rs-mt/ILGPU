// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: DivAliasedGuards.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: DivAlias / DivAliasedGuards
// Divides by the SAME divisor value twice under different divergent masks.
// The first division sits inside a divergent if, so the CPU backend's
// divide-by-zero guard only accounts for the lanes the branch activates.
// The second division re-reads the very same divisor SSA value afterwards
// and must observe the REAL divisor in every lane, not the guard's filler.
// Layout (4 lanes):
//   numerators = [100, 200, 301, 406]
//   divisors   = [  5,   5,   7,   7]
//   if (index < 2): firstQuots = numerators / divisors  (lanes 0-1 only)
//   always:         secondQuots = numerators / divisors (all lanes)
// Expected output:
//   60   (firstQuots sum: 20 + 40; lanes 2-3 stay zero-initialized)
//   161  (secondQuots sum: 20 + 40 + 43 + 58 — proves the second division
//         saw divisors 5, 5, 7, 7, not the guard's injected ones)

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void DivAliasedGuardKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> numerators,
        ArrayView1D<int, Stride1D.Dense> divisors,
        ArrayView1D<int, Stride1D.Dense> firstQuots,
        ArrayView1D<int, Stride1D.Dense> secondQuots)
    {
        // One load feeds BOTH divisions: the divisor is a single SSA value.
        int divisor = divisors[index];

        // Divergent mask: only lanes 0-1 activate this branch, so the
        // backend's divide guard only accounts for lanes 0-1 here.
        if (index.X < 2)
            firstQuots[index] = numerators[index] / divisor;

        // Outside the branch, with the full mask: the divisor must still
        // hold its original per-lane values in EVERY lane.
        secondQuots[index] = numerators[index] / divisor;
    }
}

static class Program
{
    const int LaneCount = 4;

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var numerators = stream.Allocate1D(new[] { 100, 200, 301, 406 });
        using var divisors = stream.Allocate1D(new[] { 5, 5, 7, 7 });
        using var firstQuots = stream.Allocate1D<int>(LaneCount);
        using var secondQuots = stream.Allocate1D<int>(LaneCount);

        stream.Launch((Index1D)LaneCount,
            index => Kernels.DivAliasedGuardKernel(
                index, numerators.View, divisors.View,
                firstQuots.View, secondQuots.View));
        stream.Synchronize();

        int firstSum = 0;
        foreach (var v in firstQuots.GetAsArray1D())
            firstSum += v;

        int secondSum = 0;
        foreach (var v in secondQuots.GetAsArray1D())
            secondSum += v;

        Console.WriteLine(firstSum);
        Console.WriteLine(secondSum);
    }
}
