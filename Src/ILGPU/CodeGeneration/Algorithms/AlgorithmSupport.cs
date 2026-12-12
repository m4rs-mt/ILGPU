// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AlgorithmSupport.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Resources;
using ILGPU.Runtime;
using System;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

// Every public type added for the algorithms lives in this hidden namespace, which no
// user code imports, so none of them can make the name of a user type ambiguous
namespace ILGPU.CodeGeneration.Algorithms;

/// <summary>
/// Checks and helpers for the algorithm code that ILGPUC compiles into user
/// assemblies, with ILGPU's localized messages. None of them chooses a group size.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class AlgorithmSupport
{
    /// <summary>
    /// Throws the exception of a call of an ILGPU algorithm that ILGPUC did not
    /// compile. It is the first statement of every public algorithm method, so such a
    /// call throws before it allocates memory or launches a kernel.
    /// </summary>
    /// <param name="algorithm">The name of the algorithm (Class.Method).</param>
    /// <exception cref="KernelNotCompiledException">Always.</exception>
    [DoesNotReturn]
    public static void ThrowNotCompiled(string algorithm) =>
        throw new KernelNotCompiledException(
            algorithm,
            string.Format(
                CultureInfo.CurrentCulture,
                RuntimeErrorMessages.KernelNotCompiledAlgorithm,
                algorithm));

    /// <summary>
    /// Throws if the given view length is less than 1.
    /// </summary>
    /// <param name="length">The length of the view.</param>
    /// <param name="paramName">The name of the parameter of the view.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="length"/> is less than 1.
    /// </exception>
    public static void ThrowIfEmpty(long length, string paramName)
    {
        if (length < 1)
        {
            throw new ArgumentOutOfRangeException(
                paramName,
                length,
                RuntimeErrorMessages.AlgorithmEmptyView);
        }
    }

    /// <summary>
    /// Throws if a target view is longer than the source view it is computed from.
    /// </summary>
    /// <param name="sourceLength">The length of the source view.</param>
    /// <param name="targetLength">The length of the target view.</param>
    /// <param name="targetParamName">The name of the parameter of the target.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="targetLength"/> exceeds <paramref name="sourceLength"/>.
    /// </exception>
    public static void ThrowIfTargetLonger(
        long sourceLength,
        long targetLength,
        string targetParamName)
    {
        if (targetLength > sourceLength)
        {
            throw new ArgumentOutOfRangeException(
                targetParamName,
                targetLength,
                string.Format(
                    CultureInfo.CurrentCulture,
                    RuntimeErrorMessages.AlgorithmTargetLongerThanSource,
                    sourceLength,
                    targetLength));
        }
    }

    /// <summary>
    /// Throws if a view is longer than an algorithm supports.
    /// </summary>
    /// <param name="length">The length of the view.</param>
    /// <param name="maxLength">The maximum length the algorithm supports.</param>
    /// <param name="algorithm">The name of the algorithm.</param>
    /// <param name="paramName">The name of the parameter of the view.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="length"/> exceeds <paramref name="maxLength"/>.
    /// </exception>
    public static void ThrowIfLongerThan(
        long length,
        long maxLength,
        string algorithm,
        string paramName)
    {
        if (length > maxLength)
        {
            throw new ArgumentOutOfRangeException(
                paramName,
                length,
                string.Format(
                    CultureInfo.CurrentCulture,
                    RuntimeErrorMessages.AlgorithmLengthTooLarge,
                    length,
                    maxLength,
                    algorithm));
        }
    }

    /// <summary>
    /// Throws if a view does not have the expected length.
    /// </summary>
    /// <param name="expected">The expected length.</param>
    /// <param name="actual">The length of the view.</param>
    /// <param name="paramName">The name of the parameter of the view.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="actual"/> differs from <paramref name="expected"/>.
    /// </exception>
    public static void ThrowIfLengthsDiffer(long expected, long actual, string paramName)
    {
        if (expected != actual)
        {
            throw new ArgumentOutOfRangeException(
                paramName,
                actual,
                string.Format(
                    CultureInfo.CurrentCulture,
                    RuntimeErrorMessages.AlgorithmLengthsDiffer,
                    expected,
                    actual));
        }
    }

    /// <summary>
    /// Throws the exception of a radix sort operation whose number of bits the radix
    /// sort does not support.
    /// </summary>
    /// <exception cref="NotSupportedException">Always.</exception>
    [DoesNotReturn]
    public static void ThrowRadixSortBitsNotSupported() =>
        throw new NotSupportedException(
            RuntimeErrorMessages.NotSupportedNumberOfRadixSortBits);

    /// <summary>
    /// Returns the group count of algorithms that launch with
    /// <see cref="KernelConfig.ForGroups(long)"/>:
    /// min(ceil(n / WarpSize), NumMultiprocessors * max(1,
    /// MaxNumThreadsPerMultiprocessor / WarpSize)), at least 1. It depends only on
    /// device constants and the length, so planners compute the same value as the
    /// run.
    /// </summary>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="numElements">The number of elements to process.</param>
    /// <returns>The number of groups to launch.</returns>
    /// <exception cref="InvalidOperationException">
    /// The stream has no accelerator.
    /// </exception>
    public static int GetDefaultNumGroups(AcceleratorStream stream, long numElements)
    {
        var accelerator = GetAccelerator(stream);
        int warpSize = Math.Max(accelerator.WarpSize, 1);
        long maxGroups =
            (long)Math.Max(accelerator.NumMultiprocessors, 1) *
            Math.Max(1, accelerator.MaxNumThreadsPerMultiprocessor / warpSize);
        return GetNumGroups(numElements, warpSize, maxGroups);
    }

    /// <summary>
    /// Returns a group count whose groups can all be resident at once:
    /// min(ceil(n / WarpSize), NumMultiprocessors), at least 1 (for algorithms whose
    /// groups wait for each other).
    /// </summary>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="numElements">The number of elements to process.</param>
    /// <returns>The number of groups to launch.</returns>
    /// <exception cref="InvalidOperationException">
    /// The stream has no accelerator.
    /// </exception>
    public static int GetCoResidentNumGroups(AcceleratorStream stream, long numElements)
    {
        var accelerator = GetAccelerator(stream);
        return GetNumGroups(
            numElements,
            Math.Max(accelerator.WarpSize, 1),
            Math.Max(accelerator.NumMultiprocessors, 1));
    }

    /// <summary>
    /// Returns min(ceil(n / warpSize), maxGroups), at least 1.
    /// </summary>
    private static int GetNumGroups(long numElements, int warpSize, long maxGroups)
    {
        long groups = numElements < 1 ? 1 : (numElements - 1) / warpSize + 1;
        return (int)Math.Clamp(Math.Min(groups, maxGroups), 1L, int.MaxValue);
    }

    /// <summary>
    /// Returns the accelerator of the given stream.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The stream has no accelerator.
    /// </exception>
    private static Accelerator GetAccelerator(AcceleratorStream stream) =>
        (stream ?? throw new ArgumentNullException(nameof(stream))).Accelerator
        ?? throw new InvalidOperationException(
            RuntimeErrorMessages.AlgorithmStreamWithoutAccelerator);
}
