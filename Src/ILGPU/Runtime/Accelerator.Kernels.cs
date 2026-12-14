// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2017-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Accelerator.Kernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading;
using ILGPU.CodeGeneration;
using ILGPU.Resources;
using ILGPU.Util;

namespace ILGPU.Runtime;

partial class Accelerator
{
    #region Kernels

    /// <summary>
    /// Synchronizes loading kernels. It is always acquired before <see cref="_lock"/>.
    /// </summary>
    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private readonly object _kernelLock = new();

    /// <summary>
    /// The loaded kernel of each kernel slot (see <see cref="CompiledKernel.Slot"/>).
    /// Launches read it without a lock; entries are written under
    /// <see cref="_kernelLock"/>, and the array is replaced when it grows.
    /// </summary>
    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private volatile Kernel?[] _kernelTable = [];

    /// <summary>
    /// The load status of each kernel slot (guarded by <see cref="_kernelLock"/>).
    /// </summary>
    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private KernelLoadStatus?[] _kernelStatuses = [];

    /// <summary>
    /// The status of the last transient load failure of each kernel slot that is
    /// not loaded (guarded by <see cref="_kernelLock"/>). Unlike
    /// <see cref="_kernelStatuses"/>, it does not stop the next launch from loading
    /// the kernel, and it is cleared when the slot gets a kernel or a stored status.
    /// </summary>
    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private readonly Dictionary<int, KernelLoadStatus> _transientStatuses = [];

    /// <summary>
    /// All kernels this accelerator has loaded, to dispose them with the accelerator
    /// (guarded by <see cref="_kernelLock"/>).
    /// </summary>
    private InlineList<Kernel> _kernels = InlineList<Kernel>.Empty;

    /// <summary>
    /// True once <see cref="Dispose(bool)"/> has disposed all kernels (guarded by
    /// <see cref="_kernelLock"/>). Unlike <see cref="DisposeBase.IsDisposed"/>,
    /// which is set only after <see cref="Dispose(bool)"/> has returned, it is set
    /// before the kernel lock is released, so that a launch that waited for the
    /// lock during the disposal does not load a kernel that is never disposed.
    /// </summary>
    private bool _kernelsDisposed;

    /// <summary>
    /// Returns the accelerator type and the name of this accelerator for messages.
    /// </summary>
    private string KernelLoadTargetName => $"{AcceleratorType} ({Name})";

    /// <summary>
    /// Loads all kernels registered for the type of this accelerator that it has not
    /// tried to load before or could not load for a transient reason, such as a lack
    /// of device memory, the most specific kernels first, and returns the status
    /// of every registered kernel. It never throws for a kernel that cannot be
    /// loaded: call <see cref="KernelLoadReport.EnsureAllLoaded"/> on the result to
    /// fail if any kernel is not loaded. A kernel that could not be loaded keeps its
    /// status, and launching it throws a <see cref="KernelLoadException"/>. A kernel
    /// that the device cannot run is loaded as its fallback variant, if it has one
    /// that the device can run (see <see cref="KernelLoadStatus.UsesFallbackVariant"/>).
    /// </summary>
    /// <returns>The status of every registered kernel.</returns>
    public KernelLoadReport LoadKernels() =>
        new(KernelLoadTargetName, LoadRegisteredKernels());

    /// <summary>
    /// Returns the load status of the registered kernel with the given name on this
    /// accelerator without loading it. The name is the
    /// <see cref="CompiledKernel.DisplayName"/>, which ILGPUC sets to the name of the
    /// launched method (<c>Namespace.Type.Method</c>, and for an inline lambda
    /// <c>Namespace.Type.Method (File.cs:12)</c> with the file and the line of the
    /// launching statement), or the <see cref="CompiledKernel.KernelName"/>.
    /// </summary>
    /// <param name="kernelName">The name of the kernel.</param>
    /// <returns>
    /// The load status of the kernel, or <see langword="null"/> if no kernel with
    /// this name is registered for this accelerator or loaded by it.
    /// </returns>
    /// <remarks>
    /// If several kernels have this display name, the status of the first one
    /// registered is returned.
    /// </remarks>
    public KernelLoadStatus? GetKernelStatus(string kernelName)
    {
        if (kernelName is null)
            throw new ArgumentNullException(nameof(kernelName));

        var compiledKernels = GetRegisteredKernels();
        foreach (var compiledKernel in compiledKernels)
        {
            if (compiledKernel.DisplayName == kernelName)
                return GetKernelStatus(compiledKernel);
            if (compiledKernel.SingleWarpVariant is { } variant &&
                variant.DisplayName == kernelName)
            {
                return GetKernelStatus(variant);
            }
        }
        foreach (var compiledKernel in compiledKernels)
        {
            if (compiledKernel.KernelName == kernelName)
                return GetKernelStatus(compiledKernel);
        }

        // Kernels that are not registered, such as kernels loaded explicitly
        lock (_kernelLock)
        {
            foreach (var status in _kernelStatuses)
            {
                if (status?.KernelName == kernelName)
                    return status;
            }
        }
        return null;
    }

