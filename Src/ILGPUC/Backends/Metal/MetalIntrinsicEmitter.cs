// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MetalIntrinsicEmitter.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.PureValues;
using System;

namespace ILGPUC.Backends.Metal;

/// <summary>
/// Intrinsic emitter for Apple Metal Shading Language with type-specific function
/// selection. Metal uses the metal:: namespace prefix for most math functions.
/// </summary>
sealed class MetalIntrinsicEmitter : IntrinsicEmitter
{
    #region Mathematical Operations

    // Metal math functions work for all float types (half, float, double)
    // The compiler selects the appropriate overload based on argument types

    /// <summary>
    /// Metal's float min and max may return either zero if the operands compare
    /// equal: max(+0, -0) is -0 and min(-0, +0) is +0 on Apple GPUs.
    /// </summary>
    public override bool MinMaxOrdersSignedZeros => false;

    /// <inheritdoc/>
    public override string EmitSin(string arg, ArithmeticBasicValueType type) =>
        $"metal::sin({arg})";

    /// <inheritdoc/>
    public override string EmitCos(string arg, ArithmeticBasicValueType type) =>
        $"metal::cos({arg})";

    /// <inheritdoc/>
    public override string EmitTan(string arg, ArithmeticBasicValueType type) =>
        $"metal::tan({arg})";

    /// <inheritdoc/>
    public override string EmitAsin(string arg, ArithmeticBasicValueType type) =>
        $"metal::asin({arg})";

    /// <inheritdoc/>
    public override string EmitAcos(string arg, ArithmeticBasicValueType type) =>
        $"metal::acos({arg})";

    /// <inheritdoc/>
    public override string EmitAtan(string arg, ArithmeticBasicValueType type) =>
        $"metal::atan({arg})";

    /// <inheritdoc/>
    public override string EmitAtan2(string y, string x, ArithmeticBasicValueType type) =>
        $"metal::atan2({y}, {x})";

    /// <inheritdoc/>
    public override string EmitSqrt(string arg, ArithmeticBasicValueType type) =>
        $"metal::sqrt({arg})";

    /// <inheritdoc/>
    public override string EmitRsqrt(string arg, ArithmeticBasicValueType type) =>
        $"metal::rsqrt({arg})";

    /// <inheritdoc/>
    public override string EmitExp(string arg, ArithmeticBasicValueType type) =>
        $"metal::exp({arg})";

    /// <inheritdoc/>
    public override string EmitExp2(string arg, ArithmeticBasicValueType type) =>
        $"metal::exp2({arg})";

    /// <inheritdoc/>
    public override string EmitLog(string arg, ArithmeticBasicValueType type) =>
        $"metal::log({arg})";

    /// <inheritdoc/>
    public override string EmitLog2(string arg, ArithmeticBasicValueType type) =>
        $"metal::log2({arg})";

    /// <inheritdoc/>
    public override string EmitLog10(string arg, ArithmeticBasicValueType type) =>
        $"metal::log10({arg})";

    /// <inheritdoc/>
    public override string EmitPow(string x, string y, ArithmeticBasicValueType type) =>
        $"metal::pow({x}, {y})";

    /// <inheritdoc/>
    public override string? EmitFloatRem(
        string x,
        string y,
        ArithmeticBasicValueType type) =>
        $"metal::fmod({x}, {y})";

    /// <inheritdoc/>
    /// <remarks>
    /// The Metal standard library has no remainder function. The helper function
    /// <c>ilgpu_remainder</c> of <see cref="MetalLanguageConfiguration"/>
    /// computes the exact remainder.
    /// </remarks>
    public override string EmitIEEERemainder(
        string x,
        string y,
        ArithmeticBasicValueType type) =>
        $"ilgpu_remainder({x}, {y})";

    /// <inheritdoc/>
    public override string EmitPopCount(string arg, ArithmeticBasicValueType type) =>
        $"(int)popcount({arg})";

    /// <inheritdoc/>
    public override string EmitLeadingZeroCount(
        string arg,
        ArithmeticBasicValueType type) =>
        $"(int)clz({arg})";

    /// <inheritdoc/>
    public override string EmitTrailingZeroCount(
        string arg,
        ArithmeticBasicValueType type) =>
        $"(int)ctz({arg})";

