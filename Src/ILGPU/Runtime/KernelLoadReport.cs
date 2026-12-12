// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelLoadReport.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Resources;
using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;

namespace ILGPU.Runtime;

/// <summary>
/// The load status of every kernel registered for an accelerator, returned by
/// <see cref="Accelerator.LoadKernels"/>.
/// </summary>
public sealed class KernelLoadReport
{
    /// <summary>
    /// Constructs a new report.
    /// </summary>
    /// <param name="acceleratorName">
    /// The accelerator type and the name of the accelerator for messages.
    /// </param>
    /// <param name="kernels">The status of each kernel.</param>
    internal KernelLoadReport(
        string acceleratorName,
        ImmutableArray<KernelLoadStatus> kernels)
    {
        AcceleratorName = acceleratorName;
        Kernels = kernels;
        NotLoadedKernels = kernels.Where(kernel => !kernel.IsLoaded).ToImmutableArray();
    }

    /// <summary>
    /// Returns the accelerator type and the name of the accelerator.
    /// </summary>
    public string AcceleratorName { get; }

    /// <summary>
    /// Returns the status of each kernel registered for the accelerator, the most
    /// specific kernels first.
    /// </summary>
    public ImmutableArray<KernelLoadStatus> Kernels { get; }

    /// <summary>
    /// Returns the status of each kernel that the accelerator could not load.
    /// </summary>
    public ImmutableArray<KernelLoadStatus> NotLoadedKernels { get; }

    /// <summary>
    /// Returns true if the accelerator loaded every kernel.
    /// </summary>
    public bool AllLoaded => NotLoadedKernels.IsEmpty;

    /// <summary>
    /// Throws a <see cref="KernelLoadException"/> that lists every kernel the
    /// accelerator could not load, if any.
    /// </summary>
    /// <returns>This report.</returns>
    /// <exception cref="KernelLoadException">
    /// The accelerator could not load at least one kernel.
    /// </exception>
    public KernelLoadReport EnsureAllLoaded()
    {
        if (AllLoaded)
            return this;

        var exceptions = NotLoadedKernels
            .Select(kernel => kernel.Exception)
            .OfType<Exception>()
            .ToArray();
        throw new KernelLoadException(
            string.Format(
                CultureInfo.CurrentCulture,
                RuntimeErrorMessages.KernelsNotLoaded,
                NotLoadedKernels.Length,
                Kernels.Length,
                AcceleratorName,
                string.Join(
                    "; ",
                    NotLoadedKernels.Select(kernel =>
                        $"'{kernel.KernelName}' ({kernel.State}): {kernel.Reason}"))),
            NotLoadedKernels,
            exceptions.Length switch
            {
                0 => null,
                1 => exceptions[0],
                _ => new AggregateException(exceptions),
            });
    }

    /// <summary>
    /// Returns the number of loaded kernels and the status of every kernel that is
    /// not loaded.
    /// </summary>
    public override string ToString() =>
        $"{Kernels.Length - NotLoadedKernels.Length} of {Kernels.Length} kernels " +
        $"loaded on {AcceleratorName}" +
        string.Concat(NotLoadedKernels.Select(kernel =>
            $"{Environment.NewLine}'{kernel.KernelName}' ({kernel.State}): " +
            kernel.Reason));
}
