// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Availability.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime.Cuda;
using ILGPU.Runtime.Metal;
using ILGPU.Runtime.OpenCL;
using ILGPU.Runtime.ROCm;
using ILGPUC.Backends;
using ILGPUC.Compilers;
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ILGPUC.Tests.Framework;

/// <summary>
/// Cached compiler detection — detects available native compilers once per process.
/// Supports both local and remote compiler services via
/// <see cref="CompilerManagerFactory"/>.
/// </summary>
static class Availability
{
    /// <summary>
    /// The environment variable that the CI job of the tests without a GPU
    /// <c>Backend</c> trait (test-cpu) sets to <c>1</c>. A test that asks for the
    /// native compiler or a device of a GPU backend then fails instead of
    /// skipping: it lacks the trait that runs it in the job of the backend.
    /// </summary>
    public const string NoGpuSkipsVariable = "ILGPU_TEST_NO_GPU_SKIPS";

    /// <summary>
    /// True if <see cref="NoGpuSkipsVariable"/> is set.
    /// </summary>
    private static readonly bool s_noGpuSkips =
        Environment.GetEnvironmentVariable(NoGpuSkipsVariable) == "1";

    private static readonly ConcurrentDictionary<BackendType, Lazy<Task<bool>>>
        s_availability = new();

    private static readonly ConcurrentDictionary<BackendType, Lazy<bool>>
        s_runtimeAvailability = new();

    private static readonly Lazy<bool> s_metalDeviceOutput =
        new(ProbeMetalDeviceOutput);

    /// <summary>
    /// Returns true if a native compiler is available for the given backend.
    /// CPU always returns true (no external compiler needed).
    /// Uses <see cref="CompilerManagerFactory"/> to resolve local or remote
    /// compiler managers per backend.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown for a GPU backend if <see cref="NoGpuSkipsVariable"/> is set.
    /// </exception>
    public static async Task<bool> IsCompilerAvailableAsync(BackendType backend)
    {
        if (backend == BackendType.CPU)
            return true;
        ThrowIfNoGpuSkips(backend, "native compiler");

        var target = MapToTarget(backend);
        if (target is null)
            return false;

        var lazy = s_availability.GetOrAdd(backend, bt =>
            new Lazy<Task<bool>>(async () =>
            {
                var bttarget = MapToTarget(bt);
                if (bttarget is null)
                    return false;
                var manager = await CompilerManagerFactory
                    .ResolveAsync(bttarget.Value).ConfigureAwait(false);
                var caps = await manager.GetCapabilitiesAsync(
                    CancellationToken.None).ConfigureAwait(false);
                return caps.Compilers.Any(
                    c => c.Target == bttarget.Value && c.Available);
            }));

        return await lazy.Value.ConfigureAwait(false);
    }

    /// <summary>
    /// Maps the given backend type to a compilation target. Internal so
    /// <see cref="CompilerManagerFactory"/> can reuse the same mapping for
    /// its docker-default probe path.
    /// </summary>
    /// <param name="backend">The backend type.</param>
    internal static CompilationTarget? MapToTarget(BackendType backend) => backend switch
    {
        BackendType.Cuda => CompilationTarget.Cuda,
        BackendType.ROCm => CompilationTarget.Hip,
        BackendType.Metal => CompilationTarget.Metal,
        BackendType.OpenCL => CompilationTarget.OpenCLIntel,
        BackendType.CPU => null,
        _ => null,
    };