    /// <inheritdoc/>
    public override string EmitAbs(string arg, ArithmeticBasicValueType type) =>
        type switch
        {
            ArithmeticBasicValueType.Float32 or
            ArithmeticBasicValueType.Float64 or
            ArithmeticBasicValueType.Float16 => $"metal::abs({arg})",
            _ => $"metal::abs({arg})"
        };

    /// <inheritdoc/>
    public override string EmitMin(string arg1, string arg2, ArithmeticBasicValueType type) =>
        EmitMinMax("min", "<", arg1, arg2, type);

    /// <inheritdoc/>
    public override string EmitMax(string arg1, string arg2, ArithmeticBasicValueType type) =>
        EmitMinMax("max", ">", arg1, arg2, type);

    /// <summary>
    /// Emits a min/max operation. Unsigned values are stored in signed
    /// variables, so unsigned operands are cast to select the unsigned
    /// overload. 64-bit integers use a conditional expression since the
    /// metal::min/max overloads for them are ambiguous. The uchar and ushort
    /// results are cast back to the char and short storage types, so that a
    /// conversion that extends the sign, such as <c>(sbyte)Math.Max(a, b)</c>,
    /// sees -56 instead of 200.
    /// </summary>
    private static string EmitMinMax(
        string function,
        string comparison,
        string arg1,
        string arg2,
        ArithmeticBasicValueType type)
    {
        var unsignedType = type switch
        {
            ArithmeticBasicValueType.UInt8 => "uchar",
            ArithmeticBasicValueType.UInt16 => "ushort",
            ArithmeticBasicValueType.UInt32 => "uint",
            ArithmeticBasicValueType.UInt64 => "ulong",
            _ => null
        };
        var cast = unsignedType is null ? string.Empty : $"({unsignedType})";
        if (type is ArithmeticBasicValueType.Int64 or ArithmeticBasicValueType.UInt64)
            return $"({cast}({arg1}) {comparison} {cast}({arg2}) ? ({arg1}) : ({arg2}))";
        var call = $"metal::{function}({cast}({arg1}), {cast}({arg2}))";
        return type switch
        {
            ArithmeticBasicValueType.UInt8 => $"(char){call}",
            ArithmeticBasicValueType.UInt16 => $"(short){call}",
            _ => call
        };
    }

    /// <inheritdoc/>
    public override string EmitFloor(string arg, ArithmeticBasicValueType type) =>
        $"metal::floor({arg})";

    /// <inheritdoc/>
    public override string EmitCeil(string arg, ArithmeticBasicValueType type) =>
        $"metal::ceil({arg})";

    /// <inheritdoc/>
    public override string EmitTruncate(string arg, ArithmeticBasicValueType type) =>
        $"metal::trunc({arg})";

    /// <inheritdoc/>
    public override string EmitRoundToEven(string arg, ArithmeticBasicValueType type) =>
        $"metal::rint({arg})";

    /// <inheritdoc/>
    /// <remarks>
    /// <c>metal::round</c> returns +0 for -0 and for negative values that round
    /// to zero; the sign of the value restores the sign of the zero.
    /// </remarks>
    public override string EmitRoundAwayFromZero(
        string arg,
        ArithmeticBasicValueType type) =>
        $"metal::copysign(metal::round({arg}), {arg})";

    /// <inheritdoc/>
    /// <remarks>
    /// The Metal standard library has no cube root function. The helper
    /// function <c>ilgpu_cbrt</c> of <see cref="MetalLanguageConfiguration"/>
    /// computes it in software.
    /// </remarks>
    public override string EmitCbrt(string arg, ArithmeticBasicValueType type) =>
        $"ilgpu_cbrt({arg})";

    /// <inheritdoc/>
    public override string? EmitSinCos(
        string arg,
        string sinVariable,
        string cosVariable,
        ArithmeticBasicValueType type) =>
        $"{sinVariable} = metal::sincos({arg}, {cosVariable});";

    /// <inheritdoc/>
    public override string EmitMultiplyAdd(
        string a,
        string b,
        string c,
        ArithmeticBasicValueType type) =>
        $"metal::fma({a}, {b}, {c})";

    #endregion

    #region Atomic Operations

