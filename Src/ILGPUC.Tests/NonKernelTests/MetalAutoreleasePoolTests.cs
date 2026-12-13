// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MetalAutoreleasePoolTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Metal;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Runtime.InteropServices;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Pins that the Metal runtime releases the objects Metal autoreleases while it
/// creates devices, accelerators, streams and buffers and loads kernels, instead of
/// leaving them in the autorelease pool of the calling thread. .NET threads have no
/// pool of their own, so objects left there live until the thread exits.
/// </summary>
[Trait("Backend", "Metal")]
[Trait("Category", "Execution")]
public sealed partial class MetalAutoreleasePoolTests
{
    /// <summary>
    /// A valid Metal kernel.
    /// </summary>
    private const string MetalSource = """
        #include <metal_stdlib>
        using namespace metal;

        kernel void FillKernel(
            device int* data [[buffer(0)]],
            uint index [[thread_position_in_grid]])
        {
            data[index] = (int)index;
        }
        """;

    /// <summary>
    /// A Metal kernel that the Metal compiler rejects.
    /// </summary>
    private const string BrokenMetalSource = """
        kernel void FillKernel()
        {
            undeclared_value = 1;
        }
        """;

    /// <summary>
    /// A Metal compiled kernel with the given source, and optionally a precompiled
    /// library that Metal tries to load first.
    /// </summary>
    private sealed class TestMetalKernel(
        string source,
        MetalGPUFamily gpuFamily,
        byte[]? binary = null) :
        MetalCompiledKernel(
            Guid.NewGuid(),
            "FillKernel",
            CompiledKernelType.Auto,
            CompiledKernelSharedMemoryMode.Static,
            MetalTargetOS.macOS,
            gpuFamily,
            source)
    {
        public override ReadOnlyMemory<byte> GetCompiledBinary() =>
            binary ?? base.GetCompiledBinary();
    }

    /// <summary>
    /// The autorelease pools of the Objective-C runtime.
    /// </summary>
    private static partial class AutoreleasePool
    {
        private const string ObjCLibrary = "/usr/lib/libobjc.A.dylib";

        [LibraryImport(ObjCLibrary, EntryPoint = "objc_autoreleasePoolPush")]
        public static partial IntPtr Push();

        [LibraryImport(ObjCLibrary, EntryPoint = "objc_autoreleasePoolPop")]
        public static partial void Pop(IntPtr pool);
    }

    /// <summary>
    /// Runs the action in a pool of the calling thread and asserts that it leaves no
    /// objects in it. A pool token is the address of its boundary in the pool page of
    /// the thread, so the next pool follows it directly unless objects were
    /// autoreleased in between. Draining the pool in the test also releases the
    /// objects left in it, so that an object released once too often crashes here.
    /// </summary>
    private static void AssertLeavesNoObjects(Action action)
    {
        var pool = AutoreleasePool.Push();
        long count;
        try
        {
            action();
        }
        finally
        {
            var next = AutoreleasePool.Push();
            count = ((long)next - (long)pool) / IntPtr.Size - 1;
            AutoreleasePool.Pop(next);
            AutoreleasePool.Pop(pool);
        }
        Assert.Equal(0, count);
    }

    private static void SkipIfNoMetal() =>
        Skip.IfNot(
            Availability.IsRuntimeAvailable(BackendType.Metal),
            "No Metal device is available yet");

    /// <summary>
    /// Returns the loaded kernel of the given compiled kernel on the given stream, as
    /// the generated launchers do.
    /// </summary>
    private static MetalKernel GetKernel(
        AcceleratorStream stream,
        CompiledKernel compiledKernel) =>
        stream.GetCompiledKernel<MetalKernel>(
            compiledKernel,
            compiledKernel.DisplayName,
            stream.AcceleratorType);

    /// <summary>
    /// Creating a context, which finds the Metal device, and an accelerator, which
    /// creates a command queue, leaves no objects in the pool of the thread.
    /// </summary>
    [SkippableFact]
    public void ContextAndAccelerator_LeaveNoObjects()
    {
        SkipIfNoMetal();
        Context? context = null;
        MetalAccelerator? accelerator = null;
        try
        {
            AssertLeavesNoObjects(() => context = Context.Create(b => b.Metal()));
            AssertLeavesNoObjects(() => accelerator = context!.CreateMetalAccelerator(0));
        }
        finally
        {
            accelerator?.Dispose();
            context?.Dispose();
        }
    }