    /// <summary>
    /// Returns the load status of the given compiled kernel on this accelerator
    /// without loading it.
    /// </summary>
    /// <param name="compiledKernel">The compiled kernel.</param>
    /// <returns>The load status of the kernel.</returns>
    public KernelLoadStatus GetKernelStatus(CompiledKernel compiledKernel)
    {
        if (compiledKernel is null)
            throw new ArgumentNullException(nameof(compiledKernel));

        int slot = compiledKernel.Slot;
        lock (_kernelLock)
        {
            if (slot < _kernelStatuses.Length && _kernelStatuses[slot] is { } status)
                return status;

            // The last transient failure of a kernel that is not loaded
            if (_transientStatuses.TryGetValue(slot, out var transientStatus))
                return transientStatus;
        }
        return new(
            compiledKernel.DisplayName,
            AcceleratorType,
            KernelLoadState.NotLoaded,
            null,
            null)
        {
            IsOptional = IsOptional(compiledKernel),
        };
    }

    /// <summary>
    /// Returns true if the given compiled kernel is optional: a single-warp
    /// variant, whose launches run the kernel itself if it cannot be loaded.
    /// </summary>
    private static bool IsOptional(CompiledKernel compiledKernel) =>
        compiledKernel.SingleWarpGroupSize is not null;

    /// <summary>
    /// Loads all kernels registered for the type of this accelerator, the most
    /// specific kernels first, each followed by its single-warp variant. A kernel
    /// that cannot be loaded keeps its status and reason, and launching it throws a
    /// <see cref="KernelLoadException"/>; launches of a variant that cannot be
    /// loaded run its kernel.
    /// </summary>
    /// <returns>The status of each registered kernel and variant.</returns>
    private ImmutableArray<KernelLoadStatus> LoadRegisteredKernels()
    {
        var compiledKernels = GetRegisteredKernels();
        var statuses = ImmutableArray.CreateBuilder<KernelLoadStatus>(
            compiledKernels.Length);
        foreach (var compiledKernel in compiledKernels)
        {
            statuses.Add(GetOrLoadKernelStatus(compiledKernel));
            if (compiledKernel.SingleWarpVariant is { } variant)
                statuses.Add(GetOrLoadKernelStatus(variant));
        }
        return statuses.ToImmutable();
    }

    /// <summary>
    /// Returns all kernels registered for the type of this accelerator, the most
    /// specific kernels first.
    /// </summary>
    private CompiledKernel[] GetRegisteredKernels()
    {
        var compiledKernels = Context.GetCompiledKernels(AcceleratorType);

        // Sort by specificity: best match (highest ordinal) first, keeping the order
        // of registration otherwise
        var indices = new int[compiledKernels.Length];
        for (int i = 0; i < indices.Length; ++i)
            indices[i] = i;
        Array.Sort(indices, (a, b) =>
        {
            int result = compiledKernels[b].RequiredCapabilities.SpecificityOrdinal
                .CompareTo(compiledKernels[a].RequiredCapabilities.SpecificityOrdinal);
            return result != 0 ? result : a.CompareTo(b);
        });
        var sorted = new CompiledKernel[compiledKernels.Length];
        for (int i = 0; i < sorted.Length; ++i)
            sorted[i] = compiledKernels[indices[i]];
        return sorted;
    }

