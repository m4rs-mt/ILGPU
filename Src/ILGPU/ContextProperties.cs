// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2021-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ContextProperties.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System.Collections.Generic;

namespace ILGPU;

/// <summary>
/// Internal flags to specify the behavior of automatic page locking.
/// </summary>
public enum PageLockingMode
{
    /// <summary>
    /// All automatic page-locking allocations are disabled.
    /// </summary>
    /// <remarks>
    /// This is the default setting.
    /// </remarks>
    Default,

    /// <summary>
    /// All implicit memory allocations are automatically page locked by default
    /// during transfer operations. Note that externally allocated buffers need to
    /// be page-locked explicitly by the user.
    /// </summary>
    Auto,

    /// <summary>
    /// All memory buffers are page-locked automatically during transfer operations.
    /// This also affects buffers allocated by the user.
    /// </summary>
    Aggressive,
}

/// <summary>
/// Specifies when accelerators load the kernels compiled by ILGPUC.
/// </summary>
public enum KernelLoadingMode
{
    /// <summary>
    /// Accelerators load each kernel when it is launched first. Kernels that are
    /// never launched are never loaded, and the first launch of each kernel includes
    /// the time to load it.
    /// </summary>
    /// <remarks>
    /// This is the default setting. On Cuda, loading a module at a launch may
    /// synchronize the context, as with the lazy module loading of the Cuda driver:
    /// applications whose kernels rely on running at the same time as other kernels
    /// (for example a kernel that waits for a flag that another kernel sets) should
    /// load all kernels at startup with
    /// <see cref="Runtime.Accelerator.LoadKernels"/> and
    /// <see cref="Runtime.KernelLoadReport.EnsureAllLoaded"/>, or use
    /// <see cref="Eager"/>.
    /// </remarks>
    Lazy,

    /// <summary>
    /// Accelerators load all registered kernels when they are created, and kernels
    /// registered later when they are launched first. A kernel that cannot be loaded
    /// does not fail the creation of the accelerator: launching it reports why it is
    /// not loaded.
    /// </summary>
    Eager,
}

/// <summary>
/// Defines global context specific properties.
/// </summary>
public class ContextProperties
{
    #region Instance

    /// <summary>
    /// Stores all context-specific extension properties.
    /// </summary>
    private readonly Dictionary<string, object> _extensionProperties = [];

    /// <summary>
    /// Constructs an empty instance.
    /// </summary>
    internal ContextProperties() { }

    /// <summary>
    /// Constructs an instance based on the given source properties.
    /// </summary>
    private ContextProperties(Dictionary<string, object> sourceProperties)
    {
        _extensionProperties = new(sourceProperties);
    }

    #endregion

    #region Properties

    /// <summary>
    /// Defines which buffers should be automatically page locked by default.
    /// </summary>
    /// <remarks><see cref="PageLockingMode.Default"/> by default.</remarks>
    public PageLockingMode PageLockingMode { get; protected set; } =
        PageLockingMode.Default;

    /// <summary>
    /// Returns true if profiling is enabled on all streams.
    /// </summary>
    /// <remarks>Disabled by default.</remarks>
    public bool EnableProfiling { get; protected set; }

    /// <summary>
    /// Defines when accelerators load the kernels compiled by ILGPUC.
    /// </summary>
    /// <remarks><see cref="KernelLoadingMode.Lazy"/> by default.</remarks>
    public KernelLoadingMode KernelLoadingMode { get; protected set; } =
        KernelLoadingMode.Lazy;

    #endregion

    #region Methods

    /// <summary>
    /// Gets an extension property.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="key">The key.</param>
    /// <param name="defaultValue">
    /// The default value (if the key could not be found).
    /// </param>
    /// <returns>The retrieved value.</returns>
    public T GetExtensionProperty<T>(string key, T defaultValue)
        where T : struct =>
        _extensionProperties.TryGetValue(key, out var result)
        ? (T)result
        : defaultValue;

    /// <summary>
    /// Sets an extension property.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="key">The key.</param>
    /// <param name="value">The value to store.</param>
    protected void SetExtensionProperty<T>(string key, T value)
        where T : struct =>
        _extensionProperties[key] = value;

    /// <summary>
    /// Instantiates all properties by replacing the automatic detection modes
    /// with more specific enumeration values.
    /// </summary>
    internal ContextProperties InstantiateProperties() =>
        new(_extensionProperties)
        {
            PageLockingMode = PageLockingMode,
            EnableProfiling = EnableProfiling,
            KernelLoadingMode = KernelLoadingMode,
        };

    #endregion
}

