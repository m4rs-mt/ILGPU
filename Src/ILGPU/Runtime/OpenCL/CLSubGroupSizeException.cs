// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CLSubGroupSizeException.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Collections.Immutable;

namespace ILGPU.Runtime.OpenCL;

/// <summary>
/// Describes why an OpenCL device cannot run a kernel in sub-groups of the size the
/// kernel depends on.
/// </summary>
public enum CLSubGroupSizeError
{
    /// <summary>
    /// The driver does not report the sub-group size of the kernel.
    /// </summary>
    UnknownSize,

    /// <summary>
    /// The device does not support the sub-group size the kernel was compiled for.
    /// </summary>
    SizeNotSupportedByDevice,

    /// <summary>
    /// The driver did not compile the kernel for the sub-group size the kernel
    /// requests from the OpenCL compiler.
    /// </summary>
    RequestNotKept,

    /// <summary>
    /// The device runs the kernel in sub-groups of another size than the one the
    /// kernel was compiled for.
    /// </summary>
    DifferentSize,

    /// <summary>
    /// The device runs the kernel in sub-groups smaller than the smallest size the
    /// kernel supports.
    /// </summary>
    SizeTooSmall,
}

/// <summary>
/// The exception that is thrown when an OpenCL accelerator loads a kernel whose
/// sub-group size the device does not provide. The device is incompatible with the
/// kernel: loading the kernel again on the same device gives the same result.
/// </summary>
[Serializable]
public sealed class CLSubGroupSizeException : AcceleratorException
{
    /// <summary>
    /// Initializes a new instance of the CLSubGroupSizeException class.
    /// </summary>
    public CLSubGroupSizeException()
    { }

    /// <summary>
    /// Initializes a new instance of the CLSubGroupSizeException class with a
    /// specified error message.
    /// </summary>
    /// <param name="message">The message that describes the error.</param>
    public CLSubGroupSizeException(string message)
        : base(message)
    { }

    /// <summary>
    /// Initializes a new instance of the CLSubGroupSizeException class with a
    /// specified error message and a reference to the inner exception that is the
    /// cause of this exception.
    /// </summary>
    /// <param name="message">
    /// The error message that explains the reason for the exception.
    /// </param>
    /// <param name="innerException">
    /// The exception that is the cause of the current exception, or a null reference
    /// if no inner exception is specified.
    /// </param>
    public CLSubGroupSizeException(string message, Exception innerException)
        : base(message, innerException)
    { }

    /// <summary>
    /// Initializes a new instance of the CLSubGroupSizeException class describing
    /// the kernel and the sub-group sizes.
    /// </summary>
    /// <param name="message">The message that describes the error.</param>
    /// <param name="kernelName">The name of the kernel.</param>
    /// <param name="error">Why the device cannot run the kernel.</param>
    /// <param name="kernelSize">
    /// The sub-group size the kernel was compiled for, or the smallest one it
    /// supports.
    /// </param>
    /// <param name="deviceSize">
    /// The sub-group size the driver reports, if any.
    /// </param>
    /// <param name="supportedSizes">The sub-group sizes the device supports.</param>
    public CLSubGroupSizeException(
        string message,
        string kernelName,
        CLSubGroupSizeError error,
        int kernelSize,
        int? deviceSize,
        ImmutableArray<int> supportedSizes)
        : base(message)
    {
        KernelName = kernelName;
        Error = error;
        KernelSubGroupSize = kernelSize;
        DeviceSubGroupSize = deviceSize;
        SupportedSubGroupSizes = supportedSizes.IsDefault ? [] : supportedSizes;
    }

    /// <summary>
    /// Returns the name of the kernel, if known.
    /// </summary>
    public string? KernelName { get; }

    /// <summary>
    /// Returns why the device cannot run the kernel.
    /// </summary>
    public CLSubGroupSizeError Error { get; }

    /// <summary>
    /// Returns the sub-group size the kernel was compiled for, or the smallest
    /// sub-group size it supports.
    /// </summary>
    public int KernelSubGroupSize { get; }

    /// <summary>
    /// Returns the sub-group size the driver reports for the kernel, if any: the
    /// size it runs the kernel in, or the size it compiled the kernel for if
    /// <see cref="Error"/> is <see cref="CLSubGroupSizeError.RequestNotKept"/>.
    /// </summary>
    public int? DeviceSubGroupSize { get; }

    /// <summary>
    /// Returns the sub-group sizes the device reports to support, or an empty array
    /// if it does not report them.
    /// </summary>
    public ImmutableArray<int> SupportedSubGroupSizes { get; } = [];

    /// <summary>
    /// Returns <see cref="AcceleratorType.OpenCL"/>.
    /// </summary>
    public override AcceleratorType AcceleratorType => AcceleratorType.OpenCL;
}
