// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ClassTypeException.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Resources;
using System;
using System.Diagnostics.CodeAnalysis;

namespace ILGPUC.IR;

/// <summary>
/// The exception that is thrown when kernel code uses a class type that kernels
/// cannot represent, such as the type of a parameter, a local variable or a
/// field. Kernels support no objects other than closures, delegates and
/// instances of sealed classes.
/// </summary>
/// <param name="type">The unsupported class type.</param>
[SuppressMessage(
    "Design",
    "CA1032:Implement standard exception constructors",
    Justification = "Every error refers to a type")]
sealed class ClassTypeException(Type type)
    : NotSupportedException(string.Format(ErrorMessages.NotSupportedClassType, type))
{
    /// <summary>
    /// Returns the unsupported class type.
    /// </summary>
    public Type Type { get; } = type;
}