    // Metal supports 32-bit integer atomics and float add/exchange. Unsigned
    // values are stored in signed variables; min/max use atomic_uint to
    // select the unsigned comparison. Other float atomics are lowered to
    // compare-and-swap loops before code generation. Metal has no 64-bit
    // atomic arithmetic or compare-and-swap.

    /// <inheritdoc/>
    public override string EmitAtomicAdd(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        EmitAtomic("atomic_fetch_add_explicit", "add", ptr, value, type, addressSpace);

    /// <inheritdoc/>
    public override string EmitAtomicExchange(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        EmitAtomic("atomic_exchange_explicit", "exchange", ptr, value, type, addressSpace);

    /// <inheritdoc/>
    public override string EmitAtomicCAS(
        string ptr,
        string compare,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace)
    {
        // ilgpu_atomic_cas is defined in the source header
        var cast = $"({GetAddressSpaceQualifier(addressSpace)} atomic_int*)";
        return type switch
        {
            ArithmeticBasicValueType.Int32 or ArithmeticBasicValueType.UInt32 =>
                $"ilgpu_atomic_cas({cast}({ptr}), {compare}, {value})",
            ArithmeticBasicValueType.Float32 =>
                $"as_type<float>(ilgpu_atomic_cas({cast}({ptr}), " +
                $"as_type<int>({compare}), as_type<int>({value})))",
            _ => throw UnsupportedAtomic("compare-exchange", type)
        };
    }

    /// <inheritdoc/>
    public override string EmitAtomicMin(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        EmitAtomic("atomic_fetch_min_explicit", "min", ptr, value, type, addressSpace);

    /// <inheritdoc/>
    public override string EmitAtomicMax(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        EmitAtomic("atomic_fetch_max_explicit", "max", ptr, value, type, addressSpace);

    /// <inheritdoc/>
    public override string EmitAtomicAnd(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        EmitAtomic("atomic_fetch_and_explicit", "and", ptr, value, type, addressSpace);

    /// <inheritdoc/>
    public override string EmitAtomicOr(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        EmitAtomic("atomic_fetch_or_explicit", "or", ptr, value, type, addressSpace);

    /// <inheritdoc/>
    public override string EmitAtomicXor(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        EmitAtomic("atomic_fetch_xor_explicit", "xor", ptr, value, type, addressSpace);

    /// <summary>
    /// Emits a relaxed <c>atomic_*_explicit</c> call on the atomic type that
    /// matches the operand type and the target address space.
    /// </summary>
    private static string EmitAtomic(
        string function,
        string operation,
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace)
    {
        var atomicType = (type, operation) switch
        {
            (ArithmeticBasicValueType.Int32, _) => "atomic_int",
            (ArithmeticBasicValueType.UInt32, "min" or "max") => "atomic_uint",
            (ArithmeticBasicValueType.UInt32, _) => "atomic_int",
            (ArithmeticBasicValueType.Float32, "add" or "exchange") => "atomic_float",
            _ => throw UnsupportedAtomic(operation, type)
        };
        var valueCast = atomicType == "atomic_uint" ? $"(uint)({value})" : value;
        return $"{function}(({GetAddressSpaceQualifier(addressSpace)} {atomicType}*)" +
            $"({ptr}), {valueCast}, memory_order_relaxed)";
    }

    /// <summary>
    /// Creates the compile-time error for atomics Metal cannot express.
    /// </summary>
    private static NotSupportedException UnsupportedAtomic(
        string operation,
        ArithmeticBasicValueType type) =>
        new(type is ArithmeticBasicValueType.Int64 or
                ArithmeticBasicValueType.UInt64 or
                ArithmeticBasicValueType.Float64
            ? $"Atomic {operation} on 64-bit type {type} is not supported by Metal"
            : $"Atomic {operation} is not supported for type {type} in Metal");

    private static string GetAddressSpaceQualifier(MemoryAddressSpace addressSpace) =>
        addressSpace switch
        {
            MemoryAddressSpace.Shared => "threadgroup",
            MemoryAddressSpace.Local => "thread",
            _ => "device",
        };

    #endregion

    #region Bit-Reinterpret Casts

    /// <inheritdoc/>
    public override string EmitFloatAsInt(
        string arg,
        BasicValueType sourceType,
        BasicValueType targetType) =>
        sourceType switch
        {
            BasicValueType.Float16 => $"as_type<short>({arg})",
            BasicValueType.Float32 => $"as_type<int>({arg})",
            BasicValueType.Float64 => $"as_type<long>({arg})",
            _ => throw new NotSupportedException(
                $"Float-as-int reinterpret not supported for source {sourceType}")
        };

    /// <inheritdoc/>
    public override string EmitIntAsFloat(
        string arg,
        BasicValueType sourceType,
        BasicValueType targetType) =>
        targetType switch
        {
            BasicValueType.Float16 => $"as_type<half>({arg})",
            BasicValueType.Float32 => $"as_type<float>({arg})",
            BasicValueType.Float64 => $"as_type<double>({arg})",
            _ => throw new NotSupportedException(
                $"Int-as-float reinterpret not supported for target {targetType}")
        };

    #endregion

    #region Synchronization

    /// <inheritdoc/>
    public override string EmitBarrier() =>
        "threadgroup_barrier(mem_flags::mem_threadgroup)";

    /// <inheritdoc/>
    public override string EmitMemoryFence() =>
        EmitMemoryFence(MemoryBarrierKind.DeviceLevel);

    /// <inheritdoc/>
    public override string EmitWarpBarrier() =>
        "simdgroup_barrier(mem_flags::mem_device | mem_flags::mem_threadgroup)";

    /// <inheritdoc/>
    /// <remarks>
    /// Metal has no system scope; system-level fences use the device scope.
    /// ILGPU_THREAD_FENCE is defined in the source header.
    /// </remarks>
    public override string EmitMemoryFence(MemoryBarrierKind kind) =>
        kind == MemoryBarrierKind.GroupLevel
            ? "ILGPU_THREAD_FENCE(thread_scope_threadgroup)"
            : "ILGPU_THREAD_FENCE(thread_scope_device)";

    /// <inheritdoc/>
    /// <remarks>
    /// Group-level predicate barriers are lowered to group reductions before
    /// code generation since Metal has no threadgroup-wide vote. Warp-level
    /// votes are SIMD-group reductions of 0 or 1 instead of simd_any, simd_all
    /// and simd_ballot: Apple's GPU compiler evaluates those votes wrongly when
    /// the predicate compares a signed 8-bit or 16-bit value with a constant
    /// (it compares the zero-extended value unsigned). The exception is the count
    /// of the running lanes of lowered reductions, the population count of a
    /// constant true, which is a ballot (see <see cref="EmitRunningLaneCount"/>).
    /// The AIR is correct, so the defect is in the GPU back end. The wrong results
    /// were observed on an Apple M4 Max (Metal 4) with macOS 27.2.1 (build 26B131).
    /// Revisit the workaround when the Apple compiler changes: it can be removed
    /// once the NarrowCompareVotes execution test passes with native simd_any and
    /// simd_all on the supported Apple GPUs.
    /// </remarks>
    public override string EmitPredicateBarrier(
        string predicate,
        PredicateBarrierKind kind,
        PredicateBarrierPredicateKind predicateKind)
    {
        if (kind != PredicateBarrierKind.WarpLevel)
            return base.EmitPredicateBarrier(predicate, kind, predicateKind);
        var vote = predicateKind switch
        {
            // The compiler gets SIMD-group votes of signed 8- and 16-bit compares
            // with constants wrong, but not sums of them
            PredicateBarrierPredicateKind.PopCount =>
                $"(int)simd_sum(({predicate}) ? 1u : 0u)",
            // A prefix sum, not the lanes of a simd_ballot below this lane: the
            // Metal compiler gets SIMD-group votes of signed 8- and 16-bit
            // compares with constants wrong, but not sums of them
            PredicateBarrierPredicateKind.ExclusivePopCount =>
                $"(int)simd_prefix_exclusive_sum(({predicate}) ? 1u : 0u)",
            PredicateBarrierPredicateKind.And =>
                $"simd_min(({predicate}) ? 1u : 0u) != 0u",
            PredicateBarrierPredicateKind.Or =>
                $"simd_max(({predicate}) ? 1u : 0u) != 0u",
            _ => base.EmitPredicateBarrier(predicate, kind, predicateKind),
        };
        return $"({EmitWarpBarrier()}, {vote})";
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The running lanes are the population count of a ballot, which is cheaper
    /// than a sum. The ballot of a constant true does not depend on a compare of
    /// a signed 8-bit or 16-bit value.
    /// </remarks>
    public override string EmitRunningLaneCount(string predicate) =>
        $"({EmitWarpBarrier()}, " +
        "(int)popcount((ulong)(simd_vote::vote_t)simd_ballot(true)))";

    #endregion

    #region Warp/Wave Primitives

    /// <inheritdoc/>
    public override string EmitShuffle(
        string variable,
        string origin,
        ShuffleKind kind,
        ArithmeticBasicValueType type)
    {
        // Metal uses simd_ prefix for SIMD group operations
        var intrinsic = kind switch
        {
            ShuffleKind.Generic => "simd_shuffle",
            ShuffleKind.Down => "simd_shuffle_down",
            ShuffleKind.Up => "simd_shuffle_up",
            ShuffleKind.Xor => "simd_shuffle_xor",
            _ => throw new ArgumentException($"Unknown shuffle kind: {kind}")
        };

        return EmitSimdPermute(intrinsic, variable, origin, type);
    }

    /// <summary>
    /// Emits a SIMD-group permutation. Metal permutes 32-bit lanes only, so
    /// 64-bit integers are permuted as a uint2 vector.
    /// </summary>
    private static string EmitSimdPermute(
        string intrinsic,
        string variable,
        string origin,
        ArithmeticBasicValueType type) =>
        type is ArithmeticBasicValueType.Int64 or ArithmeticBasicValueType.UInt64
            ? $"as_type<long>({intrinsic}(as_type<uint2>({variable}), {origin}))"
            : $"{intrinsic}({variable}, {origin})";

    /// <inheritdoc/>
    public override string EmitBroadcast(
        string variable,
        string origin,
        BroadcastKind kind,
        ArithmeticBasicValueType type)
    {
        // Broadcast at SIMD group (warp) level
        if (kind == BroadcastKind.WarpLevel)
            return EmitSimdPermute("simd_broadcast", variable, origin, type);

        // Group-level broadcast not directly supported
        throw new NotSupportedException(
            "Group-level broadcast requires threadgroup memory and is not supported as "
            + "a direct intrinsic.");
    }

    /// <inheritdoc/>
    public override string EmitWarpReduce(
        string variable,
        BinaryArithmeticKind operation,
        WarpReduceKind kind,
        ArithmeticBasicValueType type)
    {
        // Metal simd_ reduce functions are inherently all-reduce (all lanes
        // receive the result), so both Reduce and AllReduce map to the same call.
        var intrinsic = operation switch
        {
            BinaryArithmeticKind.Add => "simd_sum",
            BinaryArithmeticKind.Min => "simd_min",
            BinaryArithmeticKind.Max => "simd_max",
            BinaryArithmeticKind.And => "simd_and",
            BinaryArithmeticKind.Or => "simd_or",
            BinaryArithmeticKind.Xor => "simd_xor",
            BinaryArithmeticKind.Mul => "simd_product",
            _ => throw new NotSupportedException(
                $"Warp reduce operation {operation} is not supported on Metal")
        };

        return $"{intrinsic}({EmitUnsignedOperand(variable, type)})";
    }

    /// <summary>
    /// Casts the operand of a SIMD-group function to its unsigned type, if the
    /// function works with an unsigned type: unsigned values are stored in signed
    /// variables, and simd_min and simd_max select their overload by the type.
    /// </summary>
    private static string EmitUnsignedOperand(
        string variable,
        ArithmeticBasicValueType type) =>
        type switch
        {
            ArithmeticBasicValueType.UInt8 => $"(uchar)({variable})",
            ArithmeticBasicValueType.UInt16 => $"(ushort)({variable})",
            ArithmeticBasicValueType.UInt32 => $"(uint)({variable})",
            ArithmeticBasicValueType.UInt64 => $"(ulong)({variable})",
            _ => variable
        };

    /// <inheritdoc/>
    public override string EmitWarpScan(
        string variable,
        BinaryArithmeticKind operation,
        WarpScanKind kind,
        ArithmeticBasicValueType type)
    {
        var prefix = kind == WarpScanKind.Inclusive
            ? "simd_prefix_inclusive"
            : "simd_prefix_exclusive";

        var intrinsic = operation switch
        {
            BinaryArithmeticKind.Add => $"{prefix}_sum",
            BinaryArithmeticKind.Mul => $"{prefix}_product",
            _ => throw new NotSupportedException(
                $"Warp scan operation {operation} is not supported on Metal")
        };

        return $"{intrinsic}({EmitUnsignedOperand(variable, type)})";
    }

    #endregion

    #region Thread/Block Identification

    /// <inheritdoc/>
    public override string EmitLaneIdx(int dimension) =>
        dimension == 0 ? "thread_index_in_simdgroup" : "0";

    /// <inheritdoc/>
    public override string EmitWarpIdx(int dimension) =>
        dimension == 0 ? "simdgroup_index_in_threadgroup" : "0";

    /// <inheritdoc/>
    public override string EmitWarpDim(int dimension) =>
        dimension == 0 ? "threads_per_simdgroup" : "1";

    /// <inheritdoc/>
    public override string EmitThreadIdx(int dimension) =>
        $"thread_position_in_threadgroup.{GetDimensionChar(dimension)}";

    /// <inheritdoc/>
    public override string EmitBlockIdx(int dimension) =>
        $"threadgroup_position_in_grid.{GetDimensionChar(dimension)}";

    /// <inheritdoc/>
    /// <remarks>
    /// Reads the threadgroup size given at dispatch, so that the group dimension
    /// is the same in every threadgroup. <c>threads_per_threadgroup</c> is the
    /// actual size, which is smaller in the last threadgroup of a
    /// <c>dispatchThreads</c> launch.
    /// </remarks>
    public override string EmitBlockDim(int dimension) =>
        $"dispatch_threads_per_threadgroup.{GetDimensionChar(dimension)}";

    /// <inheritdoc/>
    /// <remarks>
    /// Reads the actual size of the threadgroup, which is smaller in the last
    /// threadgroup of a <c>dispatchThreads</c> launch.
    /// </remarks>
    public override string EmitGroupThreadCount(int dimension) =>
        $"threads_per_threadgroup.{GetDimensionChar(dimension)}";

    /// <inheritdoc/>
    public override string EmitGridDim(int dimension) =>
        $"threadgroups_per_grid.{GetDimensionChar(dimension)}";

    private static char GetDimensionChar(int dimension) => dimension switch
    {
        0 => 'x',
        1 => 'y',
        2 => 'z',
        _ => throw new ArgumentOutOfRangeException(nameof(dimension))
    };

    #endregion

    #region Device Output

    /// <inheritdoc/>
    /// <remarks>
    /// Metal 3.2 writes formatted output through the default log of
    /// <c>metal_logging</c>, which the runtime prints after a command buffer
    /// completed.
    /// </remarks>
    public override string PrintFFunction => "os_log_default.log";

    /// <inheritdoc/>
    /// <remarks>Metal's <c>long</c> is a 64-bit integer.</remarks>
    protected override string PrintFInt64Modifier => "l";

    #endregion

    #region Constant Emission

    /// <inheritdoc/>
    public override string EmitHalfConstant(ushort rawBits) =>
        $"as_type<half>((ushort)0x{rawBits:X4})";

    #endregion

    #region Precise Arithmetic

    /// <summary>
    /// Metal divides half values by a constant by multiplying with the
    /// half-precision reciprocal of the constant, which is not correctly
    /// rounded. Divisions by normal powers of two are exact multiplications and
    /// zeros, infinities and NaN divide as usual; all other constants divide
    /// through ilgpu_div_half (defined in the source header).
    /// </summary>
    public override string? EmitPreciseHalfDivision(string left, Half divisor)
    {
        ushort bits = BitConverter.HalfToUInt16Bits(divisor);
        if (!Half.IsFinite(divisor) || divisor == Half.Zero ||
            Half.IsNormal(divisor) && (bits & 0x3FF) == 0)
        {
            return null;
        }

        float value = (float)divisor;
        float reciprocal = 1.0f / value;
        return $"ilgpu_div_half({left}, " +
            $"as_type<float>(0x{BitConverter.SingleToUInt32Bits(value):X8}u), " +
            $"as_type<float>(0x{BitConverter.SingleToUInt32Bits(reciprocal):X8}u))";
    }

    #endregion
}
