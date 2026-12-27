// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2024-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: PlatformSupport.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using System;
using System.Runtime.CompilerServices;

namespace ILGPUC.Util;

/// <summary>
/// Represents general platform support methods.
/// </summary>
static class PlatformSupport
{
    /// <summary>
    /// Returns false to indicate that this system is not supported.
    /// </summary>
    public static bool X86 => false;

    /// <summary>
    /// Returns false to indicate that this system is not supported.
    /// </summary>
    public static bool X64 => false;

    /// <summary>
    /// Returns false to indicate that this system is not supported.
    /// </summary>
    public static bool Arm32 => false;

    /// <summary>
    /// Returns false to indicate that this system is not supported.
    /// </summary>
    public static bool Arm64 => false;

    /// <summary>
    /// Returns false to indicate that this system is not supported.
    /// </summary>
    public static bool Wasm => false;

    /// <summary>
    /// Helpers to map <see cref="System.BitConverter"/> methods to internal methods.
    /// </summary>
    internal static class BitConverter
    {
        /// <summary>
        /// Converts doubles to longs.
        /// </summary>
        public static long DoubleToInt64Bits(double value) =>
            (long)Interop.FloatAsInt(value);

        /// <summary>
        /// Converts longs to doubles.
        /// </summary>
        public static double Int64BitsToDouble(long value) =>
            Interop.IntAsFloat((ulong)value);

        /// <summary>
        /// Converts floats to integers.
        /// </summary>
        public static int SingleToInt32Bits(float value) =>
            (int)Interop.FloatAsInt(value);

        /// <summary>
        /// Converts integers to floats.
        /// </summary>
        public static float Int32BitsToSingle(int value) =>
            Interop.IntAsFloat((uint)value);
    }

    /// <summary>
    /// Helpers to map <see cref="System.Threading.Interlocked"/> methods to internal
    /// methods.
    /// </summary>
    internal static class Interlocked
    {
        /// <summary>
        /// Compares two values for equality and, if equal, substitutes a new
        /// value. Uses the Common Language Runtime ordering of
        /// (<paramref name="location" />, <paramref name="value" />,
        /// <paramref name="comparand" />).
        /// </summary>
        public static int CompareExchange(ref int location, int value, int comparand) =>
            Atomic.CompareExchange(ref location, comparand, value);

        /// <summary>
        /// Compares two values for equality and, if equal, substitutes a new
        /// value. Uses the Common Language Runtime ordering of
        /// (<paramref name="location" />, <paramref name="value" />,
        /// <paramref name="comparand" />).
        /// </summary>
        public static long CompareExchange(
            ref long location, long value, long comparand) =>
            Atomic.CompareExchange(ref location, comparand, value);

        /// <summary>
        /// Compares two values for equality and, if equal, substitutes a new
        /// value. Uses the Common Language Runtime ordering of
        /// (<paramref name="location" />, <paramref name="value" />,
        /// <paramref name="comparand" />).
        /// </summary>
        public static uint CompareExchange(
            ref uint location, uint value, uint comparand) =>
            Atomic.CompareExchange(ref location, comparand, value);

        /// <summary>
        /// Compares two values for equality and, if equal, substitutes a new
        /// value. Uses the Common Language Runtime ordering of
        /// (<paramref name="location" />, <paramref name="value" />,
        /// <paramref name="comparand" />).
        /// </summary>
        public static ulong CompareExchange(
            ref ulong location, ulong value, ulong comparand) =>
            Atomic.CompareExchange(ref location, comparand, value);

        /// <summary>
        /// Compares two values for equality and, if equal, substitutes a new
        /// value. Uses the Common Language Runtime ordering of
        /// (<paramref name="location" />, <paramref name="value" />,
        /// <paramref name="comparand" />).
        /// </summary>
        public static float CompareExchange(
            ref float location, float value, float comparand) =>
            Atomic.CompareExchange(ref location, comparand, value);

        /// <summary>
        /// Compares two values for equality and, if equal, substitutes a new
        /// value. Uses the Common Language Runtime ordering of
        /// (<paramref name="location" />, <paramref name="value" />,
        /// <paramref name="comparand" />).
        /// </summary>
        public static double CompareExchange(
            ref double location, double value, double comparand) =>
            Atomic.CompareExchange(ref location, comparand, value);

        // Atomic.Add yields the pre-operation value; the +/- delta below
        // restores the post-operation value these shims promise, matching
        // the System.Threading.Interlocked contract.

        /// <summary>
        /// Atomically decrements values.
        /// </summary>
        public static int Decrement(ref int value) =>
            Atomic.Add(ref value, -1) - 1;

