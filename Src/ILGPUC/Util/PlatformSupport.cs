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
using ILGPU.Intrinsic;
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

        /// <summary>
        /// Converts halves to shorts.
        /// </summary>
        public static short HalfToInt16Bits(Half value) =>
            (short)Interop.FloatAsInt(value);

        /// <summary>
        /// Converts halves to unsigned shorts.
        /// </summary>
        public static ushort HalfToUInt16Bits(Half value) =>
            Interop.FloatAsInt(value);

        /// <summary>
        /// Converts shorts to halves.
        /// </summary>
        public static Half Int16BitsToHalf(short value) =>
            Interop.IntAsFloat((ushort)value);

        /// <summary>
        /// Converts unsigned shorts to halves.
        /// </summary>
        public static Half UInt16BitsToHalf(ushort value) =>
            Interop.IntAsFloat(value);
    }

    /// <summary>
    /// Helpers to map <see cref="System.Threading.Interlocked"/> methods to internal
    /// methods.
    /// </summary>
    internal static class Interlocked
    {
        // Interlocked.CompareExchange takes the value before the comparand, while
        // Atomic.CompareExchange takes the comparand first. The frontend implements
        // these methods as the atomic compare-exchange of their parameters. The
        // managed bodies below only document the argument order: they are never
        // compiled for kernels, since the [AtomicIntrinsic] generator replaces every
        // call.

        /// <summary>
        /// Atomically replaces values that equal the comparand.
        /// </summary>
        [AtomicIntrinsic]
        public static int CompareExchange(ref int location, int value, int comparand) =>
            Atomic.CompareExchange(ref location, comparand, value);

        /// <summary>
        /// Atomically replaces values that equal the comparand.
        /// </summary>
        [AtomicIntrinsic]
        public static long CompareExchange(
            ref long location,
            long value,
            long comparand) =>
            Atomic.CompareExchange(ref location, comparand, value);

        /// <summary>
        /// Atomically replaces values that equal the comparand.
        /// </summary>
        [AtomicIntrinsic]
        public static uint CompareExchange(
            ref uint location,
            uint value,
            uint comparand) =>
            Atomic.CompareExchange(ref location, comparand, value);

        /// <summary>
        /// Atomically replaces values that equal the comparand.
        /// </summary>
        [AtomicIntrinsic]
        public static ulong CompareExchange(
            ref ulong location,
            ulong value,
            ulong comparand) =>
            Atomic.CompareExchange(ref location, comparand, value);

        /// <summary>
        /// Atomically replaces values that equal the comparand.
        /// </summary>
        [AtomicIntrinsic]
        public static float CompareExchange(
            ref float location,
            float value,
            float comparand) =>
            Atomic.CompareExchange(ref location, comparand, value);

        /// <summary>
        /// Atomically replaces values that equal the comparand.
        /// </summary>
        [AtomicIntrinsic]
        public static double CompareExchange(
            ref double location,
            double value,
            double comparand) =>
            Atomic.CompareExchange(ref location, comparand, value);

        // Interlocked.CompareExchange and Interlocked.Exchange of 8-bit and 16-bit
        // values have no native atomics on the accelerators. Like LLVM's expansion
        // of part-word atomics, these methods update the aligned 32-bit word that
        // contains the location with 32-bit compare-exchange loops, which keep the
        // other bytes of the word. Words are little-endian on all accelerators, and
        // 16-bit locations are aligned to 2 bytes, so they never span two words.
        // The word can reach up to 3 bytes before or after the location (past the end
        // of a buffer only into its padding, as buffers are 4-byte aligned; shared and
        // local arrays have no such guarantee and can touch neighboring data); a
        // successful compare-exchange writes those bytes back unchanged, and
        // concurrent writes to them make it fail and retry, so they are never lost.
        // The user-facing remarks on ILGPU.Atomic describe this.
        // SubwordCompareExchange and SubwordExchange are intrinsics, whose code
        // generator calls their ...Implementation methods: a plain remapping would
        // not apply to calls that the frontend first reaches during code generation
        // (in assemblies that it does not walk), which would then compile the
        // recursive library methods. The [AtomicIntrinsic] Subword* methods below
        // are therefore only wrappers that forward to the ...Implementation methods
        // (the same generator pattern as for the other [AtomicIntrinsic] helpers):
        // their bodies are never compiled for kernels, the generator in
        // Atomic.xml emits the call of the implementation instead.

        /// <summary>
        /// Returns the aligned 32-bit word that contains the given location and the
        /// position of the location in bits.
        /// </summary>
        private static unsafe ref int GetWord(ref byte location, out int shift)
        {
            int offset = (int)((nuint)Unsafe.AsPointer(ref location) & 3);
            shift = offset * 8;
            return ref Unsafe.As<byte, int>(ref Unsafe.Add(ref location, -offset));
        }

        /// <summary>
        /// Atomically replaces the bits of the field (mask at shift) of the word if
        /// they equal the comparand, and returns the previous bits of the field.
        /// </summary>
        private static int CompareExchangeField(
            ref int word,
            int shift,
            int mask,
            int value,
            int comparand)
        {
            int fieldMask = mask << shift;
            int shiftedValue = (value & mask) << shift;
            int shiftedComparand = (comparand & mask) << shift;
            int rest = word & ~fieldMask;
            while (true)
            {
                int expected = rest | shiftedComparand;
                int seen = Atomic.CompareExchange(
                    ref word,
                    expected,
                    rest | shiftedValue);
                if (seen == expected)
                    return comparand & mask;

                // The field differs from the comparand: the exchange failed
                int seenRest = seen & ~fieldMask;
                if (seenRest == rest)
                    return (int)((uint)seen >> shift) & mask;

                // Only the other bytes of the word changed: try again
                rest = seenRest;
            }
        }

        /// <summary>
        /// Atomically replaces the bits of the field (mask at shift) of the word and
        /// returns the previous bits of the field.
        /// </summary>
        private static int ExchangeField(ref int word, int shift, int mask, int value)
        {
            int fieldMask = mask << shift;
            int shiftedValue = (value & mask) << shift;
            int current = word;
            while (true)
            {
                int seen = Atomic.CompareExchange(
                    ref word,
                    current,
                    (current & ~fieldMask) | shiftedValue);
                if (seen == current)
                    return (int)((uint)current >> shift) & mask;
                current = seen;
            }
        }

        /// <summary>
        /// Atomically replaces values that equal the comparand.
        /// </summary>
        internal static byte SubwordCompareExchangeImplementation(
            ref byte location,
            byte value,
            byte comparand)
        {
            ref int word = ref GetWord(ref location, out int shift);
            return (byte)CompareExchangeField(ref word, shift, 0xFF, value, comparand);
        }

        /// <summary>
        /// Atomically replaces values that equal the comparand.
        /// </summary>
        internal static sbyte SubwordCompareExchangeImplementation(
            ref sbyte location,
            sbyte value,
            sbyte comparand)
        {
            ref int word = ref GetWord(
                ref Unsafe.As<sbyte, byte>(ref location),
                out int shift);
            return (sbyte)CompareExchangeField(ref word, shift, 0xFF, value, comparand);
        }

        /// <summary>
        /// Atomically replaces values that equal the comparand.
        /// </summary>
        internal static ushort SubwordCompareExchangeImplementation(
            ref ushort location,
            ushort value,
            ushort comparand)
        {
            ref int word = ref GetWord(
                ref Unsafe.As<ushort, byte>(ref location),
                out int shift);
            return (ushort)CompareExchangeField(
                ref word,
                shift,
                0xFFFF,
                value,
                comparand);
        }

        /// <summary>
        /// Atomically replaces values that equal the comparand.
        /// </summary>
        internal static short SubwordCompareExchangeImplementation(
            ref short location,
            short value,
            short comparand)
        {
            ref int word = ref GetWord(
                ref Unsafe.As<short, byte>(ref location),
                out int shift);
            return (short)CompareExchangeField(
                ref word,
                shift,
                0xFFFF,
                value,
                comparand);
        }

        /// <summary>
        /// Atomically exchanges values.
        /// </summary>
        internal static byte SubwordExchangeImplementation(
            ref byte location,
            byte value)
        {
            ref int word = ref GetWord(ref location, out int shift);
            return (byte)ExchangeField(ref word, shift, 0xFF, value);
        }

        /// <summary>
        /// Atomically exchanges values.
        /// </summary>
        internal static sbyte SubwordExchangeImplementation(
            ref sbyte location,
            sbyte value)
        {
            ref int word = ref GetWord(
                ref Unsafe.As<sbyte, byte>(ref location),
                out int shift);
            return (sbyte)ExchangeField(ref word, shift, 0xFF, value);
        }

        /// <summary>
        /// Atomically exchanges values.
        /// </summary>
        internal static ushort SubwordExchangeImplementation(
            ref ushort location,
            ushort value)
        {
            ref int word = ref GetWord(
                ref Unsafe.As<ushort, byte>(ref location),
                out int shift);
            return (ushort)ExchangeField(ref word, shift, 0xFFFF, value);
        }

        /// <summary>
        /// Atomically exchanges values.
        /// </summary>
        internal static short SubwordExchangeImplementation(
            ref short location,
            short value)
        {
            ref int word = ref GetWord(
                ref Unsafe.As<short, byte>(ref location),
                out int shift);
            return (short)ExchangeField(ref word, shift, 0xFFFF, value);
        }

        /// <summary>
        /// Atomically replaces values that equal the comparand.
        /// </summary>
        [AtomicIntrinsic]
        public static byte SubwordCompareExchange(
            ref byte location,
            byte value,
            byte comparand) =>
            SubwordCompareExchangeImplementation(ref location, value, comparand);

        /// <summary>
        /// Atomically replaces values that equal the comparand.
        /// </summary>
        [AtomicIntrinsic]
        public static sbyte SubwordCompareExchange(
            ref sbyte location,
            sbyte value,
            sbyte comparand) =>
            SubwordCompareExchangeImplementation(ref location, value, comparand);

        /// <summary>
        /// Atomically replaces values that equal the comparand.
        /// </summary>
        [AtomicIntrinsic]
        public static ushort SubwordCompareExchange(
            ref ushort location,
            ushort value,
            ushort comparand) =>
            SubwordCompareExchangeImplementation(ref location, value, comparand);

        /// <summary>
        /// Atomically replaces values that equal the comparand.
        /// </summary>
        [AtomicIntrinsic]
        public static short SubwordCompareExchange(
            ref short location,
            short value,
            short comparand) =>
            SubwordCompareExchangeImplementation(ref location, value, comparand);

        /// <summary>
        /// Atomically exchanges values.
        /// </summary>
        [AtomicIntrinsic]
        public static byte SubwordExchange(ref byte location, byte value) =>
            SubwordExchangeImplementation(ref location, value);

        /// <summary>
        /// Atomically exchanges values.
        /// </summary>
        [AtomicIntrinsic]
        public static sbyte SubwordExchange(ref sbyte location, sbyte value) =>
            SubwordExchangeImplementation(ref location, value);

        /// <summary>
        /// Atomically exchanges values.
        /// </summary>
        [AtomicIntrinsic]
        public static ushort SubwordExchange(ref ushort location, ushort value) =>
            SubwordExchangeImplementation(ref location, value);

        /// <summary>
        /// Atomically exchanges values.
        /// </summary>
        [AtomicIntrinsic]
        public static short SubwordExchange(ref short location, short value) =>
            SubwordExchangeImplementation(ref location, value);

        /// <summary>
        /// Atomically decrements values.
        /// </summary>
        public static int Decrement(ref int value) => Atomic.Add(ref value, -1);

        /// <summary>
        /// Atomically decrements values.
        /// </summary>
        public static long Decrement(ref long value) => Atomic.Add(ref value, -1);

        /// <summary>
        /// Atomically decrements values.
        /// </summary>
        public static uint Decrement(ref uint value) =>
            (uint)Atomic.Add(ref Unsafe.As<uint, int>(ref value), -1);

        /// <summary>
        /// Atomically decrements values.
        /// </summary>
        public static ulong Decrement(ref ulong value) =>
            (ulong)Atomic.Add(ref Unsafe.As<ulong, long>(ref value), -1);

        // Interlocked.Read is a compare-exchange of 0 with 0 in .NET, which reaches
        // the location through Unsafe.AsRef. These methods do the same with
        // Atomic.CompareExchange: an atomic 64-bit load that never changes the value.
        // Read is an intrinsic, whose code generator calls ReadImplementation, for
        // the same reason as SubwordCompareExchange.

        /// <summary>
        /// Atomically reads values.
        /// </summary>
        [AtomicIntrinsic]
        public static long Read(ref long location) => ReadImplementation(ref location);

        /// <summary>
        /// Atomically reads values.
        /// </summary>
        [AtomicIntrinsic]
        public static ulong Read(ref ulong location) => ReadImplementation(ref location);

        /// <summary>
        /// Atomically reads values.
        /// </summary>
        internal static long ReadImplementation(ref long location) =>
            Atomic.CompareExchange(ref location, 0L, 0L);

        /// <summary>
        /// Atomically reads values.
        /// </summary>
        internal static ulong ReadImplementation(ref ulong location) =>
            Atomic.CompareExchange(ref location, 0UL, 0UL);

        /// <summary>
        /// Atomically increments values.
        /// </summary>
        public static int Increment(ref int value) => Atomic.Add(ref value, 1);

        /// <summary>
        /// Atomically decrements values.
        /// </summary>
        public static long Increment(ref long value) => Atomic.Add(ref value, 1);

        /// <summary>
        /// Atomically increments values.
        /// </summary>
        public static uint Increment(ref uint value) =>
            (uint)Atomic.Add(ref Unsafe.As<uint, int>(ref value), 1);

        /// <summary>
        /// Atomically increments values.
        /// </summary>
        public static ulong Increment(ref ulong value) =>
            (ulong)Atomic.Add(ref Unsafe.As<ulong, long>(ref value), 1);
    }
}
