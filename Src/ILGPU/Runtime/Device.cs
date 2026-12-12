// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2021-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Device.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Util;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;

namespace ILGPU.Runtime;

/// <summary>
/// Represents an abstract device object.
/// </summary>
public interface IDevice
{
    #region Properties

    /// <summary>
    /// Returns the accelerator type of the device type.
    /// </summary>
    AcceleratorType AcceleratorType { get; }

    /// <summary>
    /// Returns the name of this device.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Returns the memory size in bytes.
    /// </summary>
    long MemorySize { get; }

    /// <summary>
    /// Returns the maximum size in bytes of a single memory buffer.
    /// </summary>
    long MaxBufferSize { get; }

    /// <summary>
    /// Returns the maximum number of threads of this accelerator.
    /// </summary>
    int MaxNumThreads { get; }

    /// <summary>
    /// Returns the maximum number of threads in a group.
    /// </summary>
    int MaxNumThreadsPerGroup { get; }

    /// <summary>
    /// Returns the maximum number of shared memory per thread group in bytes.
    /// </summary>
    int MaxSharedMemoryPerGroup { get; }

    /// <summary>
    /// Returns the maximum number of constant memory in bytes.
    /// </summary>
    int MaxConstantMemory { get; }

    /// <summary>
    /// Return the warp size.
    /// </summary>
    int WarpSize { get; }

    /// <summary>
    /// Returns the number of available multiprocessors.
    /// </summary>
    int NumMultiprocessors { get; }

    /// <summary>
    /// Returns the maximum number of threads per multiprocessor.
    /// </summary>
    int MaxNumThreadsPerMultiprocessor { get; }

    /// <summary>
    /// Returns the supported capabilities of this accelerator.
    /// </summary>
    AcceleratorCapabilities Capabilities { get; }

    /// <summary>
    /// Returns a kernel extent (a grouped index) with the maximum number of groups
    /// using the maximum number of threads per group to target all threads in parallel
    /// on this device.
    /// </summary>
    KernelSize OptimalKernelSize { get; }

    #endregion

    #region Methods

    /// <summary>
    /// Prints device information to the given text writer.
    /// </summary>
    /// <param name="writer">The target text writer to write to.</param>
    void PrintInformation(TextWriter writer);

    #endregion
}

/// <summary>
/// Represents an abstract device object.
/// </summary>
public interface IDeviceAcceleratorTypeInfo
{
    /// <summary>
    /// Returns the accelerator type of the device type.
    /// </summary>
    static abstract AcceleratorType AcceleratorType { get; }
}

/// <summary>
/// Represents a single device object.
/// </summary>
/// <param name="type">The accelerator type.</param>
public abstract class Device(AcceleratorType type) : IDevice, IAcceleratorBuilder
{
    #region Properties

    /// <summary>
    /// Returns the type of the associated accelerator.
    /// </summary>
    public AcceleratorType AcceleratorType { get; } = type;

    /// <summary>
    /// Returns the name of this device.
    /// </summary>
    public string Name { get; protected set; } = "<Unknown>";

    /// <summary>
    /// Returns the memory size in bytes.
    /// </summary>
    public long MemorySize { get; protected set; }

    /// <summary>
    /// Returns the maximum size in bytes of a single memory buffer. Every device
    /// sets this value: devices without a dedicated per-buffer limit report their
    /// memory size, and the CPU reports <see cref="long.MaxValue"/>.
    /// </summary>
    public long MaxBufferSize { get; protected set; }

    /// <summary>
    /// Returns true if this is an integrated device that shares its physical memory
    /// with the host. Always false for CPU devices.
    /// </summary>
    public bool IsIntegrated { get; protected set; }

    /// <summary>
    /// Returns the maximum number of threads of this accelerator.
    /// </summary>
    public int MaxNumThreads => NumMultiprocessors * MaxNumThreadsPerMultiprocessor;

    /// <summary>
    /// Returns the maximum number of threads in a group.
    /// </summary>
    public int MaxNumThreadsPerGroup { get; protected set; }

