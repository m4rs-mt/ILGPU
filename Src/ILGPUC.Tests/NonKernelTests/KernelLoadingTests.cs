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
using ILGPU.Runtime.Cuda;
using ILGPU.Runtime.Metal;
using ILGPU.Runtime.OpenCL;
using ILGPU.Runtime.ROCm;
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
    /// optionally fails to load (whenever the failure function returns an exception)
    /// or loads slowly.
    /// </summary>
    private sealed class TestCPUKernel(
        Guid id,
        Func<Exception?>? failure = null,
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

        public TestCPUKernel(Func<Exception?>? failure = null, int loadDelay = 0)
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
                if (failure?.Invoke() is { } exception)
                    throw exception;
                return null;
            }
        }
    }

    /// <summary>
    /// A CPU compiled kernel with a single-warp variant, as ILGPUC generates for
    /// explicitly grouped kernels with group collectives, that counts how often an
    /// accelerator loads it, and optionally fails to load.
    /// </summary>
    private sealed class TestCPUKernelWithVariant(
        CompiledKernel variant,
        Func<Exception>? failure = null) :
        CPUCompiledKernel(
            Guid.NewGuid(),
            "KernelEntryPoint",
            CompiledKernelType.Auto,
            CompiledKernelSharedMemoryMode.Static,
            8,
            "TestCPUKernel")
    {
        private int _numLoads;

        /// <summary>
        /// Returns how often an accelerator loaded this kernel.
        /// </summary>
        public int NumLoads => Volatile.Read(ref _numLoads);

        public override string DisplayName => "TestCPUKernel";

        public override CompiledKernel? SingleWarpVariant => variant;

        /// <summary>
        /// Read once by every load of the kernel.
        /// </summary>
        public override int? MaxNumThreadsPerGroup
        {
            get
            {
                Interlocked.Increment(ref _numLoads);
                if (failure is not null)
                    throw failure();
                return null;
            }
        }
    }

    /// <summary>
    /// The single-warp variant of a CPU compiled kernel for groups of up to 8
    /// threads, which counts how often an accelerator loads it, and optionally
    /// fails to load.
    /// </summary>
    private sealed class TestCPUVariant(Func<Exception>? failure = null) :
        CPUCompiledKernel(
            Guid.NewGuid(),
            "KernelEntryPoint",
            CompiledKernelType.Auto,
            CompiledKernelSharedMemoryMode.Static,
            8,
            "TestCPUKernel")
    {
        private int _numLoads;

        /// <summary>
        /// Returns how often an accelerator loaded this kernel.
        /// </summary>
        public int NumLoads => Volatile.Read(ref _numLoads);

        public override string DisplayName => "TestCPUKernel (single warp)";

        public override int? SingleWarpGroupSize => 8;

        /// <summary>
        /// Read once by every load of the kernel.
        /// </summary>
        public override int? MaxNumThreadsPerGroup
        {
            get
            {
                Interlocked.Increment(ref _numLoads);
                if (failure is not null)
                    throw failure();
                return 8;
            }
        }
    }

    /// <summary>
    /// A CPU compiled kernel that counts how often an accelerator loads it, with an
    /// optional fallback variant, that requires the capabilities of an OpenCL
    /// device if it is incompatible, which no CPU device provides, and that
    /// optionally fails to load.
    /// </summary>
    private sealed class TestCPUFallbackKernel(
        string displayName,
        bool incompatible,
        CompiledKernel? fallback = null,
        Func<Exception>? failure = null) :
        CPUCompiledKernel(
            Guid.NewGuid(),
            "KernelEntryPoint",
            CompiledKernelType.Auto,
            CompiledKernelSharedMemoryMode.Static,
            8,
            "TestCPUKernel")
    {
        private int _numLoads;

        /// <summary>
        /// Returns how often an accelerator loaded this kernel.
        /// </summary>
        public int NumLoads => Volatile.Read(ref _numLoads);

        public override string DisplayName => displayName;

        public override AcceleratorCapabilities RequiredCapabilities =>
            incompatible
                ? new CLAcceleratorCapabilities { WorkGroupCollectives = true }
                : base.RequiredCapabilities;

        public override CompiledKernel? FallbackVariant => fallback;

        /// <summary>
        /// Read once by every load of the kernel.
        /// </summary>
        public override int? MaxNumThreadsPerGroup
        {
            get
            {
                Interlocked.Increment(ref _numLoads);
                if (failure is not null)
                    throw failure();
                return null;
            }
        }
    }

    /// <summary>
    /// A Metal compiled kernel that counts how often an accelerator loads it, and
    /// optionally provides a precompiled library that Metal tries to load first,
    /// a single-warp variant or a fallback variant, or is the single-warp variant
    /// of another kernel.
    /// </summary>
    private sealed class TestMetalKernel(
        string source,
        MetalGPUFamily gpuFamily,
        int loadDelay = 0,
        byte[]? binary = null,
        Guid? id = null,
        CompiledKernel? variant = null,
        int? singleWarpGroupSize = null,
        CompiledKernel? fallback = null) :
        MetalCompiledKernel(
            id ?? Guid.NewGuid(),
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

        public override CompiledKernel? SingleWarpVariant => variant;

        public override int? SingleWarpGroupSize => singleWarpGroupSize;

        public override CompiledKernel? FallbackVariant => fallback;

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
    /// Returns the loaded single-warp variant of the given compiled kernel on the
    /// given stream, as the generated launchers do for groups of one warp.
    /// </summary>
    private static TKernel GetVariant<TKernel>(
        AcceleratorStream stream,
        CompiledKernel compiledKernel)
        where TKernel : Kernel =>
        stream.GetCompiledKernelVariant<TKernel>(
            compiledKernel.SingleWarpVariant!,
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
    private static void DisposeWithoutMarkingDisposed(Accelerator accelerator) =>
        accelerator.DisposeWithoutMarkingDisposed();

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
    /// Creates a Cuda exception with the given error. The constructors that take an
    /// error ask the Cuda driver for its message, which needs a Cuda driver.
    /// </summary>
    private static CudaException CreateCudaException(CudaError error) =>
        new(error.ToString(), error);

    /// <summary>
    /// Creates the exception of a load failure.
    /// </summary>
    private static Exception CreateLoadFailure(string failure) => failure switch
    {
        "OutOfMemory" => new OutOfMemoryException("no host memory left"),
        "CudaOutOfMemory" => CreateCudaException(CudaError.CUDA_ERROR_OUT_OF_MEMORY),
        "CudaOutOfResources" =>
            CreateCudaException(CudaError.CUDA_ERROR_LAUNCH_OUT_OF_RESOURCES),
        "CudaInvalidPtx" => CreateCudaException(CudaError.CUDA_ERROR_INVALID_PTX),
        "ROCmOutOfMemory" => new ROCmException(ROCmError.OutOfMemory),
        "ROCmInvalidValue" => new ROCmException(ROCmError.InvalidValue),
        "CLOutOfResources" => new CLException(CLError.CL_OUT_OF_RESOURCES),
        "CLOutOfHostMemory" => new CLException(CLError.CL_OUT_OF_HOST_MEMORY),
        "CLAllocationFailure" =>
            new CLException(CLError.CL_MEM_OBJECT_ALLOCATION_FAILURE),
        "CLBuildFailure" => new CLException(CLError.CL_BUILD_PROGRAM_FAILURE, "log"),
        "MetalCompileFailure" => new MetalException(
            MetalError.LibraryCompilationFailed,
            "Failed to compile Metal library: error"),
        _ => throw new ArgumentOutOfRangeException(nameof(failure)),
    };

    /// <summary>
    /// A load that fails for lack of memory or resources is thrown to the launch, but
    /// leaves the kernel not loaded, so the next launch loads it again.
    /// </summary>
    [Theory]
    [InlineData("OutOfMemory")]
    [InlineData("CudaOutOfMemory")]
    [InlineData("CudaOutOfResources")]
    [InlineData("ROCmOutOfMemory")]
    [InlineData("CLOutOfResources")]
    [InlineData("CLOutOfHostMemory")]
    [InlineData("CLAllocationFailure")]
    public void TransientFailure_IsRetriedAtNextLaunch(string failure)
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = CreateCPUAccelerator(context);
        var stream = accelerator.DefaultStream;
        var transient = CreateLoadFailure(failure);
        bool fail = true;
        var compiledKernel = new TestCPUKernel(() => fail ? transient : null);

        var exception = Assert.Throws<KernelLoadException>(
            () => GetKernel<CPUKernel>(stream, compiledKernel));
        Assert.Same(transient, exception.InnerException);
        Assert.Equal(KernelLoadState.NotLoaded, exception.Status!.State);
        Assert.Equal(transient.Message, exception.Status.Reason);
        var notLoaded = accelerator.GetKernelStatus(compiledKernel);
        Assert.Equal(KernelLoadState.NotLoaded, notLoaded.State);
        Assert.Equal(transient.Message, notLoaded.Reason);
        Assert.Same(transient, notLoaded.Exception);

        // Still failing: loaded again and thrown again
        Assert.Throws<KernelLoadException>(
            () => GetKernel<CPUKernel>(stream, compiledKernel));
        Assert.Equal(2, compiledKernel.NumLoads);

        fail = false;
        var kernel = GetKernel<CPUKernel>(stream, compiledKernel);
        Assert.Same(accelerator, kernel.Accelerator);
        Assert.Equal(3, compiledKernel.NumLoads);
        var loaded = accelerator.GetKernelStatus(compiledKernel);
        Assert.Equal(KernelLoadState.Loaded, loaded.State);
        Assert.Null(loaded.Reason);
        Assert.Null(loaded.Exception);
        Assert.Same(kernel, GetKernel<CPUKernel>(stream, compiledKernel));
        Assert.Equal(3, compiledKernel.NumLoads);
    }

    /// <summary>
    /// A registered kernel whose load failed for lack of memory is reported as not
    /// loaded by <see cref="Accelerator.LoadKernels"/>, which loads it again on its
    /// next call.
    /// </summary>
    [Fact]
    public void TransientFailure_IsRetriedByLoadKernels()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = CreateCPUAccelerator(context);
        var transient = CreateLoadFailure("CudaOutOfMemory");

        // The kernel is registered during this test only. It fails on this
        // accelerator, and only until the failure is turned off
        bool fail = true;
        var compiledKernel = new TestCPUKernel(
            () => fail && Accelerator.Current == accelerator ? transient : null);
        var registered = new[] { compiledKernel };
        Context.RegisterKernels(registered);
        try
        {
            var report = accelerator.LoadKernels();
            var status = Assert.Single(
                report.Kernels,
                kernel => ReferenceEquals(kernel.Exception, transient));
            Assert.Equal(KernelLoadState.NotLoaded, status.State);
            Assert.Throws<KernelLoadException>(() => report.EnsureAllLoaded());
            Assert.Equal(
                KernelLoadState.NotLoaded,
                accelerator.GetKernelStatus(compiledKernel).State);

            fail = false;
            accelerator.LoadKernels();
            Assert.Equal(2, compiledKernel.NumLoads);
            Assert.Equal(
                KernelLoadState.Loaded,
                accelerator.GetKernelStatus(compiledKernel).State);
        }
        finally
        {
            Context.UnregisterKernels(registered);
        }
    }

    /// <summary>
    /// Driver errors that are not a lack of resources, such as compile errors, are
    /// stored, and later launches report them without loading the kernel again.
    /// </summary>
    [Theory]
    [InlineData("CudaInvalidPtx")]
    [InlineData("ROCmInvalidValue")]
    [InlineData("CLBuildFailure")]
    [InlineData("MetalCompileFailure")]
    public void DriverError_IsNotRetried(string failure)
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = CreateCPUAccelerator(context);
        var error = CreateLoadFailure(failure);
        var compiledKernel = new TestCPUKernel(() => error);

        for (int i = 0; i < 3; ++i)
        {
            var exception = Assert.Throws<KernelLoadException>(
                () => GetKernel<CPUKernel>(accelerator.DefaultStream, compiledKernel));
            Assert.Same(error, exception.InnerException);
            Assert.Equal(KernelLoadState.Failed, exception.Status!.State);
        }
        Assert.Equal(1, compiledKernel.NumLoads);
        Assert.Equal(
            KernelLoadState.Failed,
            accelerator.GetKernelStatus(compiledKernel).State);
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
    /// Loading a kernel explicitly that the device cannot run throws, like a launch
    /// of it reports, and leaves the kernel that was loaded before usable. A kernel
    /// that an explicit load replaces stays alive until the accelerator is disposed.
    /// </summary>
    [SkippableFact]
    [Trait("Backend", "Metal")]
    [Trait("Category", "Execution")]
    public void Metal_LoadCompiledKernel_ChecksCompatibilityAndKeepsOldKernel()
    {
        using var context = CreateMetalContext();
        using var accelerator = CreateMetalAccelerator(context);
        var family = accelerator.Device.GPUFamily;
        var id = Guid.NewGuid();
        var compatible = new TestMetalKernel(MetalSource, family, id: id);
        var incompatible = new TestMetalKernel(MetalSource, family + 1, id: id);
        var replacement = new TestMetalKernel(MetalSource, family, id: id);

        var kernel = accelerator.LoadCompiledKernel(compatible);
        var exception = Assert.Throws<CapabilityNotSupportedException>(
            () => accelerator.LoadCompiledKernel(incompatible));
        Assert.Equal(
            $"Kernel requires Metal GPU family {family + 1} but device is {family}.",
            exception.Message);
        Assert.Equal(0, incompatible.NumLoads);
        Assert.Same(kernel, GetKernel<MetalKernel>(
            accelerator.DefaultStream,
            compatible));

        var newKernel = accelerator.LoadCompiledKernel(replacement);
        Assert.NotSame(kernel, newKernel);
        Assert.False(kernel.IsDisposed);
        Assert.Same(newKernel, GetKernel<MetalKernel>(
            accelerator.DefaultStream,
            compatible));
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
    [Trait("Backend", "Metal")]
    [Trait("Category", "Execution")]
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
    [Trait("Backend", "Metal")]
    [Trait("Category", "Execution")]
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
    [Trait("Backend", "Metal")]
    [Trait("Category", "Execution")]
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
    [Trait("Backend", "Metal")]
    [Trait("Category", "Execution")]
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
    [Trait("Backend", "Metal")]
    [Trait("Category", "Execution")]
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
    [Trait("Backend", "Metal")]
    [Trait("Category", "Execution")]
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

    /// <summary>
    /// Prepares a launch of the given number of threads with an automatic group
    /// size for the loaded kernel, and checks that the group size is the automatic
    /// group size of the kernel, which does not exceed its maximum, and that the
    /// grid covers all threads in whole groups.
    /// </summary>
    private static void AssertAutoGroupLaunch(
        Accelerator accelerator,
        Kernel kernel,
        long numThreads)
    {
        int maxGroupSize = kernel.MaxNumThreadsPerGroup
            ?? accelerator.MaxNumThreadsPerGroup;
        Assert.InRange(kernel.AutoGroupSize, 1, maxGroupSize);

        var launchConfig = accelerator.PrepareKernelLaunch(
            kernel,
            KernelConfig.ForThreads(numThreads));
        Assert.Equal(kernel.AutoGroupSize, launchConfig.GroupSize);
        Assert.Equal(
            (numThreads + kernel.AutoGroupSize - 1) / kernel.AutoGroupSize,
            launchConfig.GridSize);
        Assert.InRange(launchConfig.NumThreads, numThreads, numThreads + maxGroupSize);
    }

    /// <summary>
    /// A launch with group size 0 resolves to the automatic group size of the loaded
    /// kernel with the grid rounded up, and a single thread is a grid of one group.
    /// </summary>
    [Theory]
    [InlineData(1L)]
    [InlineData(7L)]
    [InlineData(8L)]
    [InlineData(1001L)]
    [InlineData(1L << 33)]
    public void AutomaticGroupSize_ResolvesForLoadedKernel(long numThreads)
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = CreateCPUAccelerator(context);
        var kernel = GetKernel<CPUKernel>(
            accelerator.DefaultStream,
            new TestCPUKernel());
        AssertAutoGroupLaunch(accelerator, kernel, numThreads);
    }

    /// <summary>
    /// An automatic launch of no threads is rejected before the launch is prepared.
    /// </summary>
    [Fact]
    public void AutomaticGroupSize_RejectsZeroThreads()
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => KernelConfig.ForThreads(0));
        Assert.Equal("numDataElements", exception.ParamName);
    }

    /// <summary>
    /// Metal resolves the automatic group size for the pipeline of the loaded
    /// kernel, which does not exceed the limit of the pipeline.
    /// </summary>
    [SkippableTheory]
    [InlineData(1L)]
    [InlineData(1001L)]
    [InlineData(1L << 33)]
    [Trait("Backend", "Metal")]
    [Trait("Category", "Execution")]
    public void Metal_AutomaticGroupSize_ResolvesForLoadedKernel(long numThreads)
    {
        using var context = CreateMetalContext();
        using var accelerator = CreateMetalAccelerator(context);
        var kernel = GetKernel<MetalKernel>(
            accelerator.DefaultStream,
            new TestMetalKernel(MetalSource, accelerator.Device.GPUFamily));
        AssertAutoGroupLaunch(accelerator, kernel, numThreads);
    }

    /// <summary>
    /// The single-warp variant of a kernel is loaded at its first launch only, and
    /// its status is optional.
    /// </summary>
    [Fact]
    public void SingleWarpVariant_IsLoadedAtItsFirstLaunch()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = CreateCPUAccelerator(context);
        var variant = new TestCPUVariant();
        var compiledKernel = new TestCPUKernelWithVariant(variant);

        var kernel = GetKernel<CPUKernel>(accelerator.DefaultStream, compiledKernel);
        var notLoaded = accelerator.GetKernelStatus(variant);
        Assert.Equal(KernelLoadState.NotLoaded, notLoaded.State);
        Assert.Equal("TestCPUKernel (single warp)", notLoaded.KernelName);
        Assert.True(notLoaded.IsOptional);
        Assert.False(accelerator.GetKernelStatus(compiledKernel).IsOptional);
        Assert.Equal(0, variant.NumLoads);

        var variantKernel = GetVariant<CPUKernel>(
            accelerator.DefaultStream,
            compiledKernel);
        Assert.NotSame(kernel, variantKernel);
        Assert.Same(variant, variantKernel.CompiledKernel);
        Assert.Equal(8, variantKernel.MaxNumThreadsPerGroup);
        var loaded = accelerator.GetKernelStatus(variant);
        Assert.Equal(KernelLoadState.Loaded, loaded.State);
        Assert.True(loaded.IsOptional);
        Assert.Same(
            variantKernel,
            GetVariant<CPUKernel>(accelerator.DefaultStream, compiledKernel));
        Assert.Equal(1, variant.NumLoads);
        Assert.Equal(1, compiledKernel.NumLoads);
    }

    /// <summary>
    /// Launches of a single-warp variant that cannot be loaded run the kernel
    /// itself, and the variant keeps its failure and is not loaded again.
    /// </summary>
    [Fact]
    public void FailedSingleWarpVariant_RunsKernelAndIsNotRetried()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = CreateCPUAccelerator(context);
        var variant = new TestCPUVariant(
            () => new InvalidOperationException("the driver rejected the variant"));
        var compiledKernel = new TestCPUKernelWithVariant(variant);

        var kernels = Enumerable.Range(0, 3)
            .Select(_ => GetVariant<CPUKernel>(
                accelerator.DefaultStream,
                compiledKernel))
            .ToArray();
        Assert.All(
            kernels,
            kernel => Assert.Same(compiledKernel, kernel.CompiledKernel));
        Assert.All(kernels, kernel => Assert.Same(kernels[0], kernel));
        Assert.Same(
            kernels[0],
            GetKernel<CPUKernel>(accelerator.DefaultStream, compiledKernel));
        Assert.Equal(1, variant.NumLoads);
        Assert.Equal(1, compiledKernel.NumLoads);

        var status = accelerator.GetKernelStatus(variant);
        Assert.Equal(KernelLoadState.Failed, status.State);
        Assert.Equal("the driver rejected the variant", status.Reason);
        Assert.True(status.IsOptional);
        Assert.Equal(
            KernelLoadState.Loaded,
            accelerator.GetKernelStatus(compiledKernel).State);
    }

    /// <summary>
    /// A single-warp launch of a kernel whose variant and kernel cannot be loaded
    /// reports the reason of the kernel.
    /// </summary>
    [Fact]
    public void FailedKernelAndSingleWarpVariant_ReportReasonOfKernel()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = CreateCPUAccelerator(context);
        var variant = new TestCPUVariant(
            () => new InvalidOperationException("the driver rejected the variant"));
        var compiledKernel = new TestCPUKernelWithVariant(
            variant,
            () => new InvalidOperationException("the driver rejected the kernel"));

        var exception = Assert.Throws<KernelLoadException>(
            () => GetVariant<CPUKernel>(accelerator.DefaultStream, compiledKernel));
        Assert.Equal("TestCPUKernel", exception.Status!.KernelName);
        Assert.Equal("the driver rejected the kernel", exception.Status.Reason);
        Assert.Throws<KernelLoadException>(
            () => GetVariant<CPUKernel>(accelerator.DefaultStream, compiledKernel));
        Assert.Equal(1, variant.NumLoads);
        Assert.Equal(1, compiledKernel.NumLoads);
    }

    /// <summary>
    /// A single-warp variant runs its groups although its kernel cannot be loaded.
    /// </summary>
    [Fact]
    public void SingleWarpVariant_RunsAlthoughKernelFails()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = CreateCPUAccelerator(context);
        var variant = new TestCPUVariant();
        var compiledKernel = new TestCPUKernelWithVariant(
            variant,
            () => new InvalidOperationException("the driver rejected the kernel"));

        var variantKernel = GetVariant<CPUKernel>(
            accelerator.DefaultStream,
            compiledKernel);
        Assert.Same(variant, variantKernel.CompiledKernel);
        Assert.Throws<KernelLoadException>(
            () => GetKernel<CPUKernel>(accelerator.DefaultStream, compiledKernel));
        Assert.Equal(1, variant.NumLoads);
        Assert.Equal(1, compiledKernel.NumLoads);
    }

    /// <summary>
    /// Each accelerator loads its own single-warp variant, which it keeps after
    /// another accelerator that loaded the same variant was disposed, also when
    /// it runs the kernel instead of a variant that it could not load.
    /// </summary>
    [Fact]
    public void Accelerators_LaunchTheirOwnSingleWarpVariants()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var first = CreateCPUAccelerator(context);
        var variant = new TestCPUVariant();
        var compiledKernel = new TestCPUKernelWithVariant(variant);
        var failingVariant = new TestCPUVariant(
            () => new InvalidOperationException("the driver rejected the variant"));
        var fallbackKernel = new TestCPUKernelWithVariant(failingVariant);

        var firstVariant = GetVariant<CPUKernel>(first.DefaultStream, compiledKernel);
        var firstFallback = GetVariant<CPUKernel>(first.DefaultStream, fallbackKernel);
        using (var second = CreateCPUAccelerator(context))
        {
            var secondVariant = GetVariant<CPUKernel>(
                second.DefaultStream,
                compiledKernel);
            var secondFallback = GetVariant<CPUKernel>(
                second.DefaultStream,
                fallbackKernel);
            Assert.Same(second, secondVariant.Accelerator);
            Assert.NotSame(firstVariant, secondVariant);
            Assert.Same(fallbackKernel, secondFallback.CompiledKernel);
            Assert.NotSame(firstFallback, secondFallback);
        }
        Assert.Same(
            firstVariant,
            GetVariant<CPUKernel>(first.DefaultStream, compiledKernel));
        Assert.Same(
            firstFallback,
            GetVariant<CPUKernel>(first.DefaultStream, fallbackKernel));
        Assert.False(firstVariant.IsDisposed);
        Assert.False(firstFallback.IsDisposed);
        Assert.Equal(2, variant.NumLoads);
        Assert.Equal(2, failingVariant.NumLoads);
    }

    /// <summary>
    /// Single-warp launches of a Metal kernel whose variant the Metal compiler
    /// rejects run the pipeline of the kernel, and Metal builds the variant once.
    /// </summary>
    [SkippableFact]
    [Trait("Backend", "Metal")]
    [Trait("Category", "Execution")]
    public void Metal_InvalidSingleWarpVariant_RunsKernel()
    {
        using var context = CreateMetalContext();
        using var accelerator = CreateMetalAccelerator(context);
        var family = accelerator.Device.GPUFamily;
        var variant = new TestMetalKernel(
            BrokenMetalSource,
            family,
            singleWarpGroupSize: 32);
        var compiledKernel = new TestMetalKernel(MetalSource, family, variant: variant);

        var kernel = GetVariant<MetalKernel>(accelerator.DefaultStream, compiledKernel);
        Assert.Same(compiledKernel, kernel.CompiledKernel);
        Assert.NotEqual(IntPtr.Zero, kernel.PipelineState);
        var status = accelerator.GetKernelStatus(variant);
        Assert.Equal(KernelLoadState.Failed, status.State);
        Assert.True(status.IsOptional);
        Assert.StartsWith(
            "Failed to compile Metal library: ",
            status.Reason,
            StringComparison.Ordinal);
        Assert.IsType<MetalException>(status.Exception);

        Assert.Same(
            kernel,
            GetVariant<MetalKernel>(accelerator.DefaultStream, compiledKernel));
        Assert.Same(status, accelerator.GetKernelStatus(variant));
        Assert.Equal(1, compiledKernel.NumLoads);
    }

    /// <summary>
    /// A kernel that the device cannot run is loaded as its fallback variant, which
    /// its launches run; its status is loaded and tells that it uses the variant.
    /// </summary>
    [Fact]
    public void IncompatibleKernel_LoadsItsFallbackVariant()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = CreateCPUAccelerator(context);
        var fallback = new TestCPUFallbackKernel("TestCPUKernel (fallback)", false);
        var compiledKernel = new TestCPUFallbackKernel(
            "TestCPUKernel",
            true,
            fallback);

        var kernel = GetKernel<CPUKernel>(accelerator.DefaultStream, compiledKernel);
        Assert.Same(fallback, kernel.CompiledKernel);
        Assert.Same(
            kernel,
            GetKernel<CPUKernel>(accelerator.DefaultStream, compiledKernel));
        Assert.Equal(0, compiledKernel.NumLoads);
        Assert.Equal(1, fallback.NumLoads);

        var status = accelerator.GetKernelStatus(compiledKernel);
        Assert.Equal("TestCPUKernel", status.KernelName);
        Assert.Equal(KernelLoadState.Loaded, status.State);
        Assert.True(status.UsesFallbackVariant);
        Assert.False(status.IsOptional);
        Assert.Null(status.Reason);
        Assert.Same(status, accelerator.GetKernelStatus("TestCPUKernel"));
    }

    /// <summary>
    /// A kernel that the device can run is loaded itself, not its fallback variant.
    /// </summary>
    [Fact]
    public void CompatibleKernel_DoesNotLoadItsFallbackVariant()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = CreateCPUAccelerator(context);
        var fallback = new TestCPUFallbackKernel("TestCPUKernel (fallback)", false);
        var compiledKernel = new TestCPUFallbackKernel(
            "TestCPUKernel",
            false,
            fallback);

        var kernel = GetKernel<CPUKernel>(accelerator.DefaultStream, compiledKernel);
        Assert.Same(compiledKernel, kernel.CompiledKernel);
        Assert.Equal(1, compiledKernel.NumLoads);
        Assert.Equal(0, fallback.NumLoads);
        var status = accelerator.GetKernelStatus(compiledKernel);
        Assert.Equal(KernelLoadState.Loaded, status.State);
        Assert.False(status.UsesFallbackVariant);
    }

    /// <summary>
    /// A kernel whose fallback variant the device cannot run either is
    /// incompatible with the reasons of both, the one of the fallback variant after
    /// the one of the kernel, and neither is loaded.
    /// </summary>
    [Fact]
    public void IncompatibleKernelAndFallbackVariant_ReportTheKernel()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = CreateCPUAccelerator(context);
        var fallback = new TestCPUFallbackKernel("TestCPUKernel (fallback)", true);
        var compiledKernel = new TestCPUFallbackKernel(
            "TestCPUKernel",
            true,
            fallback);

        var exception = Assert.Throws<KernelLoadException>(
            () => GetKernel<CPUKernel>(accelerator.DefaultStream, compiledKernel));
        var status = exception.Status!;
        Assert.Equal("TestCPUKernel", status.KernelName);
        Assert.Equal(KernelLoadState.Incompatible, status.State);
        Assert.False(status.UsesFallbackVariant);
        const string Reason =
            "the device does not provide the capabilities the kernel requires";
        Assert.Equal(
            $"{Reason} Its fallback variant is incompatible as well: {Reason}",
            status.Reason);
        Assert.IsType<CapabilityNotSupportedException>(status.Exception);
        Assert.IsType<CapabilityNotSupportedException>(
            status.Exception!.InnerException);
        Assert.Equal(0, compiledKernel.NumLoads);
        Assert.Equal(0, fallback.NumLoads);
    }

    /// <summary>
    /// A kernel that the device can run but that fails to load, for example
    /// because the driver rejects it, keeps its failure: the fallback variant is
    /// only for devices that cannot run the kernel.
    /// </summary>
    [Fact]
    public void FailedKernel_DoesNotLoadItsFallbackVariant()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = CreateCPUAccelerator(context);
        var fallback = new TestCPUFallbackKernel("TestCPUKernel (fallback)", false);
        var compiledKernel = new TestCPUFallbackKernel(
            "TestCPUKernel",
            false,
            fallback,
            () => new InvalidOperationException("the driver rejected the kernel"));

        var exception = Assert.Throws<KernelLoadException>(
            () => GetKernel<CPUKernel>(accelerator.DefaultStream, compiledKernel));
        Assert.Equal(KernelLoadState.Failed, exception.Status!.State);
        Assert.Equal("the driver rejected the kernel", exception.Status.Reason);
        Assert.Equal(1, compiledKernel.NumLoads);
        Assert.Equal(0, fallback.NumLoads);
    }

    /// <summary>
    /// A Metal kernel for a newer GPU family than the device is loaded as its
    /// fallback variant for the family of the device, which Metal builds.
    /// </summary>
    [SkippableFact]
    [Trait("Backend", "Metal")]
    [Trait("Category", "Execution")]
    public void Metal_NewerGPUFamily_LoadsItsFallbackVariant()
    {
        using var context = CreateMetalContext();
        using var accelerator = CreateMetalAccelerator(context);
        var family = accelerator.Device.GPUFamily;
        var fallback = new TestMetalKernel(MetalSource, family);
        var compiledKernel = new TestMetalKernel(
            MetalSource,
            family + 1,
            fallback: fallback);

        MetalKernel? kernel = null;
        RunInAutoreleasePool(() =>
            kernel = GetKernel<MetalKernel>(accelerator.DefaultStream, compiledKernel));
        Assert.Same(fallback, kernel!.CompiledKernel);
        Assert.NotEqual(IntPtr.Zero, kernel.PipelineState);
        Assert.Equal(0, compiledKernel.NumLoads);
        Assert.Equal(1, fallback.NumLoads);
        var status = accelerator.GetKernelStatus(compiledKernel);
        Assert.Equal(KernelLoadState.Loaded, status.State);
        Assert.True(status.UsesFallbackVariant);
    }
}
