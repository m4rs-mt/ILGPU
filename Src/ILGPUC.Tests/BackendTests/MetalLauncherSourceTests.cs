// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MetalLauncherSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Reflection;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks the generated Metal launchers.
/// </summary>
public sealed class MetalLauncherSourceTests(ITestOutputHelper output)
{
    /// <summary>
    /// Kernels of the launchers. Declared outside the <c>ILGPUC.Tests.Kernels</c>
    /// namespace so that <c>KernelRegistry</c> does not discover them.
    /// </summary>
    private static class LaunchedKernels
    {
        public static void ImplicitKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = index;

        public static void GroupedKernel(ArrayView1D<int, Stride1D.Dense> data) =>
            data[Grid.GlobalThreadIndex] = Group.Dimension;
    }

    /// <summary>
    /// Launchers create, encode and commit their command buffer in an autorelease
    /// pool of their own, which releases the autoreleased command buffer, encoder
    /// and objects of the driver at the end of the launch instead of when the
    /// launching thread exits.
    /// </summary>
    [Theory]
    [InlineData(nameof(LaunchedKernels.ImplicitKernel))]
    [InlineData(nameof(LaunchedKernels.GroupedKernel))]
    public void Launcher_EncodesInAutoreleasePool(string kernelName)
    {
        var launch = kernelName == nameof(LaunchedKernels.ImplicitKernel)
            ? EntryPointLaunch.Implicit(1)
            : EntryPointLaunch.Grouped(false);
        var kernel = typeof(LaunchedKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper(BackendType.Metal);
        var (_, wrapper) = AssertionRecorder.Run(() => helper.GenerateLauncher(
            kernel,
            BackendType.Metal,
            launch));
        output.WriteLine(wrapper);

        const string Pool = "using var _autoreleasePool = MetalAutoreleasePool.Push();";
        int pool = wrapper.IndexOf(Pool, StringComparison.Ordinal);
        int commandBuffer = wrapper.IndexOf(
            "metalStream.CreateCommandBuffer();",
            StringComparison.Ordinal);
        int commit = wrapper.IndexOf(
            "metalStream.CommitCommandBuffer(commandBuffer);",
            StringComparison.Ordinal);
        Assert.True(pool >= 0, "The launcher pushes no autorelease pool");
        Assert.True(
            commandBuffer > pool,
            "The command buffer is created outside the pool");
        Assert.True(commit > commandBuffer, "The command buffer is not committed");
        Assert.Equal(pool, wrapper.LastIndexOf(Pool, StringComparison.Ordinal));
    }
}