    /// <summary>
    /// Returns the maximum shared memory per thread group in bytes.
    /// </summary>
    public int MaxSharedMemoryPerGroup { get; protected set; }

    /// <summary>
    /// Returns the maximum number of constant memory in bytes.
    /// </summary>
    public int MaxConstantMemory { get; protected set; }

    /// <summary>
    /// Return the warp size.
    /// </summary>
    /// <remarks>
    /// OpenCL devices of vendors other than NVIDIA and AMD report 0 here: their warp
    /// size is resolved when an accelerator is created, whose warp size is at least 1.
    /// </remarks>
    public int WarpSize { get; protected set; }

    /// <summary>
    /// Returns the number of available multiprocessors.
    /// </summary>
    public int NumMultiprocessors { get; protected set; }

    /// <summary>
    /// Returns the maximum number of threads per multiprocessor.
    /// </summary>
    public int MaxNumThreadsPerMultiprocessor { get; protected set; }

    /// <summary>
    /// Returns the supported capabilities of this device.
    /// </summary>
    public AcceleratorCapabilities Capabilities { get; protected set; } =
        Utilities.InitNotNullable<AcceleratorCapabilities>();

    /// <summary>
    /// Updates the capabilities of this device. Used by accelerator types that
    /// detect additional capabilities after initial device construction
    /// (e.g., OpenCL sub-group detection).
    /// </summary>
    /// <param name="capabilities">The updated capabilities.</param>
    internal void SetCapabilities(AcceleratorCapabilities capabilities) =>
        Capabilities = capabilities;

    /// <summary>
    /// Returns a kernel extent (a grouped index) with the maximum number of groups
    /// using the maximum number of threads per group to target all threads in parallel
    /// on this device.
    /// </summary>
    /// <remarks>
    /// Device-wide: a loaded kernel can allow fewer threads per group
    /// (<see cref="Kernel.MaxNumThreadsPerGroup"/>), and a launch with a group size
    /// computed from this value then throws. Use <see cref="KernelConfig.ForThreads"/>
    /// or <see cref="KernelConfig.ForGroups"/> to let the launch choose a group size
    /// that fits the kernel.
    /// </remarks>
    public KernelSize OptimalKernelSize { get; protected set; }

    #endregion

    #region Methods

    /// <summary>
    /// Creates a new accelerator instance.
    /// </summary>
    /// <param name="context">The context instance.</param>
    /// <returns>The created accelerator instance.</returns>
    public abstract Accelerator CreateAccelerator(Context context);

    /// <summary>
    /// Prints device information to the given text writer.
    /// </summary>
    /// <param name="writer">The target text writer to write to.</param>
    public void PrintInformation(TextWriter writer)
    {
        if (writer is null)
            throw new ArgumentNullException(nameof(writer));

        PrintHeader(writer);
        PrintGeneralInfo(writer);
    }

    /// <summary>
    /// Prints general header information that should appear at the top.
    /// </summary>
    /// <param name="writer">The target text writer to write to.</param>
    protected virtual void PrintHeader(TextWriter writer)
    {
        writer.Write("Device: ");
        writer.WriteLine(Name);
        writer.Write("  Accelerator Type:                        ");
        writer.WriteLine(AcceleratorType.ToString());
    }

