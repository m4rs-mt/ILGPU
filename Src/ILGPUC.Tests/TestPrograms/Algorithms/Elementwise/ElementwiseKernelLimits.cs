// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ElementwiseKernelLimits.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ElementwiseKernelLimits (Metal, with AlgorithmKernelLimits.cs)
// Every algorithm kernel of the program is loaded again with a limit of 96 threads
// per group, below the limit of the device: the algorithms launch with groups that fit
// the loaded kernels (their launches choose the group size) and give correct results.
// Expected output: max 96 auto 96, group 96, transform 1000003, sequence 1000003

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

        const int n = 1_000_003;
        using var groups = stream.Allocate1D<int>(n);
        stream.Initialize(groups.View, index => Group.Dimension);
        stream.Synchronize();
        Console.WriteLine($"group {groups.GetAsArray1D().Max()}");

        using var source = stream.Allocate1D<int>(n);
        using var target = stream.Allocate1D<float>(n);
        stream.Sequence(source.View, index => (int)index);
        stream.Transform(source.View, target.View, value => value * 0.5f + 1f);
        stream.Synchronize();
        var sequence = source.GetAsArray1D();
        var transformed = target.GetAsArray1D();
        int okSequence = 0, okTransform = 0;
        for (int i = 0; i < n; ++i)
        {
            if (sequence[i] == i) ++okSequence;
            if (transformed[i] == i * 0.5f + 1f) ++okTransform;
        }
        Console.WriteLine($"transform {okTransform}");
        Console.WriteLine($"sequence {okSequence}");
    }
}