        /// <summary>
        /// Atomically decrements values.
        /// </summary>
        public static long Decrement(ref long value) =>
            Atomic.Add(ref value, -1) - 1;

        /// <summary>
        /// Atomically decrements values.
        /// </summary>
        public static uint Decrement(ref uint value) =>
            (uint)(Atomic.Add(ref Unsafe.As<uint, int>(ref value), -1) - 1);

        /// <summary>
        /// Atomically decrements values.
        /// </summary>
        public static ulong Decrement(ref ulong value) =>
            (ulong)(Atomic.Add(ref Unsafe.As<ulong, long>(ref value), -1) - 1);

        /// <summary>
        /// Atomically increments values.
        /// </summary>
        public static int Increment(ref int value) =>
            Atomic.Add(ref value, 1) + 1;

        /// <summary>
        /// Atomically increments values.
        /// </summary>
        public static long Increment(ref long value) =>
            Atomic.Add(ref value, 1) + 1;

        /// <summary>
        /// Atomically increments values.
        /// </summary>
        public static uint Increment(ref uint value) =>
            (uint)(Atomic.Add(ref Unsafe.As<uint, int>(ref value), 1) + 1);

        /// <summary>
        /// Atomically increments values.
        /// </summary>
        public static ulong Increment(ref ulong value) =>
            (ulong)(Atomic.Add(ref Unsafe.As<ulong, long>(ref value), 1) + 1);

        /// <summary>
        /// Atomically adds values.
        /// </summary>
        public static int Add(ref int location, int value) =>
            Atomic.Add(ref location, value) + value;

        /// <summary>
        /// Atomically adds values.
        /// </summary>
        public static long Add(ref long location, long value) =>
            Atomic.Add(ref location, value) + value;

        /// <summary>
        /// Atomically adds values.
        /// </summary>
        public static uint Add(ref uint location, uint value)
        {
            int delta = Unsafe.As<uint, int>(ref value);
            return (uint)(Atomic.Add(ref Unsafe.As<uint, int>(ref location),
                                     delta) + delta);
        }

        /// <summary>
        /// Atomically adds values.
        /// </summary>
        public static ulong Add(ref ulong location, ulong value)
        {
            long delta = Unsafe.As<ulong, long>(ref value);
            return (ulong)(Atomic.Add(ref Unsafe.As<ulong, long>(ref location),
                                      delta) + delta);
        }

        // Atomic.And/Or yield the PRE-operation value, which is precisely what
        // System.Threading.Interlocked.And/Or promise to return ("the original
        // value in location1"). Unlike Add/Increment/Decrement above — whose
        // CLR contracts demand the NEW value and so compensate here — these two
        // families hand the atomic result straight back. Recomposing with the
        // mask would invert the contract and silently discard the original.

        /// <summary>
        /// Atomically ands values, returning the original value.
        /// </summary>
        public static int And(ref int location, int value) =>
            Atomic.And(ref location, value);

        /// <summary>
        /// Atomically ands values, returning the original value.
        /// </summary>
        public static long And(ref long location, long value) =>
            Atomic.And(ref location, value);

        /// <summary>
        /// Atomically ands values, returning the original value.
        /// </summary>
        public static uint And(ref uint location, uint value)
        {
            int mask = Unsafe.As<uint, int>(ref value);
            return (uint)Atomic.And(ref Unsafe.As<uint, int>(ref location), mask);
        }

        /// <summary>
        /// Atomically ands values, returning the original value.
        /// </summary>
        public static ulong And(ref ulong location, ulong value)
        {
            long mask = Unsafe.As<ulong, long>(ref value);
            return (ulong)Atomic.And(ref Unsafe.As<ulong, long>(ref location), mask);
        }

        /// <summary>
        /// Atomically ors values, returning the original value.
        /// </summary>
        public static int Or(ref int location, int value) =>
            Atomic.Or(ref location, value);

        /// <summary>
        /// Atomically ors values, returning the original value.
        /// </summary>
        public static long Or(ref long location, long value) =>
            Atomic.Or(ref location, value);

        /// <summary>
        /// Atomically ors values, returning the original value.
        /// </summary>
        public static uint Or(ref uint location, uint value)
        {
            int mask = Unsafe.As<uint, int>(ref value);
            return (uint)Atomic.Or(ref Unsafe.As<uint, int>(ref location), mask);
        }

        /// <summary>
        /// Atomically ors values, returning the original value.
        /// </summary>
        public static ulong Or(ref ulong location, ulong value)
        {
            long mask = Unsafe.As<ulong, long>(ref value);
            return (ulong)Atomic.Or(ref Unsafe.As<ulong, long>(ref location), mask);
        }
    }
}