    /// <summary>
    /// Print general GPU specific information to the given text writer.
    /// </summary>
    /// <param name="writer">The target text writer to write to.</param>
    protected virtual void PrintGeneralInfo(TextWriter writer)
    {
        writer.Write("  Max number of threads:                     ");
        writer.WriteLine(MaxNumThreads);

        writer.Write("  Warp size:                                 ");
        writer.WriteLine(WarpSize);

        writer.Write("  Number of multiprocessors:                 ");
        writer.WriteLine(NumMultiprocessors);

        writer.Write("  Max number of threads/multiprocessor:      ");
        writer.WriteLine(MaxNumThreadsPerMultiprocessor);

        writer.Write("  Max number of threads/group:               ");
        writer.WriteLine(MaxNumThreadsPerGroup);

        writer.Write("  Optimal kernel size to target all threads: ");
        writer.WriteLine(OptimalKernelSize);

        writer.Write("  Integrated device:                         ");
        writer.WriteLine(IsIntegrated);

        writer.Write("  Total amount of global memory:             ");
        writer.WriteLine(
            "{0} bytes, {1} MB",
            MemorySize,
            MemorySize / (1024 * 1024));

        writer.Write("  Max size of a single buffer:               ");
        writer.WriteLine(
            "{0} bytes, {1} MB",
            MaxBufferSize,
            MaxBufferSize / (1024 * 1024));

        writer.Write("  Total amount of constant memory:           ");
        writer.WriteLine(
            "{0} bytes, {1} KB",
            MaxConstantMemory,
            MaxConstantMemory / 1024);

        writer.Write("  Total amount of shared memory per group:   ");
        writer.WriteLine(
            "{0} bytes, {1} KB",
            MaxSharedMemoryPerGroup,
            MaxSharedMemoryPerGroup / 1024);
    }

    #endregion

    #region Object

    /// <summary>
    /// Returns true if the given object is equal to the current device.
    /// </summary>
    /// <param name="obj">The other object.</param>
    /// <returns>
    /// True, if the given object is equal to the current device.
    /// </returns>
    public override bool Equals(object? obj) =>
        obj is Device device &&
        device.AcceleratorType == AcceleratorType &&
        device.Name == Name;

    /// <summary>
    /// Returns the hash code of this device.
    /// </summary>
    /// <returns>The hash code of this device.</returns>
    public override int GetHashCode() => (int)AcceleratorType;

    /// <summary>
    /// Returns the string representation of this accelerator description.
    /// </summary>
    /// <returns>The string representation of this accelerator.</returns>
    public override string ToString() =>
        $"{Name} [Type: {AcceleratorType}, WarpSize: {WarpSize}, " +
        $"MaxNumThreads: {MaxNumThreads}, " +
        $"MaxNumThreadsPerGroup: {MaxNumThreadsPerGroup}, " +
        $"MemorySize: {MemorySize}, " +
        $"MaxBufferSize: {MaxBufferSize}]";

    #endregion
}

/// <summary>
/// Extension methods for devices.
/// </summary>
public static class DeviceExtensions
{
    /// <summary>
    /// Prints device information to the standard <see cref="Console.Out"/> stream.
    /// </summary>
    /// <param name="device">The device to print.</param>
    public static void PrintInformation(this IDevice device) =>
        device.PrintInformation(Console.Out);
}

/// <summary>
/// A registry for device instances to avoid duplicate registrations.
/// </summary>
public sealed class DeviceRegistry
{
    #region Instance

    /// <summary>
    /// The set of all registered devices.
    /// </summary>
    private readonly HashSet<Device> _registered = [];

    /// <summary>
    /// Stores all registered accelerator device objects.
    /// </summary>
    private readonly
        ImmutableArray<Device>.Builder
        devices =
        ImmutableArray.CreateBuilder<Device>(8);

    #endregion

    #region Properties

    /// <summary>
    /// Returns the number of registered devices.
    /// </summary>
    public int Count => devices.Count;

    #endregion

    #region Methods

    /// <summary>
    /// Registers the given device.
    /// </summary>
    /// <param name="device">The device to register.</param>
    public void Register(Device device)
    {
        if (!_registered.Add(device))
            return;

        devices.Add(device);
    }

    /// <summary>
    /// Registers the given device if the predicate evaluates to true.
    /// </summary>
    /// <typeparam name="TDevice">The device class type.</typeparam>
    /// <param name="device">The device to register.</param>
    /// <param name="predicate">
    /// The device predicate to check whether to include the device or not.
    /// </param>
    public void Register<TDevice>(TDevice device, Predicate<TDevice> predicate)
        where TDevice : Device
    {
        if (predicate(device))
            Register(device);
    }

    /// <summary>
    /// Converts this registry into an immutable array.
    /// </summary>
    /// <returns>The created immutable array of devices.</returns>
    public ImmutableArray<Device> ToImmutable() => devices.ToImmutable();

    #endregion
}
