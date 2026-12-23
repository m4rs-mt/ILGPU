// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2017-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Atomic.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Intrinsic;
using System;
using System.Runtime.CompilerServices;

namespace ILGPU;

/// <summary>
/// Represents an atomic fusion operation.
/// </summary>
/// <param name="current">The old value.</param>
/// <param name="value">The value to apply.</param>
/// <returns>The new value.</returns>
public delegate T MakeAtomicOperation<T>(T current, T value);

/// <summary>
/// Represents an atomic compare-exchange operation.
/// </summary>
/// <param name="target">The target location.</param>
/// <param name="compare">The expected comparison value.</param>
/// <param name="value">The target value.</param>
/// <returns>The old value.</returns>
public delegate T CompareExchangeOperation<T>(ref T target, T compare, T value);

/// <summary>
/// Contains atomic functions that are supported on devices.
/// </summary>
/// <remarks>
/// <para>
/// In kernels, <see cref="System.Threading.Interlocked"/>.CompareExchange and
/// <see cref="System.Threading.Interlocked"/>.Exchange of <see cref="byte"/>,
/// <see cref="sbyte"/>, <see cref="short"/> and <see cref="ushort"/> values are
/// emulated on all accelerators, because they have no native 8-bit or 16-bit
/// atomics: each call runs a loop of 32-bit compare-exchanges on the 4-byte aligned
/// word that contains the location.
/// </para>
/// <para>
/// The other bytes of this word lie up to 3 bytes before or after an 8-bit location
/// and up to 2 bytes before or after a 16-bit location. These bytes can lie outside
/// the view passed to the kernel, for example in the rest of the buffer around a
/// sub-view, or up to 3 bytes past the end of a buffer whose length in bytes is not
/// a multiple of 4. Buffers allocated by ILGPU are at least 4-byte aligned, so the
/// word never reaches before the start of such a buffer and past its end only into
/// its padding. Shared and local (thread-private) memory arrays of these types have
/// no such alignment guarantee: the word can contain bytes of neighboring
/// allocations or of memory just outside the shared or local memory window, which
/// are read and written back unchanged. For memory that ILGPU did not allocate, the
/// whole word must be accessible. Memory checkers that track the exact length of
/// an allocation may report these accesses.
/// </para>
/// <para>
/// The other bytes of the word are read, and a successful compare-exchange writes
/// them back unchanged in the same atomic 32-bit operation. Concurrent writes of
/// other threads to these bytes, atomic or not, are therefore never lost: they make
/// the compare-exchange fail, and the loop retries. They can make the loop retry
/// often, however. A 16-bit location must be 2-byte aligned, as .NET requires;
/// otherwise the result is undefined.
/// </para>
/// </remarks>
public static partial class Atomic
{
    #region Add

    /// <summary>
    /// Atomically adds the given value and the value at the target location
    /// and returns the old value.
    /// </summary>
    /// <param name="target">the target location.</param>
    /// <param name="value">The value to add.</param>
    /// <returns>The old value that was stored at the target location.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [AtomicIntrinsic]
    public static Index1D Add(ref Index1D target, Index1D value) =>
        Add(ref Unsafe.As<Index1D, int>(ref target), value);

    #endregion

    #region Exchange

    /// <summary>
    /// Represents an atomic exchange operation.
    /// </summary>
    /// <param name="target">The target location.</param>
    /// <param name="value">The target value.</param>
    /// <returns>The old value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [AtomicIntrinsic]
    public static uint Exchange(ref uint target, uint value) =>
        (uint)Exchange(ref Unsafe.As<uint, int>(ref target), (int)value);

    /// <summary>
    /// Represents an atomic exchange operation.
    /// </summary>
    /// <param name="target">The target location.</param>
    /// <param name="value">The target value.</param>
    /// <returns>The old value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [AtomicIntrinsic]
    public static ulong Exchange(ref ulong target, ulong value) =>
        (ulong)Exchange(ref Unsafe.As<ulong, long>(ref target), (long)value);

    /// <summary>
    /// Represents an atomic exchange operation.
    /// </summary>
    /// <param name="target">The target location.</param>
    /// <param name="value">The target value.</param>
    /// <returns>The old value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [AtomicIntrinsic]
    public static float Exchange(ref float target, float value)
    {
        var result = Exchange(
            ref Unsafe.As<float, uint>(ref target),
            Interop.FloatAsInt(value));
        return Interop.IntAsFloat(result);
    }

    /// <summary>
    /// Represents an atomic exchange operation.
    /// </summary>
    /// <param name="target">The target location.</param>
    /// <param name="value">The target value.</param>
    /// <returns>The old value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [AtomicIntrinsic]
    public static double Exchange(ref double target, double value)
    {
        var result = Exchange(
            ref Unsafe.As<double, ulong>(ref target),
            Interop.FloatAsInt(value));
        return Interop.IntAsFloat(result);
    }

