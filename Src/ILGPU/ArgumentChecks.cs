// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ArgumentChecks.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Resources;
using System;
using System.Runtime.CompilerServices;

namespace ILGPU;

/// <summary>
/// Argument checks of view and stride members that can be called on the host and in
/// kernels. On the host, a failed check throws an
/// <see cref="ArgumentOutOfRangeException"/>. The kernel compiler remaps every
/// check to <see cref="System.Diagnostics.Trace.Assert(bool, string)"/>, so kernels
/// keep the debug assertions with the given messages.
/// </summary>
/// <remarks>
/// Each check has the signature of the assertion it replaces, which keeps the kernel
/// IR of its callers unchanged, and names the argument it checks.
/// </remarks>
internal static class ArgumentChecks
{
    /// <summary>
    /// Creates the exception for an argument that is out of range.
    /// </summary>
    /// <param name="paramName">The name of the argument.</param>
    /// <param name="message">The message.</param>
    /// <returns>The exception to throw.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ArgumentOutOfRangeException OutOfRange(
        string paramName,
        string message) =>
        new(paramName, message);

    /// <summary>
    /// Creates the exception for an argument that is out of range.
    /// </summary>
    /// <param name="paramName">The name of the argument.</param>
    /// <param name="actualValue">The value of the argument.</param>
    /// <param name="message">The message.</param>
    /// <returns>The exception to throw.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static ArgumentOutOfRangeException OutOfRange(
        string paramName,
        long actualValue,
        string message) =>
        new(paramName, actualValue, message);

    /// <summary>
    /// Checks the index of a sub view of a multidimensional view.
    /// </summary>
    /// <param name="condition">True, if the index is in range.</param>
    /// <param name="message">The message of the assertion in kernels.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="condition"/> is false (parameter <c>index</c>).
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SubViewInRange(bool condition, string message)
    {
        if (!condition)
            throw OutOfRange("index", RuntimeErrorMessages.SubViewOutOfRange);
    }

    /// <summary>
    /// Checks the extent of a sub view of a multidimensional view.
    /// </summary>
    /// <param name="condition">True, if the extent is in range.</param>
    /// <param name="message">The message of the assertion in kernels.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="condition"/> is false (parameter <c>extent</c>).
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SubViewExtentInRange(bool condition, string message)
    {
        if (!condition)
            throw OutOfRange("extent", RuntimeErrorMessages.SubViewOutOfRange);
    }

    /// <summary>
    /// Checks that the extent of a view conversion fits into the source view.
    /// </summary>
    /// <param name="condition">True, if the extent fits into the view.</param>
    /// <param name="message">The message of the assertion in kernels.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="condition"/> is false (parameter <c>extent</c>).
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ExtentInRange(bool condition, string message)
    {
        if (!condition)
            throw OutOfRange("extent", RuntimeErrorMessages.ViewExtentOutOfRange);
    }

    /// <summary>
    /// Checks that the X stride is at least 1.
    /// </summary>
    /// <param name="condition">True, if the stride is at least 1.</param>
    /// <param name="message">The message of the assertion in kernels.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="condition"/> is false (parameter <c>xStride</c>).
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void XStrideInRange(bool condition, string message)
    {
        if (!condition)
            throw OutOfRange("xStride", RuntimeErrorMessages.StrideOutOfRange);
    }

    /// <summary>
    /// Checks that the Y stride is at least 1.
    /// </summary>
    /// <param name="condition">True, if the stride is at least 1.</param>
    /// <param name="message">The message of the assertion in kernels.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="condition"/> is false (parameter <c>yStride</c>).
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void YStrideInRange(bool condition, string message)
    {
        if (!condition)
            throw OutOfRange("yStride", RuntimeErrorMessages.StrideOutOfRange);
    }

    /// <summary>
    /// Checks that the Z stride is at least 1.
    /// </summary>
    /// <param name="condition">True, if the stride is at least 1.</param>
    /// <param name="message">The message of the assertion in kernels.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="condition"/> is false (parameter <c>zStride</c>).
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ZStrideInRange(bool condition, string message)
    {
        if (!condition)
            throw OutOfRange("zStride", RuntimeErrorMessages.StrideOutOfRange);
    }

    /// <summary>
    /// Checks that the X stride is not less than the Y stride.
    /// </summary>
    /// <param name="condition">True, if the X stride is not less.</param>
    /// <param name="message">The message of the assertion in kernels.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="condition"/> is false (parameter <c>xStride</c>).
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void XStrideNotBelowYStride(bool condition, string message)
    {
        if (!condition)
            throw OutOfRange("xStride", RuntimeErrorMessages.StrideBelowYStride);
    }

    /// <summary>
    /// Checks that the Z stride is not less than the Y stride.
    /// </summary>
    /// <param name="condition">True, if the Z stride is not less.</param>
    /// <param name="message">The message of the assertion in kernels.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="condition"/> is false (parameter <c>zStride</c>).
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ZStrideNotBelowYStride(bool condition, string message)
    {
        if (!condition)
            throw OutOfRange("zStride", RuntimeErrorMessages.StrideBelowYStride);
    }

    /// <summary>
    /// Checks that a stride of a general stride is not negative.
    /// </summary>
    /// <param name="condition">True, if the stride is not negative.</param>
    /// <param name="message">The message of the assertion in kernels.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="condition"/> is false (parameter <c>stride</c>).
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StrideNotNegative(bool condition, string message)
    {
        if (!condition)
            throw OutOfRange("stride", RuntimeErrorMessages.ArgumentNegative);
    }

    /// <summary>
    /// Checks that the stride of a view is compatible with a dense stride.
    /// </summary>
    /// <param name="condition">True, if the stride is compatible.</param>
    /// <param name="message">The message of the assertion in kernels.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="condition"/> is false (parameter <c>stride</c>).
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void DenseStrideCompatible(bool condition, string message)
    {
        if (!condition)
            throw OutOfRange("stride", RuntimeErrorMessages.IncompatibleDenseStride);
    }
}
