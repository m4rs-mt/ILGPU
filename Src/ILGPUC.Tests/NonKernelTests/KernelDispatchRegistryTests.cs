// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelDispatchRegistryTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using System;
using System.Threading;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests the registry through which assemblies register the kernels they compile for
/// the dispatch code of other assemblies.
/// </summary>
public sealed class KernelDispatchRegistryTests
{
    private struct Add;
    private struct Mul;

    private static int _launcherCount;

    /// <summary>
    /// Creates a launcher that is not shared with the launchers of other calls: a
    /// lambda without captures is one cached delegate instance.
    /// </summary>
    private static Action<AcceleratorStream, KernelConfig, long, int> CreateLauncher()
    {
        int id = Interlocked.Increment(ref _launcherCount);
        return (_, _, _, _) => GC.KeepAlive(id);
    }

    /// <summary>
    /// Instantiations that differ in type arguments that do not occur in the
    /// launcher type are different launchers.
    /// </summary>
    [Fact]
    public void Register_DistinguishesTypeArgumentsWithEqualLauncherTypes()
    {
        const string Key = "TestAssembly:Distinguishes";
        var add = CreateLauncher();
        var mul = CreateLauncher();
        Assert.NotSame(add, mul);
        KernelDispatchRegistry.Register(Key, [typeof(Add)], add);
        KernelDispatchRegistry.Register(Key, [typeof(Mul)], mul);

        Assert.True(KernelDispatchRegistry.TryGetLauncher<
            Action<AcceleratorStream, KernelConfig, long, int>>(
            Key,
            [typeof(Add)],
            out var foundAdd));
        Assert.Same(add, foundAdd);
        Assert.True(KernelDispatchRegistry.TryGetLauncher<
            Action<AcceleratorStream, KernelConfig, long, int>>(
            Key,
            [typeof(Mul)],
            out var foundMul));
        Assert.Same(mul, foundMul);

        Assert.False(KernelDispatchRegistry.TryGetLauncher<
            Action<AcceleratorStream, KernelConfig, long, int>>(
            Key,
            [typeof(Add), typeof(Mul)],
            out _));
        Assert.False(KernelDispatchRegistry.TryGetLauncher<
            Action<AcceleratorStream, KernelConfig, long, int>>(
            Key,
            [typeof(int)],
            out _));
    }

    /// <summary>
    /// Launchers are also keyed by dispatch point and by delegate type.
    /// </summary>
    [Fact]
    public void TryGetLauncher_MatchesKeyAndLauncherType()
    {
        const string Key = "TestAssembly:KeyAndType";
        KernelDispatchRegistry.Register(Key, [typeof(Add)], CreateLauncher());

        Assert.False(KernelDispatchRegistry.TryGetLauncher<
            Action<AcceleratorStream, KernelConfig, long, int>>(
            "TestAssembly:Other",
            [typeof(Add)],
            out _));
        Assert.False(KernelDispatchRegistry.TryGetLauncher<
            Action<AcceleratorStream, KernelConfig, long, long>>(
            Key,
            [typeof(Add)],
            out _));
    }

    /// <summary>
    /// Assemblies that compile the same instantiation register equivalent
    /// launchers; the first one stays.
    /// </summary>
    [Fact]
    public void Register_KeepsFirstLauncherOfAnInstantiation()
    {
        const string Key = "TestAssembly:Duplicates";
        var first = CreateLauncher();
        KernelDispatchRegistry.Register(Key, [typeof(Add)], first);
        KernelDispatchRegistry.Register(Key, [typeof(Add)], CreateLauncher());

        Assert.True(KernelDispatchRegistry.TryGetLauncher<
            Action<AcceleratorStream, KernelConfig, long, int>>(
            Key,
            [typeof(Add)],
            out var found));
        Assert.Same(first, found);
    }
}