    /// <summary>
    /// Returns the loaded kernel of the given compiled kernel and loads it on first
    /// use.
    /// </summary>
    /// <typeparam name="TKernel">The accelerator-specific kernel type.</typeparam>
    /// <param name="compiledKernel">The compiled kernel to launch.</param>
    /// <returns>The loaded kernel.</returns>
    /// <exception cref="KernelLoadException">
    /// The kernel could not be loaded on this accelerator.
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal TKernel GetKernel<TKernel>(CompiledKernel compiledKernel)
        where TKernel : Kernel
    {
        var kernels = _kernelTable;
        int slot = compiledKernel.Slot;
        if ((uint)slot < (uint)kernels.Length && kernels[slot] is TKernel kernel)
            return kernel;
        return LoadKernelOnFirstUse<TKernel>(compiledKernel);
    }

    /// <summary>
    /// Loads the given compiled kernel unless this accelerator has tried to load it
    /// before, and returns the loaded kernel.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private TKernel LoadKernelOnFirstUse<TKernel>(CompiledKernel compiledKernel)
        where TKernel : Kernel
    {
        var status = GetOrLoadKernelStatus(compiledKernel);
        if (status.IsLoaded)
        {
            var kernels = _kernelTable;
            int slot = compiledKernel.Slot;
            if (slot < kernels.Length && kernels[slot] is TKernel kernel)
                return kernel;

            status = status with
            {
                State = KernelLoadState.Failed,
                Reason = string.Format(
                    CultureInfo.CurrentCulture,
                    RuntimeErrorMessages.KernelLoadedWithOtherType,
                    slot < kernels.Length ? kernels[slot]?.GetType().Name : null,
                    typeof(TKernel).Name),
            };
        }
        throw CreateKernelLoadException(status);
    }

    /// <summary>
    /// Returns the loaded single-warp variant of a compiled kernel and loads it on
    /// first use. If the variant cannot be loaded, it returns the loaded kernel
    /// itself, which runs every group, and later launches of the variant run the
    /// kernel without trying to load the variant again. This holds for a transient
    /// failure, such as a lack of memory, too: only <see cref="LoadKernels"/> tries
    /// to load the variant again.
    /// </summary>
    /// <typeparam name="TKernel">The accelerator-specific kernel type.</typeparam>
    /// <param name="variant">The single-warp variant to launch.</param>
    /// <param name="compiledKernel">The compiled kernel of the variant.</param>
    /// <returns>The loaded variant, or the loaded kernel.</returns>
    /// <exception cref="KernelLoadException">
    /// Neither the variant nor the kernel could be loaded on this accelerator.
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal TKernel GetKernelVariant<TKernel>(
        CompiledKernel variant,
        CompiledKernel compiledKernel)
        where TKernel : Kernel
    {
        var kernels = _kernelTable;
        int slot = variant.Slot;
        if ((uint)slot < (uint)kernels.Length && kernels[slot] is TKernel kernel)
            return kernel;
        return LoadKernelVariantOnFirstUse<TKernel>(variant, compiledKernel);
    }