    /// <summary>
    /// Represents an atomic exchange operation.
    /// </summary>
    /// <param name="target">the target location.</param>
    /// <param name="value">The value to add.</param>
    /// <returns>The old value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [AtomicIntrinsic]
    public static Index1D Exchange(ref Index1D target, Index1D value) =>
        Exchange(ref Unsafe.As<Index1D, int>(ref target), value);

    #endregion

    #region Compare & Exchange

    /// <summary>
    /// Represents an atomic compare-exchange operation.
    /// </summary>
    /// <param name="target">The target location.</param>
    /// <param name="compare">The expected comparison value.</param>
    /// <param name="value">The target value.</param>
    /// <returns>The old value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [AtomicIntrinsic]
    public static uint CompareExchange(
        ref uint target,
        uint compare,
        uint value) =>
        (uint)CompareExchange(
            ref Unsafe.As<uint, int>(ref target),
            (int)compare,
            (int)value);

    /// <summary>
    /// Represents an atomic compare-exchange operation.
    /// </summary>
    /// <param name="target">The target location.</param>
    /// <param name="compare">The expected comparison value.</param>
    /// <param name="value">The target value.</param>
    /// <returns>The old value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [AtomicIntrinsic]
    public static ulong CompareExchange(
        ref ulong target,
        ulong compare,
        ulong value) =>
        (ulong)CompareExchange(
            ref Unsafe.As<ulong, long>(ref target),
            (long)compare,
            (long)value);

    /// <summary>
    /// Represents an atomic compare-exchange operation.
    /// </summary>
    /// <param name="target">The target location.</param>
    /// <param name="compare">The expected comparison value.</param>
    /// <param name="value">The target value.</param>
    /// <returns>The old value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [AtomicIntrinsic]
    public static float CompareExchange(
        ref float target,
        float compare,
        float value)
    {
        var result = CompareExchange(
            ref Unsafe.As<float, uint>(ref target),
            Interop.FloatAsInt(compare),
            Interop.FloatAsInt(value));
        return Interop.IntAsFloat(result);
    }

    /// <summary>
    /// Represents an atomic compare-exchange operation.
    /// </summary>
    /// <param name="target">The target location.</param>
    /// <param name="compare">The expected comparison value.</param>
    /// <param name="value">The target value.</param>
    /// <returns>The old value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [AtomicIntrinsic]
    public static double CompareExchange(
        ref double target,
        double compare,
        double value)
    {
        var result = CompareExchange(
            ref Unsafe.As<double, ulong>(ref target),
            Interop.FloatAsInt(compare),
            Interop.FloatAsInt(value));
        return Interop.IntAsFloat(result);
    }

    /// <summary>
    /// Represents an atomic compare-exchange operation.
    /// </summary>
    /// <param name="target">the target location.</param>
    /// <param name="compare">The expected comparison value.</param>
    /// <param name="value">The value to add.</param>
    /// <returns>The old value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [AtomicIntrinsic]
    public static Index1D CompareExchange(
        ref Index1D target,
        Index1D compare,
        Index1D value) =>
        CompareExchange(
            ref Unsafe.As<Index1D, int>(ref target),
            compare,
            value);

    #endregion

    #region Custom

    /// <summary>
    /// Implements a generic pattern to build custom atomic operations.
    /// </summary>
    /// <typeparam name="T">The parameter type of the atomic operation.</typeparam>
    /// <param name="target">The target location.</param>
    /// <param name="value">The target value.</param>
    /// <param name="operation">
    /// The custom atomic operation, which computes the new value from the current
    /// value and <paramref name="value"/>. It may capture variables.
    /// </param>
    /// <param name="compareExchangeOperation">
    /// The compare-exchange operation, which must be <c>Atomic.CompareExchange</c>
    /// (its overload for <typeparamref name="T"/>): a method group of it, or a
    /// lambda, local function or method that only returns
    /// <c>Atomic.CompareExchange(ref target, compare, value)</c> of its parameters in
    /// this order.
    /// </param>
    /// <returns>The old value.</returns>
    /// <remarks>
    /// In kernels, the compare-and-swap loop of the atomic always uses the atomic
    /// compare-exchange of <c>Atomic.CompareExchange</c>, which compares the bits of
    /// floating-point values, and does not call
    /// <paramref name="compareExchangeOperation"/>. Kernel compilation therefore
    /// rejects any other compare-exchange operation, such as one with swapped
    /// arguments, further effects or captured variables, with error ILGPU1200.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T MakeAtomic<T>(
        ref T target,
        T value,
        MakeAtomicOperation<T> operation,
        CompareExchangeOperation<T> compareExchangeOperation)
        where T : unmanaged, IEquatable<T>
    {
        T current = target;
        T expected;

        do
        {
            expected = current;
            var newValue = operation(current, value);
            current = compareExchangeOperation(ref target, expected, newValue);
        }
        while (!expected.Equals(current));

        return current;
    }

    #endregion
}
