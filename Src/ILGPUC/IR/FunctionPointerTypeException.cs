// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FunctionPointerTypeException.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Diagnostics.CodeAnalysis;

namespace ILGPUC.IR;

/// <summary>
/// The exception that is thrown when kernel code uses a function pointer type,
/// such as the type of a field, of a pointer element or of an array element.
/// Function pointers have no representation in kernels.
/// </summary>
/// <param name="fieldPath">
/// The path of fields through which the type being created holds the function
/// pointer, such as <c>S.Inner.F</c> (if any).
/// </param>
[SuppressMessage(
    "Design",
    "CA1032:Implement standard exception constructors",
    Justification = "Every error refers to an optional field path")]
sealed class FunctionPointerTypeException(string? fieldPath)
    : NotSupportedException
{
    /// <summary>
    /// Returns the path of fields holding the function pointer (if any).
    /// </summary>
    public string? FieldPath { get; } = fieldPath;
}