    /// <summary>
    /// Creating and disposing streams and buffers leaves no objects in the pool of
    /// the thread.
    /// </summary>
    [SkippableFact]
    public void StreamsAndBuffers_LeaveNoObjects()
    {
        SkipIfNoMetal();
        using var context = Context.Create(b => b.Metal());
        using var accelerator = context.CreateMetalAccelerator(0);
        var stream = accelerator.DefaultStream;

        AssertLeavesNoObjects(() => accelerator.CreateStream().Dispose());
        AssertLeavesNoObjects(() => stream.Allocate1D<int>(1 << 18).Dispose());
        AssertLeavesNoObjects(() => stream.Allocate1D<int>(1024).Dispose());
    }

    /// <summary>
    /// Loading and unloading a kernel leaves no objects in the pool of the thread.
    /// </summary>
    [SkippableFact]
    public void KernelLoad_LeavesNoObjects()
    {
        SkipIfNoMetal();
        using var context = Context.Create(b => b.Metal());
        using var accelerator = context.CreateMetalAccelerator(0);
        var compiledKernel = new TestMetalKernel(
            MetalSource,
            accelerator.Device.GPUFamily);

        MetalKernel? kernel = null;
        AssertLeavesNoObjects(
            () => kernel = GetKernel(accelerator.DefaultStream, compiledKernel));
        Assert.NotEqual(IntPtr.Zero, kernel!.PipelineState);
        AssertLeavesNoObjects(accelerator.Dispose);
    }

    /// <summary>
    /// A kernel that the Metal compiler rejects leaves neither its error nor the
    /// description of the error in the pool of the thread.
    /// </summary>
    [SkippableFact]
    public void InvalidSource_LeavesNoObjects()
    {
        SkipIfNoMetal();
        using var context = Context.Create(b => b.Metal());
        using var accelerator = context.CreateMetalAccelerator(0);
        var compiledKernel = new TestMetalKernel(
            BrokenMetalSource,
            accelerator.Device.GPUFamily);

        KernelLoadException? exception = null;
        AssertLeavesNoObjects(() => exception = Assert.Throws<KernelLoadException>(
            () => GetKernel(accelerator.DefaultStream, compiledKernel)));
        Assert.Contains("undeclared_value", exception!.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A precompiled library that Metal cannot load falls back to the source of the
    /// kernel and leaves the error of the library not in the pool of the thread.
    /// </summary>
    [SkippableFact]
    public void InvalidBinary_LeavesNoObjects()
    {
        SkipIfNoMetal();
        using var context = Context.Create(b => b.Metal());
        using var accelerator = context.CreateMetalAccelerator(0);
        var compiledKernel = new TestMetalKernel(
            MetalSource,
            accelerator.Device.GPUFamily,
            binary: [1, 2, 3, 4]);

        MetalKernel? kernel = null;
        AssertLeavesNoObjects(
            () => kernel = GetKernel(accelerator.DefaultStream, compiledKernel));
        Assert.NotEqual(IntPtr.Zero, kernel!.PipelineState);
    }

    /// <summary>
    /// A pool pushed through the public wrapper releases the objects autoreleased
    /// in it, and disposing it twice drains it once.
    /// </summary>
    [SkippableFact]
    public void MetalAutoreleasePool_DrainsItsObjects()
    {
        SkipIfNoMetal();
        using var context = Context.Create(b => b.Metal());
        using var accelerator = context.CreateMetalAccelerator(0);
        var stream = (MetalStream)accelerator.DefaultStream;

        AssertLeavesNoObjects(() =>
        {
            var pool = MetalAutoreleasePool.Push();
            // An autoreleased command buffer that is never committed
            Assert.NotEqual(IntPtr.Zero, stream.CreateCommandBuffer());
            pool.Dispose();
            pool.Dispose();
        });
    }
}
