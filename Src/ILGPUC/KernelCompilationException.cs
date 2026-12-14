// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelCompilationException.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR;
using System;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace ILGPUC;

/// <summary>
/// The exception that is thrown when kernel code uses a construct that ILGPUC
/// rejects with a diagnostic, such as an unsupported use of a delegate. Unlike
/// other code generation errors, it is reported right away instead of turning
/// the failing method into an external declaration, except for static fields
/// that kernels cannot load and errors marked as <see cref="IsDeferred"/>, which
/// are reported only if a call to the failing method survives optimization.
/// ilgpuc builds report it in the canonical
/// <c>file(line,column): error ID: message</c> form.
/// </summary>
[SuppressMessage(
    "Design",
    "CA1032:Implement standard exception constructors",
    Justification = "Every error requires a diagnostic identifier and a location")]
sealed class KernelCompilationException : Exception
{
    /// <summary>
    /// Initializes a new kernel compilation exception.
    /// </summary>
    /// <param name="id">The diagnostic identifier (e.g. <c>ILGPU1201</c>).</param>
    /// <param name="message">The message that describes the error.</param>
    /// <param name="location">The source location of the error.</param>
    public KernelCompilationException(string id, string message, Location location)
        : base(message)
    {
        Id = id;
        Location = location;
    }

    /// <summary>
    /// Returns the diagnostic identifier (e.g. <c>ILGPU1201</c>).
    /// </summary>
    public string Id { get; }

    /// <summary>
    /// Returns the source location of the error, which is unknown if no
    /// debug information is available.
    /// </summary>
    public Location Location { get; }

    /// <summary>
    /// Returns true if this error is reported like other code generation errors
    /// when a helper method fails with it: the method is turned into an external
    /// declaration, and the error is reported only if a call to it survives
    /// optimization.
    /// </summary>
    public bool IsDeferred { get; init; }

    /// <summary>
    /// Returns the collective and its operation method if this error rejects the
    /// operation of a group or warp collective, or null otherwise. ilgpuc builds
    /// use it to report an unsupported operation that a call of an ILGPU algorithm
    /// passes at the user's argument.
    /// </summary>
    public CollectiveOperation? UnsupportedOperation { get; init; }

    /// <summary>
    /// Returns the identifier, the message and the location of this error.
    /// </summary>
    public override string ToString() =>
        $"{Id}: {Location.FormatErrorMessage(Message)}";
}

/// <summary>
/// A collective whose operation is not supported, and its operation method.
/// </summary>
/// <param name="Collective">
/// The name of the collective, such as <c>Group.Reduce</c>.
/// </param>
/// <param name="Operation">
/// The method of the operation, or null if it is not known.
/// </param>
sealed record CollectiveOperation(string Collective, MethodBase? Operation);
