// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MetalKernelLoadFailureTests.cs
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
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Runs the tests that count the references to the shared Metal device alone, since
/// accelerators, buffers and kernels of tests running in parallel retain and release
/// the same device.
/// </summary>
[CollectionDefinition(nameof(MetalKernelLoadFailureTests), DisableParallelization = true)]
public sealed class MetalKernelLoadFailureCollection { }

/// <summary>
/// Pins that a Metal kernel whose loading fails after it created its library or its
/// function releases them at once, instead of leaving them to the finalizer. Every
/// Metal library and function retains the device, so the retain count of the device
/// tells whether they are still alive.
/// </summary>
[Collection(nameof(MetalKernelLoadFailureTests))]
[Trait("Backend", "Metal")]
[Trait("Category", "Execution")]
public sealed partial class MetalKernelLoadFailureTests
{
    /// <summary>
    /// The number of failing loads per test.
    /// </summary>
    private const int NumLoads = 8;

    /// <summary>
    /// The time that the retain count of the device gets to settle after a kernel is
    /// disposed.
    /// </summary>
    private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(5);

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
    /// A Metal kernel that compiles but asks for more threads per group than any
    /// Apple GPU supports, so that creating its pipeline state fails.
    /// </summary>
    private const string TooManyThreadsMetalSource = """
        #include <metal_stdlib>
        using namespace metal;

        [[max_total_threads_per_threadgroup(65536)]]
        kernel void FillKernel(
            device int* data [[buffer(0)]],
            uint index [[thread_position_in_grid]])
        {
            data[index] = (int)index;
        }
        """;

    /// <summary>
    /// A Metal compiled kernel with the given source and kernel name.
    /// </summary>
    private sealed class TestMetalKernel(
        string source,
        string kernelName,
        MetalGPUFamily gpuFamily) :
        MetalCompiledKernel(
            Guid.NewGuid(),
            kernelName,
            CompiledKernelType.Auto,
            CompiledKernelSharedMemoryMode.Static,
            MetalTargetOS.macOS,
            gpuFamily,
            source);

    /// <summary>
    /// The retain count of Objective-C objects.
    /// </summary>
    private static partial class ObjC
    {
        private const string ObjCLibrary = "/usr/lib/libobjc.A.dylib";

        [LibraryImport(ObjCLibrary, EntryPoint = "sel_registerName")]
        private static partial IntPtr RegisterSelector(
            [MarshalAs(UnmanagedType.LPStr)] string name);

        [LibraryImport(ObjCLibrary, EntryPoint = "objc_msgSend")]
        private static partial nuint SendNUInt(IntPtr receiver, IntPtr selector);

        private static readonly IntPtr RetainCountSelector =
            RegisterSelector("retainCount");

        public static long GetRetainCount(IntPtr obj) =>
            (long)SendNUInt(obj, RetainCountSelector);
    }

    private static void SkipIfNoMetal() =>
        Skip.IfNot(
            Availability.IsRuntimeAvailable(BackendType.Metal),
            "No Metal device available.");

    /// <summary>
    /// Loads new kernels with the given source and name, each of which fails with the
    /// given error, and returns how many references they leave on the device.
    /// </summary>
    private static long CountDeviceReferencesOfFailedLoads(
        MetalAccelerator accelerator,
        string source,
        string kernelName,
        MetalError expectedError)
    {
        var device = accelerator.NativePtr;
        void LoadOnce()
        {
            // A new compiled kernel each time: the accelerator remembers the failure
            // of a compiled kernel and does not load it again
            var compiledKernel = new TestMetalKernel(
                source,
                kernelName,
                accelerator.Device.GPUFamily);
            var exception = Assert.Throws<KernelLoadException>(() =>
                accelerator.DefaultStream.GetCompiledKernel<MetalKernel>(
                    compiledKernel,
                    compiledKernel.DisplayName,
                    AcceleratorType.Metal));
            var metalException = Assert.IsType<MetalException>(
                exception.InnerException);
            Assert.Equal(expectedError, metalException.Error);
        }

        // Warms up the Metal compiler, and runs the finalizers of earlier tests,
        // which may release buffers and kernels on the same device
        LoadOnce();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        long before = ObjC.GetRetainCount(device);
        for (int i = 0; i < NumLoads; ++i)
            LoadOnce();
        return ObjC.GetRetainCount(device) - before;
    }

    /// <summary>
    /// A kernel whose function is not in its library releases the library.
    /// </summary>
    [SkippableFact]
    public void FunctionNotFound_ReleasesLibrary()
    {
        SkipIfNoMetal();
        using var context = Context.Create(b => b.Metal());
        using var accelerator = context.CreateMetalAccelerator(0);

        Assert.Equal(0, CountDeviceReferencesOfFailedLoads(
            accelerator,
            MetalSource,
            "MissingKernel",
            MetalError.FunctionNotFound));
    }

    /// <summary>
    /// A kernel whose pipeline state cannot be created releases its library and its
    /// function.
    /// </summary>
    [SkippableFact]
    public void PipelineCreationFailed_ReleasesLibraryAndFunction()
    {
        SkipIfNoMetal();
        using var context = Context.Create(b => b.Metal());
        using var accelerator = context.CreateMetalAccelerator(0);

        Assert.Equal(0, CountDeviceReferencesOfFailedLoads(
            accelerator,
            TooManyThreadsMetalSource,
            "FillKernel",
            MetalError.PipelineCreationFailed));
    }

    /// <summary>
    /// Loading and disposing a valid kernel leaves no references on the device, so
    /// that the counts above measure the failure path only.
    /// </summary>
    [SkippableFact]
    public void LoadedKernel_ReleasesAllOnDispose()
    {
        SkipIfNoMetal();
        using var context = Context.Create(b => b.Metal());
        using var accelerator = context.CreateMetalAccelerator(0);
        var device = accelerator.NativePtr;

        // Runs the finalizers of earlier tests, which may release buffers and kernels
        // on the same device
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        long before = ObjC.GetRetainCount(device);

        // The kernel pushes its own pools: this one only guards against objects
        // autoreleased on the test thread
        {
            using var pool = MetalAutoreleasePool.Push();
            var compiledKernel = new TestMetalKernel(
                MetalSource,
                "FillKernel",
                accelerator.Device.GPUFamily);
            var kernel = accelerator.DefaultStream.GetCompiledKernel<MetalKernel>(
                compiledKernel,
                compiledKernel.DisplayName,
                AcceleratorType.Metal);
            Assert.NotEqual(IntPtr.Zero, kernel.PipelineState);
            Assert.True(ObjC.GetRetainCount(device) > before);

            kernel.Dispose();
        }

        // Metal releases the references of retired work on its own threads, so waits
        // for the count to settle, which a leak never does. No GC here: the kernel
        // releases at once, not in a finalizer
        var timeout = Stopwatch.StartNew();
        while (ObjC.GetRetainCount(device) != before &&
            timeout.Elapsed < SettleTimeout)
        {
            Thread.Sleep(20);
        }
        Assert.Equal(before, ObjC.GetRetainCount(device));
    }
}
