// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelLoadException.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Collections.Immutable;

namespace ILGPU.Runtime;

/// <summary>
/// The exception that is thrown when a kernel is launched on an accelerator that could
/// not load it. The exception that the accelerator caught while loading the kernel is
/// the inner exception.
/// </summary>
[Serializable]
public sealed class KernelLoadException : InvalidOperationException
{
    /// <summary>
    /// Initializes a new instance of the KernelLoadException class.
    /// </summary>
    public KernelLoadException()
    { }

    /// <summary>
    /// Initializes a new instance of the KernelLoadException class with a specified
    /// error message.
    /// </summary>
    /// <param name="message">The message that describes the error.</param>
    public KernelLoadException(string message)
        : base(message)
    { }

    /// <summary>
    /// Initializes a new instance of the KernelLoadException class with a specified
    /// error message and a reference to the inner exception that is the cause of this
    /// exception.
    /// </summary>
    /// <param name="message">
    /// The error message that explains the reason for the exception.
    /// </param>
    /// <param name="innerException">
    /// The exception that is the cause of the current exception, or a null reference
    /// if no inner exception is specified.
    /// </param>
    public KernelLoadException(string message, Exception innerException)
        : base(message, innerException)
    { }

    /// <summary>
    /// Initializes a new instance of the KernelLoadException class for the given
    /// kernels that are not loaded.
    /// </summary>
    /// <param name="message">The message that describes the error.</param>
    /// <param name="statuses">The status of each kernel that is not loaded.</param>
    /// <param name="innerException">
    /// The exception that is the cause of the current exception, if any.
    /// </param>
    internal KernelLoadException(
        string message,
        ImmutableArray<KernelLoadStatus> statuses,
        Exception? innerException)
        : base(message, innerException)
    {
        Statuses = statuses;
    }

    /// <summary>
    /// Returns the status of the first kernel that is not loaded, if known.
    /// </summary>
    public KernelLoadStatus? Status => Statuses.IsDefaultOrEmpty ? null : Statuses[0];

    /// <summary>
    /// Returns the status of each kernel that is not loaded.
    /// </summary>
    public ImmutableArray<KernelLoadStatus> Statuses { get; } =
        ImmutableArray<KernelLoadStatus>.Empty;
}
