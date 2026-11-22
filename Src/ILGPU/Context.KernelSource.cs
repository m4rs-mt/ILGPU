// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2024-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Context.KernelSource.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using ILGPU.Runtime;

namespace ILGPU;

/// <summary>
/// Represents the main ILGPU context.
/// </summary>
/// <remarks>Members of this class are thread-safe.</remarks>
partial class Context
{
    /// <summary>
    /// Synchronizes the registered kernels and the kernel slots.
    /// </summary>
    private static readonly object _compiledKernelsLock = new();

    private static readonly List<CompiledKernel>?[] _compiledKernels =
        new List<CompiledKernel>?[(int)AcceleratorType.NumAcceleratorTypes];

    /// <summary>
    /// Maps the id of each compiled kernel to the slot of its loaded kernel in the
    /// kernel table of every accelerator.
    /// </summary>
    private static readonly Dictionary<Guid, int> _kernelSlots = [];

    /// <summary>
    /// Returns the number of registered compiled kernels.
    /// </summary>
    public static int NumCompiledKernels { get; private set; }

    /// <summary>
    /// Returns the number of compiled kernels.
    /// </summary>
    /// <param name="acceleratorType">The accelerator type.</param>
    /// <returns>The number of compiled kernels for the given accelerator type.</returns>
    public static int GetNumCompiledKernels(AcceleratorType acceleratorType)
    {
        lock (_compiledKernelsLock)
            return _compiledKernels[(int)acceleratorType]?.Count ?? 0;
    }

    /// <summary>
    /// Registers the given kernels with the context. Accelerators load registered
    /// kernels when they are launched first, when
    /// <see cref="Accelerator.LoadKernels"/> is called, or when they are created with
    /// <see cref="KernelLoadingMode.Eager"/>.
    /// </summary>
    /// <typeparam name="TKernel">The kernel type.</typeparam>
    /// <param name="kernelsToAdd">The kernels to register.</param>
    public static void RegisterKernels<TKernel>(IReadOnlyList<TKernel> kernelsToAdd)
        where TKernel : CompiledKernel, ICompiledKernelKind
    {
        if (kernelsToAdd is null)
            throw new ArgumentNullException(nameof(kernelsToAdd));

        lock (_compiledKernelsLock)
        {
            ref var kernels = ref _compiledKernels[(int)TKernel.GeneralAcceleratorType];
            kernels ??= new(kernelsToAdd.Count);

            foreach (var kernel in kernelsToAdd)
                kernel.Slot = GetKernelSlot_Locked(kernel.Guid);
            kernels.AddRange(kernelsToAdd);
            NumCompiledKernels += kernelsToAdd.Count;
        }
    }

    /// <summary>
    /// Removes the given kernels from the registered kernels again. This is used by
    /// tests that register kernels for a short time.
    /// </summary>
    /// <typeparam name="TKernel">The kernel type.</typeparam>
    /// <param name="kernelsToRemove">The kernels to remove.</param>
    internal static void UnregisterKernels<TKernel>(
        IReadOnlyList<TKernel> kernelsToRemove)
        where TKernel : CompiledKernel, ICompiledKernelKind
    {
        lock (_compiledKernelsLock)
        {
            var kernels = _compiledKernels[(int)TKernel.GeneralAcceleratorType];
            if (kernels is null)
                return;
            foreach (var kernel in kernelsToRemove)
            {
                if (kernels.Remove(kernel))
                    --NumCompiledKernels;
            }
        }
    }

    /// <summary>
    /// Returns the registered compiled kernels of the given accelerator type.
    /// </summary>
    /// <param name="acceleratorType">The accelerator type.</param>
    /// <returns>A copy of the registered kernels.</returns>
    internal static CompiledKernel[] GetCompiledKernels(AcceleratorType acceleratorType)
    {
        lock (_compiledKernelsLock)
            return _compiledKernels[(int)acceleratorType]?.ToArray() ?? [];
    }

    /// <summary>
    /// Returns the slot of the loaded kernel of the compiled kernel with the given id
    /// in the kernel table of every accelerator.
    /// </summary>
    /// <param name="kernelId">The id of the compiled kernel.</param>
    /// <returns>The slot of the kernel.</returns>
    internal static int GetKernelSlot(Guid kernelId)
    {
        lock (_compiledKernelsLock)
            return GetKernelSlot_Locked(kernelId);
    }

    /// <summary>
    /// Returns the slot of the compiled kernel with the given id and adds a new slot
    /// for an id seen for the first time.
    /// </summary>
    private static int GetKernelSlot_Locked(Guid kernelId)
    {
        if (!_kernelSlots.TryGetValue(kernelId, out int slot))
        {
            slot = _kernelSlots.Count;
            _kernelSlots.Add(kernelId, slot);
        }
        return slot;
    }
}
