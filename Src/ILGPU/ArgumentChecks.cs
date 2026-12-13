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
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace ILGPU;

/// <summary>
/// Argument checks of view, stride and random number generator members that can be
/// called on the host and in kernels. On the host, a failed check throws an
/// <see cref="ArgumentOutOfRangeException"/>, or an
/// <see cref="IndexOutOfRangeException"/> for an element index. The kernel compiler
/// remaps every check to <see cref="System.Diagnostics.Trace.Assert(bool, string)"/>,
/// so kernels keep the debug assertions with the given messages.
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
    /// Creates the exception for an element index of a view that is out of range.
    /// </summary>
    /// <param name="index">The element index.</param>
    /// <param name="length">The length of the view.</param>
    /// <returns>The exception to throw.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [SuppressMessage(
        "Usage",
        "CA2201:Do not raise reserved exception types",
        Justification = "Host indexers throw the exception that arrays throw")]
    internal static IndexOutOfRangeException IndexOutOfRange(long index, long length) =>
        new(string.Format(
            CultureInfo.CurrentCulture,
            RuntimeErrorMessages.ViewIndexOutOfRange,
            index,
            length));

    /// <summary>
    /// Creates the exception for a dimension of an element index of a view that is
    /// out of range.
    /// </summary>
    /// <param name="dimension">The name of the dimension.</param>
    /// <returns>The exception to throw.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [SuppressMessage(
        "Usage",
        "CA2201:Do not raise reserved exception types",
        Justification = "Host indexers throw the exception that arrays throw")]
    private static IndexOutOfRangeException IndexOutOfRange(string dimension) =>
        new(string.Format(
            CultureInfo.CurrentCulture,
            RuntimeErrorMessages.ViewDimensionIndexOutOfRange,
            dimension));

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

    /// <summary>
    /// Checks the X dimension of an element index of a multidimensional view.
    /// </summary>
    /// <param name="condition">True, if the X index is in range.</param>
    /// <param name="message">The message of the assertion in kernels.</param>
    /// <exception cref="IndexOutOfRangeException">
    /// Thrown if <paramref name="condition"/> is false.
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void XIndexInRange(bool condition, string message)
    {
        if (!condition)
            throw IndexOutOfRange("X");
    }

    /// <summary>
    /// Checks the Y dimension of an element index of a multidimensional view.
    /// </summary>
    /// <param name="condition">True, if the Y index is in range.</param>
    /// <param name="message">The message of the assertion in kernels.</param>
    /// <exception cref="IndexOutOfRangeException">
    /// Thrown if <paramref name="condition"/> is false.
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void YIndexInRange(bool condition, string message)
    {
        if (!condition)
            throw IndexOutOfRange("Y");
    }

    /// <summary>
    /// Checks the Z dimension of an element index of a multidimensional view.
    /// </summary>
    /// <param name="condition">True, if the Z index is in range.</param>
    /// <param name="message">The message of the assertion in kernels.</param>
    /// <exception cref="IndexOutOfRangeException">
    /// Thrown if <paramref name="condition"/> is false.
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ZIndexInRange(bool condition, string message)
    {
        if (!condition)
            throw IndexOutOfRange("Z");
    }

    /// <summary>
    /// Checks the element index of a single vector view.
    /// </summary>
    /// <param name="condition">True, if the element index is in range.</param>
    /// <param name="message">The message of the assertion in kernels.</param>
    /// <exception cref="IndexOutOfRangeException">
    /// Thrown if <paramref name="condition"/> is false.
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void VectorElementIndexInRange(bool condition, string message)
    {
        if (!condition)
            throw VectorElementIndexOutOfRange();
    }

    /// <summary>
    /// Creates the exception for an element index of a vector that is out of range.
    /// </summary>
    /// <returns>The exception to throw.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [SuppressMessage(
        "Usage",
        "CA2201:Do not raise reserved exception types",
        Justification = "Host indexers throw the exception that arrays throw")]
    private static IndexOutOfRangeException VectorElementIndexOutOfRange() =>
        new(RuntimeErrorMessages.VectorElementIndexOutOfRange);

    /// <summary>
    /// Checks the alignment in bytes of a view alignment.
    /// </summary>
    /// <param name="condition">True, if the alignment is valid.</param>
    /// <param name="message">The message of the assertion in kernels.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="condition"/> is false (parameter
    /// <c>alignmentInBytes</c>).
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void AlignmentInRange(bool condition, string message)
    {
        if (!condition)
        {
            throw OutOfRange(
                "alignmentInBytes",
                RuntimeErrorMessages.InvalidAlignmentInBytes);
        }
    }

    /// <summary>
    /// Checks that the state of a random number generator is not zero.
    /// </summary>
    /// <param name="condition">True, if the state is not zero.</param>
    /// <param name="message">The message of the assertion in kernels.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="condition"/> is false (parameter <c>state</c>).
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StateNotZero(bool condition, string message)
    {
        if (!condition)
            throw OutOfRange("state", RuntimeErrorMessages.RandomStateZero);
    }

    /// <summary>
    /// Checks that the states of a random number generator are not all zero.
    /// </summary>
    /// <param name="condition">True, if a state is not zero.</param>
    /// <param name="message">The message of the assertion in kernels.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="condition"/> is false (parameter <c>state0</c>).
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StatesNotZero(bool condition, string message)
    {
        if (!condition)
            throw OutOfRange("state0", RuntimeErrorMessages.RandomStateZero);
    }

    /// <summary>
    /// Checks the shift amount of a period shift of a random number generator.
    /// </summary>
    /// <param name="condition">True, if the shift is in range.</param>
    /// <param name="message">The message of the assertion in kernels.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="condition"/> is false (parameter <c>shift</c>).
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ShiftInRange(bool condition, string message)
    {
        if (!condition)
            throw OutOfRange("shift", RuntimeErrorMessages.RandomShiftOutOfRange);
    }
}
