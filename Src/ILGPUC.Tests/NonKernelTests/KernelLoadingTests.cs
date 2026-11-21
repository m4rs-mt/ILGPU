// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelLoadingTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using ILGPU.Runtime.Metal;
using ILGPU.Util;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Loads compiled kernels the way generated launchers do, on CPU and Metal
/// accelerators of this process: each accelerator keeps its own loaded kernels, loads
/// a kernel once even if several threads launch it first at the same time, and keeps
/// the reason of a kernel it could not load instead of loading it again.
/// </summary>
public sealed partial class KernelLoadingTests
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
    /// A CPU compiled kernel that counts how often an accelerator loads it, and
    /// optionally fails to load or loads slowly.
    /// </summary>
    private sealed class TestCPUKernel(
        Guid id,
        Func<Exception>? failure = null,
        int loadDelay = 0) :
        CPUCompiledKernel(
            id,
            "KernelEntryPoint",
            CompiledKernelType.Auto,
            CompiledKernelSharedMemoryMode.Static,
            8,
            "TestCPUKernel")
    {
        private int _numLoads;

        public TestCPUKernel(Func<Exception>? failure = null, int loadDelay = 0)
            : this(Guid.NewGuid(), failure, loadDelay)
        { }

        /// <summary>
        /// Returns how often an accelerator loaded this kernel.
        /// </summary>
        public int NumLoads => Volatile.Read(ref _numLoads);

        public override string DisplayName => "TestCPUKernel";

        /// <summary>
        /// Read once by every load of the kernel.
        /// </summary>
        public override int? MaxNumThreadsPerGroup
        {
            get
            {
                Interlocked.Increment(ref _numLoads);
                if (loadDelay > 0)
                    Thread.Sleep(loadDelay);
                if (failure is not null)
                    throw failure();
                return null;
            }
        }
    }

    /// <summary>
    /// A Metal compiled kernel that counts how often an accelerator loads it, and
    /// optionally provides a precompiled library that Metal tries to load first.
    /// </summary>
    private sealed class TestMetalKernel(
        string source,
        MetalGPUFamily gpuFamily,
        int loadDelay = 0,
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
        private int _numLoads;

        /// <summary>
        /// Returns how often an accelerator loaded this kernel.
        /// </summary>
        public int NumLoads => Volatile.Read(ref _numLoads);

        public override ReadOnlyMemory<byte> GetCompiledBinary() =>
            binary ?? base.GetCompiledBinary();

        /// <summary>
        /// Read once by every load of the kernel, after Metal has built it.
        /// </summary>
        public override int? MaxNumThreadsPerGroup
        {
            get
            {
                Interlocked.Increment(ref _numLoads);
                if (loadDelay > 0)
                    Thread.Sleep(loadDelay);
                return null;
            }
        }
    }

    /// <summary>
    /// Returns the loaded kernel of the given compiled kernel on the given stream, as
    /// the generated launchers do.
    /// </summary>
    private static TKernel GetKernel<TKernel>(
        AcceleratorStream stream,
        CompiledKernel compiledKernel)
        where TKernel : Kernel =>
        stream.GetCompiledKernel<TKernel>(
            compiledKernel,
            compiledKernel.DisplayName,
            stream.AcceleratorType);

    /// <summary>
    /// Launches the kernel on several threads at the same time and returns the
    /// loaded kernel of each thread.
    /// </summary>
    private static Kernel[] GetKernelOnThreads<TKernel>(
        AcceleratorStream stream,
        CompiledKernel compiledKernel,
        int numThreads)
        where TKernel : Kernel
    {
        using var barrier = new Barrier(numThreads);
        var tasks = Enumerable.Range(0, numThreads)
            .Select(_ => Task.Factory.StartNew(
                () =>
                {
                    barrier.SignalAndWait();
                    return (Kernel)GetKernel<TKernel>(stream, compiledKernel);
                },
                TaskCreationOptions.LongRunning))
            .ToArray();
        return Task.WhenAll(tasks).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Runs the part of the disposal of the accelerator that holds its kernel lock,
    /// but does not mark the accelerator as disposed. This is the state that a launch
    /// sees which waited for the kernel lock while another thread disposed the
    /// accelerator: the lock is released before the accelerator is marked as
    /// disposed. Later disposals of the accelerator do nothing.
    /// </summary>
    private static void DisposeWithoutMarkingDisposed(Accelerator accelerator)
    {
        const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(DisposeBase).GetField("_disposeBarrier", Flags)!.SetValue(accelerator, 1);
        typeof(Accelerator)
            .GetMethod("Dispose", Flags, [typeof(bool)])!
            .Invoke(accelerator, [true]);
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
    /// Runs the given action in an autorelease pool and drains the pool, which
    /// releases the objects Metal returned autoreleased while loading a kernel. The
    /// pool of a thread is drained at the latest when the thread exits.
    /// </summary>
    private static void RunInAutoreleasePool(Action action)
    {
        var pool = AutoreleasePool.Push();
        try
        {
            action();
        }
        finally
        {
            AutoreleasePool.Pop(pool);
        }
    }

    private static Context CreateMetalContext()
    {
        Skip.IfNot(
            Availability.IsRuntimeAvailable(BackendType.Metal),
            "No Metal device available.");
        return Context.Create(builder => builder.Metal());
    }

    private static MetalAccelerator CreateMetalAccelerator(Context context) =>
        context.CreateMetalAccelerator(0);

    private static Accelerator CreateCPUAccelerator(Context context) =>
        context.GetPreferredDevice(preferCPU: true).CreateAccelerator(context);

    /// <summary>
    /// A kernel that fails to load is reported at its launch with the reason and the
    /// exception of the load.
    /// </summary>
    [Fact]
    public void FailedLoad_ReportsReasonAtLaunch()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = CreateCPUAccelerator(context);
        var compiledKernel = new TestCPUKernel(
            () => new InvalidOperationException("the driver rejected the kernel"));

        var exception = Assert.Throws<KernelLoadException>(
            () => GetKernel<Kernel>(accelerator.DefaultStream, compiledKernel));
        Assert.Equal(
            $"Kernel 'TestCPUKernel' is not loaded on CPU ({accelerator.Name}): " +
            "the driver rejected the kernel",
            exception.Message);
        Assert.IsAssignableFrom<InvalidOperationException>(exception);
        var inner = Assert.IsType<InvalidOperationException>(exception.InnerException);
        Assert.Equal("the driver rejected the kernel", inner.Message);

        var status = Assert.Single(exception.Statuses);
        Assert.Same(status, exception.Status);
        Assert.Equal("TestCPUKernel", status.KernelName);
        Assert.Equal(AcceleratorType.CPU, status.AcceleratorType);
        Assert.Equal(KernelLoadState.Failed, status.State);
        Assert.Equal("the driver rejected the kernel", status.Reason);
        Assert.Same(inner, status.Exception);
    }

    /// <summary>
    /// A kernel that failed to load is not loaded again by later launches, which
    /// report the stored failure.
    /// </summary>
    [Fact]
    public void FailedLoad_IsNotRetried()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = CreateCPUAccelerator(context);
        var compiledKernel = new TestCPUKernel(
            () => new NotSupportedException("not supported by the driver"));

        var exceptions = Enumerable.Range(0, 3)
            .Select(_ => Assert.Throws<KernelLoadException>(
                () => GetKernel<Kernel>(accelerator.DefaultStream, compiledKernel)))
            .ToArray();
        Assert.Equal(1, compiledKernel.NumLoads);
        Assert.All(
            exceptions,
            exception => Assert.Same(
                exceptions[0].InnerException,
                exception.InnerException));
        Assert.IsType<NotSupportedException>(exceptions[0].InnerException);
    }

    /// <summary>
    /// A <see cref="CapabilityNotSupportedException"/> thrown while loading a kernel,
    /// such as by a load check of a property of the device, marks the kernel as
    /// incompatible with the device.
    /// </summary>
    [Fact]
    public void CapabilityNotSupportedDuringLoad_IsIncompatible()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = CreateCPUAccelerator(context);
        var compiledKernel = new TestCPUKernel(
            () => new CapabilityNotSupportedException(
                "the device runs sub-groups of 32 work-items, the kernel needs 16"));

        var exception = Assert.Throws<KernelLoadException>(
            () => GetKernel<Kernel>(accelerator.DefaultStream, compiledKernel));
        Assert.Equal(KernelLoadState.Incompatible, exception.Status!.State);
        Assert.Equal(
            "the device runs sub-groups of 32 work-items, the kernel needs 16",
            exception.Status.Reason);
        Assert.EndsWith(
            ": the device runs sub-groups of 32 work-items, the kernel needs 16",
            exception.Message,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Threads that launch a kernel first at the same time load it once and launch
    /// the same loaded kernel.
    /// </summary>
    [Fact]
    public void FirstLaunchesOnManyThreads_LoadKernelOnce()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = CreateCPUAccelerator(context);
        var compiledKernel = new TestCPUKernel(loadDelay: 100);

        var kernels = GetKernelOnThreads<CPUKernel>(
            accelerator.DefaultStream,
            compiledKernel,
            8);
        Assert.Equal(1, compiledKernel.NumLoads);
        Assert.All(kernels, kernel => Assert.Same(kernels[0], kernel));
        Assert.Same(accelerator, kernels[0].Accelerator);
    }

    /// <summary>
    /// Each accelerator launches the kernel it loaded itself, also after another
    /// accelerator that loaded the same kernel was disposed.
    /// </summary>
    [Fact]
    public void Accelerators_LaunchTheirOwnKernels()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var first = CreateCPUAccelerator(context);
        var compiledKernel = new TestCPUKernel();

        var firstKernel = GetKernel<CPUKernel>(first.DefaultStream, compiledKernel);
        CPUKernel secondKernel;
        using (var second = CreateCPUAccelerator(context))
        {
            secondKernel = GetKernel<CPUKernel>(second.DefaultStream, compiledKernel);
            Assert.Same(second, secondKernel.Accelerator);
        }
        Assert.NotSame(firstKernel, secondKernel);
        Assert.True(secondKernel.IsDisposed);

        Assert.Same(
            firstKernel,
            GetKernel<CPUKernel>(first.DefaultStream, compiledKernel));
        Assert.False(firstKernel.IsDisposed);
        Assert.Equal(2, compiledKernel.NumLoads);
    }

    /// <summary>
    /// A first launch or an explicit load that gets the kernel lock after the
    /// disposal of the accelerator released it, but before the accelerator is marked
    /// as disposed, throws instead of loading a kernel that is never disposed.
    /// </summary>
    [Fact]
    public void LoadAfterKernelsAreDisposed_ThrowsObjectDisposed()
    {
        using var context = Context.Create(builder => builder.CPU());
        var accelerator = CreateCPUAccelerator(context);
        var stream = accelerator.DefaultStream;
        var launched = new TestCPUKernel();
        var loaded = new TestCPUKernel();

        DisposeWithoutMarkingDisposed(accelerator);
        Assert.False(accelerator.IsDisposed);

        Assert.Throws<ObjectDisposedException>(
            () => GetKernel<CPUKernel>(stream, launched));
        Assert.Throws<ObjectDisposedException>(
            () => accelerator.LoadCompiledKernel(loaded));
        Assert.Equal(0, launched.NumLoads);
        Assert.Equal(0, loaded.NumLoads);
    }

    /// <summary>
    /// Loading a compiled kernel explicitly makes it the kernel that launches of the
    /// compiled kernels with the same id use.
    /// </summary>
    [Fact]
    public void LoadCompiledKernel_ReplacesKernelWithSameId()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = CreateCPUAccelerator(context);
        var id = Guid.NewGuid();
        var generated = new TestCPUKernel(id);
        var replacement = new TestCPUKernel(id);

        var generatedKernel = GetKernel<CPUKernel>(accelerator.DefaultStream, generated);
        var replacementKernel = accelerator.LoadCompiledKernel(replacement);
        Assert.NotSame(generatedKernel, replacementKernel);
        Assert.Same(replacement, replacementKernel.CompiledKernel);
        Assert.Same(
            replacementKernel,
            GetKernel<CPUKernel>(accelerator.DefaultStream, generated));
        Assert.Equal(1, generated.NumLoads);
    }

    /// <summary>
    /// Contexts load kernels lazily unless the builder asks for eager loading.
    /// </summary>
    [Fact]
    public void KernelLoadingMode_IsLazyByDefault()
    {
        using var lazy = Context.Create(builder => builder.CPU());
        Assert.Equal(KernelLoadingMode.Lazy, lazy.Properties.KernelLoadingMode);
        using var eager = Context.Create(
            builder => builder.CPU().KernelLoading(KernelLoadingMode.Eager));
        Assert.Equal(KernelLoadingMode.Eager, eager.Properties.KernelLoadingMode);
    }

    /// <summary>
    /// The status of a kernel is not loaded until it is launched, and querying it
    /// does not load the kernel.
    /// </summary>
    [Fact]
    public void GetKernelStatus_DoesNotLoadKernel()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = CreateCPUAccelerator(context);
        var compiledKernel = new TestCPUKernel();
        var failingKernel = new TestCPUKernel(
            () => new InvalidOperationException("the driver rejected the kernel"));

        var notLoaded = accelerator.GetKernelStatus(compiledKernel);
        Assert.Equal(KernelLoadState.NotLoaded, notLoaded.State);
        Assert.Equal("TestCPUKernel", notLoaded.KernelName);
        Assert.Null(notLoaded.Reason);
        Assert.Equal(0, compiledKernel.NumLoads);

        GetKernel<CPUKernel>(accelerator.DefaultStream, compiledKernel);
        Assert.Equal(
            KernelLoadState.Loaded,
            accelerator.GetKernelStatus(compiledKernel).State);

        Assert.Throws<KernelLoadException>(
            () => GetKernel<CPUKernel>(accelerator.DefaultStream, failingKernel));
        var failed = accelerator.GetKernelStatus(failingKernel);
        Assert.Equal(KernelLoadState.Failed, failed.State);
        Assert.Equal("the driver rejected the kernel", failed.Reason);
        Assert.Equal(1, failingKernel.NumLoads);

        Assert.Null(accelerator.GetKernelStatus("NoSuchKernel"));
    }

    /// <summary>
    /// A kernel that the Metal compiler rejects is reported with the error of the
    /// compiler, and Metal does not build it again.
    /// </summary>
    [SkippableFact]
    public void Metal_InvalidSource_ReportsCompilerError()
    {
        using var context = CreateMetalContext();
        using var accelerator = CreateMetalAccelerator(context);
        var compiledKernel = new TestMetalKernel(
            BrokenMetalSource,
            accelerator.Device.GPUFamily);

        var first = Assert.Throws<KernelLoadException>(
            () => GetKernel<MetalKernel>(accelerator.DefaultStream, compiledKernel));
        Assert.Equal(KernelLoadState.Failed, first.Status!.State);
        Assert.IsType<MetalException>(first.InnerException);
        Assert.StartsWith(
            $"Kernel 'FillKernel' is not loaded on Metal ({accelerator.Name}): " +
            "Failed to compile Metal library: ",
            first.Message,
            StringComparison.Ordinal);
        Assert.Contains("undeclared_value", first.Message, StringComparison.Ordinal);

        var second = Assert.Throws<KernelLoadException>(
            () => GetKernel<MetalKernel>(accelerator.DefaultStream, compiledKernel));
        Assert.Same(first.InnerException, second.InnerException);
        Assert.Equal(0, compiledKernel.NumLoads);
    }

    /// <summary>
    /// The error of a Metal compiler that rejects a kernel belongs to the
    /// autorelease pool of the loading thread, which drains it without crashing.
    /// </summary>
    [SkippableFact]
    public void Metal_InvalidSource_LeavesErrorToAutoreleasePool()
    {
        using var context = CreateMetalContext();
        using var accelerator = CreateMetalAccelerator(context);
        var compiledKernel = new TestMetalKernel(
            BrokenMetalSource,
            accelerator.Device.GPUFamily);

        KernelLoadException? exception = null;
        RunInAutoreleasePool(() => exception = Assert.Throws<KernelLoadException>(
            () => GetKernel<MetalKernel>(accelerator.DefaultStream, compiledKernel)));
        Assert.Contains("undeclared_value", exception!.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A precompiled library that Metal cannot load falls back to the source of the
    /// kernel, and the error of the library belongs to the autorelease pool of the
    /// loading thread, which drains it without crashing.
    /// </summary>
    [SkippableFact]
    public void Metal_InvalidBinary_LeavesErrorToAutoreleasePool()
    {
        using var context = CreateMetalContext();
        using var accelerator = CreateMetalAccelerator(context);
        var compiledKernel = new TestMetalKernel(
            MetalSource,
            accelerator.Device.GPUFamily,
            binary: [1, 2, 3, 4]);

        MetalKernel? kernel = null;
        RunInAutoreleasePool(() =>
            kernel = GetKernel<MetalKernel>(accelerator.DefaultStream, compiledKernel));
        Assert.NotEqual(IntPtr.Zero, kernel!.PipelineState);
        Assert.Equal(1, compiledKernel.NumLoads);
    }

    /// <summary>
    /// A kernel for a newer GPU family than the device is incompatible with the
    /// device and reported with the family it requires; Metal does not build it.
    /// </summary>
    [SkippableFact]
    public void Metal_NewerGPUFamily_IsIncompatible()
    {
        using var context = CreateMetalContext();
        using var accelerator = CreateMetalAccelerator(context);
        var family = accelerator.Device.GPUFamily;
        var compiledKernel = new TestMetalKernel(MetalSource, family + 1);

        var exception = Assert.Throws<KernelLoadException>(
            () => GetKernel<MetalKernel>(accelerator.DefaultStream, compiledKernel));
        Assert.Equal(KernelLoadState.Incompatible, exception.Status!.State);
        Assert.Equal(
            $"Kernel requires Metal GPU family {family + 1} but device is {family}.",
            exception.Status.Reason);
        Assert.IsType<CapabilityNotSupportedException>(exception.InnerException);
        Assert.Equal(0, compiledKernel.NumLoads);
    }

    /// <summary>
    /// Threads that launch a Metal kernel first at the same time build it once.
    /// </summary>
    [SkippableFact]
    public void Metal_FirstLaunchesOnManyThreads_LoadKernelOnce()
    {
        using var context = CreateMetalContext();
        using var accelerator = CreateMetalAccelerator(context);
        var compiledKernel = new TestMetalKernel(
            MetalSource,
            accelerator.Device.GPUFamily,
            loadDelay: 100);

        var kernels = GetKernelOnThreads<MetalKernel>(
            accelerator.DefaultStream,
            compiledKernel,
            8);
        Assert.Equal(1, compiledKernel.NumLoads);
        Assert.All(kernels, kernel => Assert.Same(kernels[0], kernel));
        Assert.NotEqual(IntPtr.Zero, ((MetalKernel)kernels[0]).PipelineState);
    }

    /// <summary>
    /// Each Metal accelerator launches the pipeline it built itself, also after
    /// another accelerator of the same device was disposed.
    /// </summary>
    [SkippableFact]
    public void Metal_Accelerators_LaunchTheirOwnKernels()
    {
        using var context = CreateMetalContext();
        using var first = CreateMetalAccelerator(context);
        var compiledKernel = new TestMetalKernel(MetalSource, first.Device.GPUFamily);

        var firstKernel = GetKernel<MetalKernel>(first.DefaultStream, compiledKernel);
        MetalKernel secondKernel;
        using (var second = CreateMetalAccelerator(context))
        {
            secondKernel = GetKernel<MetalKernel>(second.DefaultStream, compiledKernel);
            Assert.Same(second, secondKernel.Accelerator);
        }
        Assert.NotSame(firstKernel, secondKernel);
        Assert.Same(
            firstKernel,
            GetKernel<MetalKernel>(first.DefaultStream, compiledKernel));
        Assert.False(firstKernel.IsDisposed);
        Assert.NotEqual(IntPtr.Zero, firstKernel.PipelineState);
    }
}