    /// <summary>
    /// Returns true if a usable runtime device exists for the given backend
    /// (e.g. an NVIDIA GPU for CUDA, an AMD GPU for ROCm, an Apple GPU for
    /// Metal, an OpenCL platform for OpenCL). CPU is always available.
    /// </summary>
    /// <remarks>
    /// This is a separate gate from <see cref="IsCompilerAvailableAsync"/>:
    /// the compiler check passes when nvcc/hipcc/etc. is reachable (locally
    /// or via a remote service / Docker container), which is enough for
    /// <c>BackendTests.NativeCompilation</c>. <see cref="ExecutionTests"/>
    /// additionally need a real device to launch the compiled kernel against,
    /// so they call this method too. Without this gate, GPU execution tests
    /// would crash with an opaque exit-code-134 process abort on machines
    /// that have a Docker-based compiler but no local GPU (e.g. macOS
    /// running the CUDA / ROCm containers).
    ///
    /// The probe calls each backend's <c>XxxDevice.GetDevices()</c>, which
    /// internally invokes the runtime's device enumeration API and is
    /// exception-safe — a missing driver, missing device, or mismatched
    /// platform yields an empty list rather than throwing. Result is cached
    /// per backend per process.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Thrown for a GPU backend if <see cref="NoGpuSkipsVariable"/> is set. Tests
    /// that adapt to a missing device instead of skipping use
    /// <see cref="HasRuntimeDevice"/>.
    /// </exception>
    public static bool IsRuntimeAvailable(BackendType backend)
    {
        if (backend != BackendType.CPU)
            ThrowIfNoGpuSkips(backend, "device");
        return HasRuntimeDevice(backend);
    }

    /// <summary>
    /// Returns true if a usable runtime device exists for the given backend, like
    /// <see cref="IsRuntimeAvailable"/>, for tests that adapt to a missing device
    /// instead of skipping, such as builds that run their programs only where a
    /// device exists. Unlike <see cref="IsRuntimeAvailable"/>, it does not fail if
    /// <see cref="NoGpuSkipsVariable"/> is set.
    /// </summary>
    public static bool HasRuntimeDevice(BackendType backend)
    {
        if (backend == BackendType.CPU)
            return true;

        var lazy = s_runtimeAvailability.GetOrAdd(backend, static bt =>
            new Lazy<bool>(() => ProbeRuntime(bt)));
        return lazy.Value;
    }

    /// <summary>
    /// Returns true if the device output of kernels (<c>Interop.Write</c>) reaches
    /// the console of the given backend. Only Metal can lack it: virtual devices,
    /// such as the Apple Paravirtual device of GitHub's macOS runners, cannot
    /// create the log state that carries it (see
    /// <see cref="MetalAccelerator.SupportsDeviceOutput"/>). Tests that assert the
    /// output skip if this returns false.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown for a GPU backend if <see cref="NoGpuSkipsVariable"/> is set.
    /// </exception>
    public static bool IsDeviceOutputAvailable(BackendType backend)
    {
        if (backend == BackendType.CPU)
            return true;
        ThrowIfNoGpuSkips(backend, "device");
        return backend != BackendType.Metal ||
            (HasRuntimeDevice(backend) && s_metalDeviceOutput.Value);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "The probe must never throw — any failure means the "
            + "device output is unavailable on this machine.")]
    private static bool ProbeMetalDeviceOutput()
    {
        try
        {
            using var context = Context.Create(b => b.Metal());
            using var accelerator = context.CreateMetalAccelerator(0);
            return accelerator.SupportsDeviceOutput;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Throws if <see cref="NoGpuSkipsVariable"/> is set: the calling test needs
    /// the <paramref name="requirement"/> of a GPU backend, which the job of the
    /// tests without a GPU trait does not have, so it would skip there and run
    /// nowhere.
    /// </summary>
    private static void ThrowIfNoGpuSkips(BackendType backend, string requirement)
    {
        if (!s_noGpuSkips)
            return;
        throw new InvalidOperationException(
            $"The test needs the {requirement} of {backend} but has no GPU trait, " +
            "so it runs in the job of the tests without one " +
            $"({NoGpuSkipsVariable}=1), where it would skip. Add " +
            $"[Trait(\"Backend\", \"{backend}\")], and " +
            "[Trait(\"Category\", \"Execution\")] if it needs a device, to run " +
            "it in the CI job of the backend (see tests.md).");
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "The probe must never throw — any failure means the "
            + "runtime is unavailable on this machine.")]
    private static bool ProbeRuntime(BackendType backend)
    {
        try
        {
            return backend switch
            {
                BackendType.Cuda => CudaDevice.GetDevices(_ => true).Length > 0,
                BackendType.ROCm => ROCmDevice.GetDevices().Length > 0,
                BackendType.Metal => MetalDevice.GetDevices().Length > 0,
                BackendType.OpenCL => CLDevice.GetDevices(_ => true).Length > 0,
                _ => false,
            };
        }
        catch
        {
            return false;
        }
    }
}
