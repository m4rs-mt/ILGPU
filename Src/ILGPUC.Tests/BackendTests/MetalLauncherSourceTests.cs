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

        // One blank line separates the creation of the encoder from the guarded
        // encoding
        Assert.DoesNotMatch(
            @"NewComputeCommandEncoder\(commandBuffer\);\s*\r?\n[ \t]*\r?\n[ \t]*\r?\n",
            wrapper);
    }

    /// <summary>
    /// Metal aborts the process when an encoder is released without being ended,
    /// which the pool of the launcher does when the launch throws while encoding
    /// (for example for a view of another accelerator). Everything between the
    /// creation of the encoder and the dispatch is guarded to end the encoder
    /// before the exception leaves the launcher, and the normal path ends it once.
    /// </summary>
    [Theory]
    [InlineData(nameof(LaunchedKernels.ImplicitKernel))]
    [InlineData(nameof(LaunchedKernels.GroupedKernel))]
    public void Launcher_EndsEncoderWhenEncodingThrows(string kernelName)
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

        const string End = "MetalAPI.EndEncoding(encoder);";
        int encoder = wrapper.IndexOf(
            "MetalAPI.NewComputeCommandEncoder(commandBuffer);",
            StringComparison.Ordinal);
        int tryBlock = wrapper.IndexOf("try", encoder, StringComparison.Ordinal);
        int setBuffer = wrapper.IndexOf(
            "MetalAPI.SetBuffer(encoder,",
            StringComparison.Ordinal);
        // Chunked grouped launches dispatch whole thread groups
        int dispatch = wrapper.IndexOf(
            "MetalAPI.Dispatch",
            StringComparison.Ordinal);
        int catchBlock = dispatch < 0
            ? -1
            : wrapper.IndexOf("catch", dispatch, StringComparison.Ordinal);
        Assert.True(catchBlock > dispatch, "The failure path does not end the encoder");
        int catchEnd = wrapper.IndexOf(End, catchBlock, StringComparison.Ordinal);
        int rethrow = wrapper.IndexOf("throw;", catchBlock, StringComparison.Ordinal);
        int normalEnd = wrapper.IndexOf(End, catchEnd + 1, StringComparison.Ordinal);
        int commit = wrapper.IndexOf(
            "metalStream.CommitCommandBuffer(commandBuffer);",
            StringComparison.Ordinal);

        Assert.True(tryBlock > encoder, "Encoding is not guarded after the encoder");
        Assert.True(setBuffer > tryBlock, "The view arguments are not guarded");
        Assert.True(dispatch > setBuffer, "The dispatch is not guarded");
        Assert.True(catchEnd > catchBlock, "The failure path does not end the encoder");
        Assert.True(rethrow > catchEnd, "The failure path swallows the exception");
        Assert.True(normalEnd > rethrow, "The normal path does not end the encoder");
        Assert.True(commit > normalEnd, "The command buffer is committed unended");
        Assert.Equal(normalEnd, wrapper.LastIndexOf(End, StringComparison.Ordinal));
    }
}