    /// <summary>
    /// Loads the given single-warp variant unless this accelerator has tried to load
    /// it before, and returns it, or the loaded kernel if the variant is not loaded.
    /// The loaded kernel stays in the slot of the variant also after a transient
    /// failure, so that later launches do not try to load the variant again;
    /// <see cref="LoadKernels"/> does.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private TKernel LoadKernelVariantOnFirstUse<TKernel>(
        CompiledKernel variant,
        CompiledKernel compiledKernel)
        where TKernel : Kernel
    {
        int slot = variant.Slot;
        if (GetOrLoadKernelStatus(variant).IsLoaded)
        {
            var kernels = _kernelTable;
            if (slot < kernels.Length && kernels[slot] is TKernel loaded)
                return loaded;
        }

        // The kernel runs the groups of the variant, and launches of the variant
        // find it in the slot of the variant, whose status stays the one of the
        // variant. The kernel was loaded under the kernel lock and is disposed with
        // the other kernels; if the kernels were disposed since, the slot must not
        // keep it
        var kernel = GetKernel<TKernel>(compiledKernel);
        lock (_kernelLock)
        {
            if (_kernelsDisposed)
                throw new ObjectDisposedException(GetType().Name);
            var kernels = _kernelTable;
            if (slot < kernels.Length && kernels[slot] is TKernel current)
                return current;
            SetKernelTableEntry_Locked(slot, kernel);
        }
        return kernel;
    }

    /// <summary>
    /// Returns the load status of the given compiled kernel and loads it unless this
    /// accelerator has tried to load it before.
    /// </summary>
    /// <param name="compiledKernel">The compiled kernel.</param>
    /// <returns>The load status of the kernel.</returns>
    private KernelLoadStatus GetOrLoadKernelStatus(CompiledKernel compiledKernel)
    {
        int slot = compiledKernel.Slot;
        lock (_kernelLock)
        {
            if (_kernelsDisposed)
                throw new ObjectDisposedException(GetType().Name);
            if (slot < _kernelStatuses.Length && _kernelStatuses[slot] is { } status)
                return status;
            return TryLoadKernel_Locked(compiledKernel, slot);
        }
    }

    /// <summary>
    /// Loads the given compiled kernel, or its fallback variant if the device cannot
    /// run the kernel but the variant, and stores its status. Every exception thrown
    /// while loading is stored, so that the kernel is never loaded again, except for
    /// transient failures (see <see cref="IsTransientKernelLoadFailure"/>): their
    /// status is returned and remembered as the last transient status of the
    /// kernel, but not stored as its load status, so that the next launch or
    /// <see cref="LoadKernels"/> tries to load the kernel again.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Every exception is stored and rethrown at launch")]
    private KernelLoadStatus TryLoadKernel_Locked(CompiledKernel compiledKernel, int slot)
    {
        Kernel? kernel = null;
        KernelLoadStatus status;
        try
        {
            using var binding = BindScoped();
            var loadedKernel = CheckKernelOrFallbackCompatibility(compiledKernel);
            kernel = LoadKernelWithLimits(loadedKernel);
            status = new(
                compiledKernel.DisplayName,
                AcceleratorType,
                KernelLoadState.Loaded,
                null,
                null)
            {
                IsOptional = IsOptional(compiledKernel),
                UsesFallbackVariant = loadedKernel != compiledKernel,
            };
        }
        catch (Exception exception)
        {
            bool isTransient = IsTransientKernelLoadFailure(exception);
            status = new(
                compiledKernel.DisplayName,
                AcceleratorType,
                isTransient
                    ? KernelLoadState.NotLoaded
                    : IsKernelIncompatibility(exception)
                    ? KernelLoadState.Incompatible
                    : KernelLoadState.Failed,
                exception.Message,
                exception)
            {
                IsOptional = IsOptional(compiledKernel),
            };
            Trace.WriteLine(
                $"Kernel '{compiledKernel.DisplayName}' is not loaded on " +
                $"{KernelLoadTargetName}: {exception.Message}" +
                (isTransient ? " (loading it again at its next launch)" : string.Empty));

            // A transient failure keeps the kernel not loaded
            if (isTransient)
            {
                _transientStatuses[slot] = status;
                return status;
            }
        }
        SetKernel_Locked(slot, kernel, status);
        return status;
    }

    /// <summary>
    /// Verifies that the device of this accelerator can run the given compiled
    /// kernel or its fallback variant (see <see cref="CompiledKernel.FallbackVariant"/>),
    /// and returns the one to load: the kernel, or the variant if the device cannot
    /// run the kernel but the variant.
    /// </summary>
    /// <param name="compiledKernel">The compiled kernel to load.</param>
    /// <returns>The compiled kernel or its fallback variant.</returns>
    /// <exception cref="CapabilityNotSupportedException">
    /// The device can run neither the kernel nor its fallback variant. The reason
    /// is the one of the kernel, followed by the one of the fallback variant if
    /// the exception of the kernel is a <see cref="CapabilityNotSupportedException"/>
    /// (the exception of the kernel is its inner exception then).
    /// </exception>
    private CompiledKernel CheckKernelOrFallbackCompatibility(
        CompiledKernel compiledKernel)
    {
        try
        {
            CheckKernelCompatibility(compiledKernel);
            return compiledKernel;
        }
        catch (Exception exception) when (
            compiledKernel.FallbackVariant is { } fallback &&
            IsKernelIncompatibility(exception))
        {
            var fallbackException = GetKernelIncompatibility(fallback);
            if (fallbackException is not null)
            {
                // Report both reasons: the fallback variant can be incompatible
                // for another reason than the kernel
                if (exception is CapabilityNotSupportedException)
                {
                    throw new CapabilityNotSupportedException(
                        exception.Message +
                        " Its fallback variant is incompatible as well: " +
                        fallbackException.Message,
                        exception);
                }
                throw;
            }
            Trace.WriteLine(
                $"Kernel '{compiledKernel.DisplayName}' is loaded as its fallback " +
                $"variant on {KernelLoadTargetName}: {exception.Message}");
            return fallback;
        }
    }

    /// <summary>
    /// Returns the exception that tells why the device of this accelerator cannot
    /// run the given compiled kernel (see <see cref="CheckKernelCompatibility"/>),
    /// or null if it can.
    /// </summary>
    private Exception? GetKernelIncompatibility(CompiledKernel compiledKernel)
    {
        try
        {
            CheckKernelCompatibility(compiledKernel);
            return null;
        }
        catch (Exception exception) when (IsKernelIncompatibility(exception))
        {
            return exception;
        }
    }

    /// <summary>
    /// Stores the loaded kernel and the status of a kernel slot.
    /// </summary>
    private void SetKernel_Locked(int slot, Kernel? kernel, KernelLoadStatus status)
    {
        _transientStatuses.Remove(slot);
        if (slot >= _kernelStatuses.Length)
        {
            Array.Resize(
                ref _kernelStatuses,
                Math.Max(slot + 1, _kernelStatuses.Length * 2));
        }
        _kernelStatuses[slot] = status;
        if (kernel is null)
            return;

        _kernels.Add(kernel);
        SetKernelTableEntry_Locked(slot, kernel);
    }

    /// <summary>
    /// Stores the kernel that launches of a kernel slot run.
    /// </summary>
    private void SetKernelTableEntry_Locked(int slot, Kernel kernel)
    {
        var kernels = _kernelTable;
        if (slot < kernels.Length)
        {
            Volatile.Write(ref kernels[slot], kernel);
        }
        else
        {
            var newKernels = new Kernel?[Math.Max(slot + 1, _kernelStatuses.Length)];
            Array.Copy(kernels, newKernels, kernels.Length);
            newKernels[slot] = kernel;
            _kernelTable = newKernels;
        }
    }

    /// <summary>
    /// Creates the exception that reports that a kernel is not loaded.
    /// </summary>
    private KernelLoadException CreateKernelLoadException(KernelLoadStatus status) =>
        new(
            string.Format(
                CultureInfo.CurrentCulture,
                RuntimeErrorMessages.KernelNotLoaded,
                status.KernelName,
                KernelLoadTargetName,
                status.Reason),
            [status],
            status.Exception);

    /// <summary>
    /// Verifies that the device of this accelerator can run the given compiled
    /// kernel before it is loaded. Accelerators can override this method to check
    /// more properties of their device.
    /// </summary>
    /// <param name="compiledKernel">The compiled kernel to load.</param>
    /// <exception cref="CapabilityNotSupportedException">
    /// The device cannot run the kernel. The kernel is
    /// <see cref="KernelLoadState.Incompatible"/> with the message of the exception
    /// as reason.
    /// </exception>
    protected virtual void CheckKernelCompatibility(CompiledKernel compiledKernel)
    {
        if (compiledKernel is null)
            throw new ArgumentNullException(nameof(compiledKernel));

        var requirements = compiledKernel.RequiredCapabilities;
        if (compiledKernel.AcceleratorType == Device.AcceleratorType &&
            Device.Capabilities.IsCompatible(requirements))
        {
            return;
        }
        Device.Capabilities.CheckCompatibility(requirements);
        throw new CapabilityNotSupportedException(
            RuntimeErrorMessages.KernelCapabilitiesNotSupported);
    }

    /// <summary>
    /// Returns true if the given exception, thrown while loading a kernel, means
    /// that the device cannot run the kernel: the kernel is then
    /// <see cref="KernelLoadState.Incompatible"/> instead of
    /// <see cref="KernelLoadState.Failed"/>. Accelerators can override this method
    /// for exceptions of the checks they run while loading a kernel.
    /// </summary>
    /// <param name="exception">The exception thrown while loading a kernel.</param>
    /// <returns>True if the device cannot run the kernel.</returns>
    protected virtual bool IsKernelIncompatibility(Exception exception) =>
        exception is CapabilityNotSupportedException;

    /// <summary>
    /// Returns true if the given exception, thrown while loading a kernel, is a
    /// transient failure, such as a lack of device or host memory: the kernel then
    /// stays <see cref="KernelLoadState.NotLoaded"/>, and the next launch or
    /// <see cref="LoadKernels"/> tries to load it again, instead of
    /// <see cref="KernelLoadState.Failed"/>. By default, these are an
    /// <see cref="OutOfMemoryException"/> and the resource errors of the drivers:
    /// <c>CUDA_ERROR_OUT_OF_MEMORY</c> and <c>CUDA_ERROR_LAUNCH_OUT_OF_RESOURCES</c>
    /// (Cuda), <c>hipErrorOutOfMemory</c> (ROCm), and <c>CL_OUT_OF_RESOURCES</c>,
    /// <c>CL_OUT_OF_HOST_MEMORY</c> and <c>CL_MEM_OBJECT_ALLOCATION_FAILURE</c>
    /// (OpenCL). Accelerators can override this method.
    /// </summary>
    /// <param name="exception">The exception thrown while loading a kernel.</param>
    /// <returns>True if loading the kernel again may succeed.</returns>
    protected virtual bool IsTransientKernelLoadFailure(Exception exception) =>
        exception is OutOfMemoryException ||
        exception is AcceleratorException { IsTransientFailure: true };

    /// <summary>
    /// Loads a single compiled kernel and makes it the kernel that launches of
    /// compiled kernels with the same <see cref="CompiledKernel.Guid"/> run on this
    /// accelerator. Unlike a launch, it loads the kernel again even if this
    /// accelerator has loaded or failed to load it before, and it throws if the
    /// kernel cannot be loaded or the device cannot run it.
    /// </summary>
    /// <param name="compiledKernel">The compiled kernel to load.</param>
    /// <returns>The loaded runtime kernel.</returns>
    /// <exception cref="CapabilityNotSupportedException">
    /// The device cannot run the kernel, like a launch of it would report.
    /// </exception>
    /// <remarks>
    /// A kernel that this method replaces is not disposed, because a running launch
    /// may still use it: it stays alive until this accelerator is disposed.
    /// </remarks>
    public Kernel LoadCompiledKernel(CompiledKernel compiledKernel)
    {
        if (compiledKernel is null)
            throw new ArgumentNullException(nameof(compiledKernel));

        int slot = compiledKernel.Slot;
        lock (_kernelLock)
        {
            if (_kernelsDisposed)
                throw new ObjectDisposedException(GetType().Name);
            using var binding = BindScoped();
            CheckKernelCompatibility(compiledKernel);
            var kernel = LoadKernelWithLimits(compiledKernel);
            SetKernel_Locked(
                slot,
                kernel,
                new(
                    compiledKernel.DisplayName,
                    AcceleratorType,
                    KernelLoadState.Loaded,
                    null,
                    null)
                {
                    IsOptional = IsOptional(compiledKernel),
                });
            return kernel;
        }
    }

    /// <summary>
    /// Loads a single compiled kernel and determines its group sizes.
    /// </summary>
    private Kernel LoadKernelWithLimits(CompiledKernel compiledKernel)
    {
        var kernel = LoadKernel(compiledKernel);
        try
        {
            // The kernel may run fewer threads per group than the device, and its
            // shared memory may be sized for fewer threads
            int maxGroupSize = GetKernelMaxNumThreadsPerGroup(kernel);
            if (compiledKernel.MaxNumThreadsPerGroup is int compiledMaxGroupSize)
                maxGroupSize = Math.Min(maxGroupSize, compiledMaxGroupSize);
            kernel.MaxNumThreadsPerGroup = maxGroupSize;

            int autoGroupSize = EstimateGroupSize(kernel, 0, maxGroupSize, out int _);
            kernel.AutoGroupSize = autoGroupSize;
            return kernel;
        }
        catch
        {
            kernel.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Loads the given kernel (backend-specific implementation).
    /// </summary>
    /// <param name="compiledKernel">The compiled kernel to load.</param>
    /// <returns>The loaded kernel.</returns>
    protected abstract Kernel LoadKernel(CompiledKernel compiledKernel);

    /// <summary>
    /// Returns the maximum number of threads per group of the given loaded kernel
    /// on this accelerator, which can be less than <see cref="MaxNumThreadsPerGroup"/>.
    /// </summary>
    /// <param name="kernel">The loaded kernel.</param>
    /// <returns>The maximum number of threads per group of the kernel.</returns>
    protected virtual int GetKernelMaxNumThreadsPerGroup(Kernel kernel) =>
        MaxNumThreadsPerGroup;

    /// <summary>
    /// Prepares the launch of the given loaded kernel with the given configuration:
    /// a configuration with group size 0 gets the group size that its
    /// <see cref="KernelConfig.GroupSizeRequest"/> fits to the kernel (by default the
    /// kernel's automatic group size), and its grid is resolved to whole groups; an
    /// explicit group size is validated against the kernel's maximum.
    /// </summary>
    /// <param name="kernel">The kernel to prepare for launch.</param>
    /// <param name="kernelConfig">The kernel configuration.</param>
    /// <returns>The explicit configuration to launch.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// In case the specified group size or grid size is negative. The actual value of
    /// the exception is the offending size.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// In case the specified group launch dimension is incompatible with the current
    /// accelerator or the kernel, or no group size of the kernel satisfies the
    /// group-size request of the configuration.
    /// </exception>
    [MethodImpl(
        MethodImplOptions.AggressiveInlining |
        MethodImplOptions.AggressiveOptimization)]
    [NotInsideKernel, MustNotBeCalledByClient]
    public KernelConfig PrepareKernelLaunch(Kernel kernel, in KernelConfig kernelConfig)
    {
        int maxGroupSize = kernel.MaxNumThreadsPerGroup ?? MaxNumThreadsPerGroup;
        var launchConfig = ResolveKernelLaunch(
            kernelConfig,
            maxGroupSize,
            kernel.AutoGroupSize,
            WarpSize,
            MaxNumThreadsPerGroup,
            kernel.CompiledKernel.DisplayName);

        // Bind accelerator to make sure we have a valid execution context
        Bind();

        return launchConfig;
    }

    /// <summary>
    /// Resolves and validates the configuration of a launch of a loaded kernel: the
    /// shared routine of <see cref="PrepareKernelLaunch(Kernel, in KernelConfig)"/>
    /// and <see cref="AcceleratorStream.PrepareCPUKernelLaunch"/>, so that every
    /// backend chooses and checks group sizes alike.
    /// </summary>
    /// <param name="kernelConfig">The kernel configuration.</param>
    /// <param name="maxGroupSize">The maximum group size of the kernel.</param>
    /// <param name="autoGroupSize">The automatic group size of the kernel.</param>
    /// <param name="warpSize">The warp size of the accelerator.</param>
    /// <param name="deviceMaxGroupSize">The maximum group size of the device.</param>
    /// <param name="kernelName">The name of the kernel.</param>
    /// <returns>The explicit configuration to launch.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// In case the specified group size or grid size is negative.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// In case the group size exceeds the kernel's maximum, or no group size of the
    /// kernel satisfies the group-size request.
    /// </exception>
    internal static KernelConfig ResolveKernelLaunch(
        in KernelConfig kernelConfig,
        int maxGroupSize,
        int autoGroupSize,
        int warpSize,
        int deviceMaxGroupSize,
        string kernelName)
    {
        // Reject negative group sizes; only 0 selects the automatic group size
        if (kernelConfig.GroupSize < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(kernelConfig),
                kernelConfig.GroupSize,
                string.Format(
                    CultureInfo.CurrentCulture,
                    RuntimeErrorMessages.InvalidKernelLaunchNegativeGroupSize,
                    kernelConfig.GroupSize));
        }

        // Reject negative grid sizes, which the 1D constructors of the
        // configuration do not check
        if (kernelConfig.GridSize < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(kernelConfig),
                kernelConfig.GridSize,
                string.Format(
                    CultureInfo.CurrentCulture,
                    RuntimeErrorMessages.InvalidKernelLaunchNegativeGridSize,
                    kernelConfig.GridSize));
        }

        // Fit the group-size request to the kernel, which never exceeds its maximum
        if (kernelConfig.NeedsAutomaticGrouping)
        {
            var request = kernelConfig.GroupSizeRequest;
            int groupSize = KernelConfig.FitGroupSize(
                request,
                maxGroupSize,
                autoGroupSize,
                warpSize);
            if (groupSize < 1)
            {
                throw CreateRequestNotSatisfiableException(
                    request,
                    maxGroupSize,
                    warpSize,
                    deviceMaxGroupSize,
                    kernelName);
            }
            return kernelConfig.ResolveForKernel(groupSize);
        }

        // Check for compatibility to launch this kernel on the current accelerator
        if (kernelConfig.GroupSize > maxGroupSize)
        {
            throw CreateInvalidGroupSizeException(
                kernelName,
                kernelConfig.GroupSize,
                maxGroupSize,
                deviceMaxGroupSize);
        }
        return kernelConfig;
    }

    /// <summary>
    /// Creates the exception reporting a group size above the maximum of a kernel.
    /// </summary>
    /// <param name="kernelName">The name of the kernel to launch.</param>
    /// <param name="groupSize">The group size of the launch.</param>
    /// <param name="maxGroupSize">The maximum group size of the kernel.</param>
    /// <param name="deviceMaxGroupSize">The maximum group size of the device.</param>
    private static InvalidOperationException CreateInvalidGroupSizeException(
        string kernelName,
        int groupSize,
        int maxGroupSize,
        int deviceMaxGroupSize) =>
        new(maxGroupSize < deviceMaxGroupSize
            ? string.Format(
                CultureInfo.CurrentCulture,
                RuntimeErrorMessages.InvalidKernelLaunchKernelGroupDimension,
                groupSize,
                maxGroupSize,
                kernelName,
                deviceMaxGroupSize)
            : string.Format(
                CultureInfo.CurrentCulture,
                RuntimeErrorMessages.InvalidKernelLaunchGroupDimension,
                groupSize,
                deviceMaxGroupSize));

    /// <summary>
    /// Creates the exception reporting a group-size request that no group size of a
    /// kernel satisfies.
    /// </summary>
    /// <param name="request">The group-size request.</param>
    /// <param name="maxGroupSize">The maximum group size of the kernel.</param>
    /// <param name="warpSize">The warp size of the accelerator.</param>
    /// <param name="deviceMaxGroupSize">The maximum group size of the device.</param>
    /// <param name="kernelName">The name of the kernel to launch.</param>
    private static InvalidOperationException CreateRequestNotSatisfiableException(
        in GroupSizeRequest request,
        int maxGroupSize,
        int warpSize,
        int deviceMaxGroupSize,
        string kernelName) =>
        new(string.Format(
            CultureInfo.CurrentCulture,
            RuntimeErrorMessages.KernelGroupSizeRequestNotSatisfiable,
            kernelName,
            request.Minimum,
            request.Multiple switch
            {
                GroupSizeMultiple.Warp => string.Format(
                    CultureInfo.CurrentCulture,
                    RuntimeErrorMessages.KernelGroupSizeRequestWarpMultiple,
                    warpSize),
                GroupSizeMultiple.PowerOfTwo =>
                    RuntimeErrorMessages.KernelGroupSizeRequestPowerOfTwo,
                _ => string.Empty,
            },
            maxGroupSize,
            deviceMaxGroupSize));

    /// <summary>
    /// Disposes all kernels (called with <see cref="_kernelLock"/> and
    /// <see cref="_lock"/> acquired).
    /// </summary>
    private void DisposeKernels_Locked()
    {
        _kernelsDisposed = true;
        _kernelTable = [];
        _kernelStatuses = [];
        foreach (var kernel in _kernels)
            kernel.Dispose();
        _kernels.Clear();
    }

    #endregion
}
