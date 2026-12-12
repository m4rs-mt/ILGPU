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
using System.Globalization;
using System.Runtime.CompilerServices;
using ILGPU.CodeGeneration;
using ILGPU.Resources;
using ILGPU.Util;

namespace ILGPU.Runtime;

partial class Accelerator
{
    #region Kernels

    /// <summary>
    /// Maps kernels to launch ids.
    /// </summary>
    private InlineList<Kernel> _kernels = InlineList<Kernel>.Empty;

    /// <summary>
    /// Triggers a kernel load of all registered kernels.
    /// </summary>
    private void LoadKernels()
    {
        // Collect compatible compiled kernels
        var compatible = new System.Collections.Generic.List<CompiledKernel>();
        Context.ForEachCompiledKernel(AcceleratorType, compiledKernel =>
        {
            if (compiledKernel.AcceleratorType != Device.AcceleratorType)
                return;

            // Skip incompatible kernels instead of throwing
            if (!Device.Capabilities.IsCompatible(
                compiledKernel.RequiredCapabilities))
                return;

            compatible.Add(compiledKernel);
        });

        // Sort by specificity — best match (highest ordinal) first
        compatible.Sort((a, b) =>
            b.RequiredCapabilities.SpecificityOrdinal.CompareTo(
                a.RequiredCapabilities.SpecificityOrdinal));

        // Load in sorted order. A kernel that fails to load (e.g. the driver
        // cannot build it for this device) is skipped so the remaining kernels
        // stay usable; launching it reports that it is not loaded.
        _kernels = InlineList<Kernel>.Create(compatible.Count);
        foreach (var compiledKernel in compatible)
        {
            try
            {
                LoadCompiledKernel(compiledKernel);
            }
            catch (AcceleratorException exception)
            {
                System.Diagnostics.Trace.WriteLine(
                    $"Skipped kernel '{compiledKernel.KernelName}' on " +
                    $"{AcceleratorType}: {exception.Message}");
            }
        }
    }

    /// <summary>
    /// Loads a single compiled kernel and makes it available for launching.
    /// The kernel's <see cref="CompiledKernel.OnKernelLoaded"/> callback is
    /// invoked to cache the loaded runtime kernel reference.
    /// </summary>
    /// <param name="compiledKernel">The compiled kernel to load.</param>
    /// <returns>The loaded runtime kernel.</returns>
    public Kernel LoadCompiledKernel(CompiledKernel compiledKernel)
    {
        var kernel = LoadKernel(compiledKernel);

        // The kernel may run fewer threads per group than the device, and its
        // shared memory may be sized for fewer threads
        int maxGroupSize = GetKernelMaxNumThreadsPerGroup(kernel);
        if (compiledKernel.MaxNumThreadsPerGroup is int compiledMaxGroupSize)
            maxGroupSize = Math.Min(maxGroupSize, compiledMaxGroupSize);
        kernel.MaxNumThreadsPerGroup = maxGroupSize;

        int autoGroupSize = EstimateGroupSize(kernel, 0, maxGroupSize, out int _);
        kernel.AutoGroupSize = autoGroupSize;
        compiledKernel.OnKernelLoaded(kernel);
        _kernels.Add(kernel);
        return kernel;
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
    /// Launches the specified kernel by id using the stream and configuration provided.
    /// </summary>
    /// <param name="kernel">The kernel to prepare for launch.</param>
    /// <param name="kernelConfig">The kernel configuration.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// In case the specified group size or grid size is negative. The actual value of
    /// the exception is the offending size.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// In case the specified group launch dimension is incompatible with the current
    /// accelerator or the kernel.
    /// </exception>
    [MethodImpl(
        MethodImplOptions.AggressiveInlining |
        MethodImplOptions.AggressiveOptimization)]
    [NotInsideKernel, MustNotBeCalledByClient]
    public KernelConfig PrepareKernelLaunch(Kernel kernel, in KernelConfig kernelConfig)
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

        // Adjust kernel launch dimensions and shared memory information
        var launchConfig = kernelConfig.WithAutoGroupSize(kernel.AutoGroupSize);

        // Check for compatibility to launch this kernel on the current accelerator
        int maxGroupSize = kernel.MaxNumThreadsPerGroup ?? MaxNumThreadsPerGroup;
        if (launchConfig.Dimension.GroupSize > maxGroupSize)
        {
            throw CreateInvalidGroupSizeException(
                kernel,
                launchConfig.Dimension.GroupSize,
                maxGroupSize);
        }

        // Bind accelerator to make sure we have a valid execution context
        Bind();

        return launchConfig;
    }

    /// <summary>
    /// Creates the exception reporting a group size above the maximum of a kernel.
    /// </summary>
    /// <param name="kernel">The kernel to launch.</param>
    /// <param name="groupSize">The group size of the launch.</param>
    /// <param name="maxGroupSize">The maximum group size of the kernel.</param>
    private InvalidOperationException CreateInvalidGroupSizeException(
        Kernel kernel,
        int groupSize,
        int maxGroupSize) =>
        new(maxGroupSize < MaxNumThreadsPerGroup
            ? string.Format(
                CultureInfo.CurrentCulture,
                RuntimeErrorMessages.InvalidKernelLaunchKernelGroupDimension,
                groupSize,
                maxGroupSize,
                kernel.CompiledKernel.KernelName,
                MaxNumThreadsPerGroup)
            : string.Format(
                CultureInfo.CurrentCulture,
                RuntimeErrorMessages.InvalidKernelLaunchGroupDimension,
                groupSize,
                MaxNumThreadsPerGroup));

    /// <summary>
    /// Prepares an implicitly grouped kernel launch, whose group size was chosen for
    /// the accelerator and not by the user. Groups larger than the kernel supports
    /// are reduced to its maximum number of threads per group, keeping at least the
    /// number of threads of the given configuration.
    /// </summary>
    /// <param name="kernel">The kernel to prepare for launch.</param>
    /// <param name="kernelConfig">The kernel configuration.</param>
    [MethodImpl(
        MethodImplOptions.AggressiveInlining |
        MethodImplOptions.AggressiveOptimization)]
    [NotInsideKernel, MustNotBeCalledByClient]
    public KernelConfig PrepareImplicitKernelLaunch(
        Kernel kernel,
        in KernelConfig kernelConfig)
    {
        int maxGroupSize = kernel.MaxNumThreadsPerGroup ?? MaxNumThreadsPerGroup;
        if (kernelConfig.GroupSize <= maxGroupSize)
            return PrepareKernelLaunch(kernel, kernelConfig);

        long gridSize = XMath.DivRoundUp(kernelConfig.NumThreads, maxGroupSize);
        return PrepareKernelLaunch(
            kernel,
            kernelConfig.WithGridSize(gridSize).WithGroupSize(maxGroupSize));
    }

    /// <summary>
    /// Disposes all kernels.
    /// </summary>
    private void DisposeKernels_Locked()
    {
        foreach (var kernel in _kernels)
            kernel.Dispose();
        _kernels.Clear();
    }

    #endregion
}
