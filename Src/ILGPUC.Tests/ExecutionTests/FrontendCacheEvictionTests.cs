// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FrontendCacheEvictionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Runtime.CompilerServices;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.ExecutionTests;

/// <summary>
/// Checks that the frontend cache that all test programs share does not keep the
/// load context of a program alive after the program is built.
/// </summary>
public sealed class FrontendCacheEvictionTests(ITestOutputHelper output)
{
    [Fact]
    public void BuiltProgram_LeavesNoCacheEntryThatPinsItsLoadContext()
    {
        var weak = Build();

        // The context is collectible: it unloads once nothing refers to it, which
        // takes a few collections
        for (int i = 0; i < 10 && weak.IsAlive; ++i)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.False(weak.IsAlive, "The load context of the program did not unload.");
    }

    /// <summary>
    /// Builds a program and returns a weak reference to its load context. Not
    /// inlined, so that no local of the caller keeps the context alive.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private WeakReference Build()
    {
        using var builder = new ProgramBuilder(BackendType.CPU, output);
        builder.BuildExecutable(
            [Path("TestPrograms/BasicIf/IfTrue.cs")],
            ["Kernels.IfTrueKernel"]);
        return builder.LastLoadContext!;
    }

    private static string Path(string relativePath) =>
        System.IO.Path.Combine(AppContext.BaseDirectory, relativePath);
}
