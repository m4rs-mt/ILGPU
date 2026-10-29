// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AtomicReadBackIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.Tests.Framework;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Kernels for <see cref="AtomicReadBackIRTests"/>. Declared outside the
/// <c>ILGPUC.Tests.Kernels</c> namespace so that <see cref="KernelRegistry"/> does
/// not add them to the shared backend corpus.
/// </summary>
static class AtomicReadBackKernels
{
    // Reads the target of a custom atomic after the atomic and passes the value read
    // to a second custom atomic in a branch.
    public static void MakeAtomicReadBackKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        Atomic.MakeAtomic(
            ref data[0],
            5,
            (current, value) => current > value ? current : value,
            (ref int target, int compare, int value) =>
                Atomic.CompareExchange(ref target, compare, value));
        int read = data[0];
        if (index == 0)
        {
            Atomic.MakeAtomic(
                ref data[1],
                read,
                (current, value) => current > value ? current : value,
                (ref int target, int compare, int value) =>
                    Atomic.CompareExchange(ref target, compare, value));
        }
        output[index] = read;
    }
}

/// <summary>
/// Verifies the order of the values around an atomic that is lowered to a
/// compare-and-swap loop: the values that follow the atomic stay behind the loop even
/// when an atomic lowered later demands them first.
/// </summary>
public sealed class AtomicReadBackIRTests(ITestOutputHelper output)
    : CompilationTestBase(output)
{
    /// <summary>
    /// The read of the target of the first atomic follows the exit of its
    /// compare-and-swap loop: the value is read after the atomic stored its result,
    /// not in the block that enters the loop.
    /// </summary>
    [Theory]
    [InlineData(BackendType.CPU, OptimizationLevel.O0)]
    [InlineData(BackendType.CPU, OptimizationLevel.O1)]
    [InlineData(BackendType.CPU, OptimizationLevel.O2)]
    [InlineData(BackendType.Metal, OptimizationLevel.O1)]
    [InlineData(BackendType.Metal, OptimizationLevel.O2)]
    public void MakeAtomicReadBack_LoadFollowsLoopExit(
        BackendType backend,
        OptimizationLevel opt)
    {
        var ir = DumpIRString(
            GetKernel(
                typeof(AtomicReadBackKernels),
                nameof(AtomicReadBackKernels.MakeAtomicReadBackKernel)),
            IRDumpPoint.AfterBackendTransforms,
            new CompilationProperties(OptimizationLevel: opt),
            backend);

        // The compare-and-swap of the first atomic ends its loop. The target is read
        // after the loop and before the second loop, which reads its own target to
        // start: both loads are found between the compare-and-swap instructions of
        // the two loops, while a read in front of the first loop leaves only one.
        var lines = ir.Split('\n');
        int firstLoop = System.Array.FindIndex(
            lines,
            l => l.Contains("cmpxchg", System.StringComparison.Ordinal));
        Assert.True(firstLoop >= 0, ir);
        int secondLoop = System.Array.FindIndex(
            lines,
            firstLoop + 1,
            l => l.Contains("cmpxchg", System.StringComparison.Ordinal));
        Assert.True(secondLoop > firstLoop, ir);

        int loads = 0;
        foreach (var line in lines[(firstLoop + 1)..secondLoop])
        {
            if (line.Contains("= load i32,", System.StringComparison.Ordinal))
                ++loads;
        }
        Assert.True(loads >= 2, ir);
    }
}
