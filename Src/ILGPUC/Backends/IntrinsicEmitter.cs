// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: IntrinsicEmitter.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.PureValues;
using System;

namespace ILGPUC.Backends;

/// <summary>
/// Base class for emitting language-specific intrinsic functions.
/// Each backend provides its own implementation with target-specific syntax.
/// </summary>
/// <remarks>
/// All methods accept ArithmeticBasicValueType to generate type-specific intrinsics
/// with proper signedness handling. For example, Float32 generates sinf(), while
/// Float64 generates sin(). Unsigned integer types select unsigned-specific
/// intrinsics where applicable (e.g., umin vs min).
/// </remarks>
abstract class IntrinsicEmitter
{
    #region Required Features

    /// <summary>
    /// Returns the optional device features of the intrinsics that this emitter
    /// has emitted so far. Emitters of backends that require optional features
    /// for some of their intrinsics record them via <see cref="Require"/>.
    /// </summary>
    public KernelFeatures RequiredFeatures { get; private set; }

    /// <summary>
    /// Records that an emitted intrinsic requires the given features.
    /// </summary>
    /// <param name="features">The required features.</param>
    protected void Require(KernelFeatures features) => RequiredFeatures |= features;

    #endregion

    #region Mathematical Operations

    /// <summary>
    /// Emits a sine function call.
    /// </summary>
    /// <param name="arg">The argument expression.</param>
    /// <param name="type">The arithmetic type (Float32, Float64, etc.).</param>
    public abstract string EmitSin(string arg, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a cosine function call.
    /// </summary>
    public abstract string EmitCos(string arg, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a tangent function call.
    /// </summary>
    public abstract string EmitTan(string arg, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits an arc sine function call.
    /// </summary>
    public abstract string EmitAsin(string arg, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits an arc cosine function call.
    /// </summary>
    public abstract string EmitAcos(string arg, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits an arc tangent function call.
    /// </summary>
    public abstract string EmitAtan(string arg, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a two-argument arc tangent function call.
    /// </summary>
    public abstract string EmitAtan2(string y, string x, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a square root function call.
    /// </summary>
    public abstract string EmitSqrt(string arg, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a reciprocal square root function call (1/sqrt(x)).
    /// </summary>
    public abstract string EmitRsqrt(string arg, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits an exponential function call (e^x).
    /// </summary>
    public abstract string EmitExp(string arg, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a base-2 exponential function call (2^x).
    /// </summary>
    public abstract string EmitExp2(string arg, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a natural logarithm function call.
    /// </summary>
    public abstract string EmitLog(string arg, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a base-2 logarithm function call.
    /// </summary>
    public abstract string EmitLog2(string arg, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a base-10 logarithm function call.
    /// </summary>
    public abstract string EmitLog10(string arg, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a power function call (x^y).
    /// </summary>
    public abstract string EmitPow(string x, string y, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a floating-point remainder (C# <c>%</c> on floats, truncated
    /// division semantics), or null if the language supports <c>%</c> on
    /// floating-point operands.
    /// </summary>
    public virtual string? EmitFloatRem(
        string x,
        string y,
        ArithmeticBasicValueType type) => null;

    /// <summary>
    /// Emits an IEEE 754 remainder (<c>x - y * round(x / y)</c>, rounding the
    /// quotient to the nearest even integer).
    /// </summary>
    public virtual string EmitIEEERemainder(
        string x,
        string y,
        ArithmeticBasicValueType type) => $"remainder({x}, {y})";

    /// <summary>
    /// Emits an absolute value function call.
    /// </summary>
    public abstract string EmitAbs(string arg, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a population count (number of set bits) of a 32- or 64-bit
    /// integer. The result is an <c>int</c>.
    /// </summary>
    public abstract string EmitPopCount(string arg, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a leading-zero count of a 32- or 64-bit integer. The result is
    /// an <c>int</c> and equals the bit width for zero.
    /// </summary>
    public abstract string EmitLeadingZeroCount(
        string arg,
        ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a trailing-zero count of a 32- or 64-bit integer. The result is
    /// an <c>int</c> and equals the bit width for zero.
    /// </summary>
    public abstract string EmitTrailingZeroCount(
        string arg,
        ArithmeticBasicValueType type);

    /// <summary>
    /// Returns true for 64-bit integer types.
    /// </summary>
    protected static bool Is64BitInteger(ArithmeticBasicValueType type) =>
        type is ArithmeticBasicValueType.Int64 or ArithmeticBasicValueType.UInt64;

    /// <summary>
    /// Emits a minimum function call.
    /// </summary>
    public abstract string EmitMin(string arg1, string arg2, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a maximum function call.
    /// </summary>
    public abstract string EmitMax(string arg1, string arg2, ArithmeticBasicValueType type);

    /// <summary>
    /// Returns true if the floating-point functions of <see cref="EmitMin"/> and
    /// <see cref="EmitMax"/> order -0 below +0, as .NET does, and false if they
    /// may return either zero, in which case the zeros are ordered around them.
    /// </summary>
    public virtual bool MinMaxOrdersSignedZeros => true;

    /// <summary>
    /// Emits a half comparison as function calls, or returns null if the
    /// comparison operators of the half type of the language are the IEEE
    /// comparisons, which the operators then express.
    /// </summary>
    /// <param name="kind">The comparison kind.</param>
    /// <param name="unordered">
    /// True if the comparison is true for NaN operands (the unordered form), and
    /// false if it is false for them (the ordered form).
    /// </param>
    /// <param name="left">The left operand.</param>
    /// <param name="right">The right operand.</param>
    public virtual string? EmitHalfCompare(
        CompareKind kind,
        bool unordered,
        string left,
        string right) => null;

    /// <summary>
    /// Emits a floor function call (round down).
    /// </summary>
    public abstract string EmitFloor(string arg, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a ceiling function call (round up).
    /// </summary>
    public abstract string EmitCeil(string arg, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a truncation function call (round towards zero).
    /// </summary>
    public abstract string EmitTruncate(string arg, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a function call that rounds to the nearest integer and rounds
    /// halfway cases to even (C <c>rint</c>).
    /// </summary>
    public abstract string EmitRoundToEven(string arg, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a function call that rounds to the nearest integer and rounds
    /// halfway cases away from zero (C <c>round</c>).
    /// </summary>
    public abstract string EmitRoundAwayFromZero(
        string arg,
        ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a cube root function call.
    /// </summary>
    public abstract string EmitCbrt(string arg, ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a statement that computes the sine and the cosine of the same
    /// argument at once and assigns them to the given variables, or null if
    /// the language has no such function for the given type.
    /// </summary>
    /// <param name="arg">The argument in radians.</param>
    /// <param name="sinVariable">The variable that receives the sine.</param>
    /// <param name="cosVariable">The variable that receives the cosine.</param>
    /// <param name="type">The arithmetic type.</param>
    public virtual string? EmitSinCos(
        string arg,
        string sinVariable,
        string cosVariable,
        ArithmeticBasicValueType type) => null;

    /// <summary>
    /// Emits a fused multiply-add function call (a * b + c).
    /// </summary>
    /// <param name="a">First operand (multiplicand).</param>
    /// <param name="b">Second operand (multiplicand).</param>
    /// <param name="c">Third operand (addend).</param>
    /// <param name="type">The arithmetic type.</param>
    public abstract string EmitMultiplyAdd(
        string a,
        string b,
        string c,
        ArithmeticBasicValueType type);

    #endregion

    #region Atomic Operations

    /// <summary>
    /// Emits an atomic add operation.
    /// </summary>
    /// <param name="ptr">Pointer to the memory location.</param>
    /// <param name="value">Value to add.</param>
    /// <param name="type">The type of the operation (Int32, Int64, Float32, etc.).</param>
    /// <param name="addressSpace">
    /// Address space of the target pointer. Backends that need an
    /// address-space-qualified cast (e.g. Metal, where shared-memory
    /// atomics need <c>threadgroup</c> instead of <c>device</c>) use
    /// this; backends that infer the address space from the pointer
    /// expression (CUDA, ROCm, OpenCL, CPU) ignore it.
    /// </param>
    /// <returns>Code for atomic add operation.</returns>
    public abstract string EmitAtomicAdd(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace);

    /// <summary>
    /// Emits an atomic exchange operation (swap).
    /// </summary>
    public abstract string EmitAtomicExchange(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace);

    /// <summary>
    /// Emits an atomic compare-and-swap operation.
    /// </summary>
    /// <param name="ptr">Pointer to the memory location.</param>
    /// <param name="compare">Expected value.</param>
    /// <param name="value">New value if comparison succeeds.</param>
    /// <param name="type">The type of the operation.</param>
    /// <param name="addressSpace">Address space of the target pointer.</param>
    public abstract string EmitAtomicCAS(
        string ptr,
        string compare,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace);

    /// <summary>
    /// Emits an atomic minimum operation.
    /// </summary>
    public abstract string EmitAtomicMin(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace);

    /// <summary>
    /// Emits an atomic maximum operation.
    /// </summary>
    public abstract string EmitAtomicMax(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace);

    /// <summary>
    /// Emits an atomic bitwise AND operation.
    /// </summary>
    public abstract string EmitAtomicAnd(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace);

    /// <summary>
    /// Emits an atomic bitwise OR operation.
    /// </summary>
    public abstract string EmitAtomicOr(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace);

    /// <summary>
    /// Emits an atomic bitwise XOR operation.
    /// </summary>
    public abstract string EmitAtomicXor(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace);

    #endregion

    #region Bit-Reinterpret Casts

    /// <summary>
    /// Emits a bit-reinterpret cast from a float-typed expression to an
    /// integer-typed expression of the same width (e.g. CUDA
    /// <c>__double_as_longlong</c>, OpenCL <c>as_long</c>).
    /// </summary>
    /// <param name="arg">The source expression.</param>
    /// <param name="sourceType">The source basic value type (Float16/32/64).</param>
    /// <param name="targetType">The target basic value type (Int16/32/64).</param>
    public abstract string EmitFloatAsInt(
        string arg,
        BasicValueType sourceType,
        BasicValueType targetType);

    /// <summary>
    /// Emits a bit-reinterpret cast from an integer-typed expression to a
    /// float-typed expression of the same width (e.g. CUDA
    /// <c>__longlong_as_double</c>, OpenCL <c>as_double</c>).
    /// </summary>
    /// <param name="arg">The source expression.</param>
    /// <param name="sourceType">The source basic value type (Int16/32/64).</param>
    /// <param name="targetType">The target basic value type (Float16/32/64).</param>
    public abstract string EmitIntAsFloat(
        string arg,
        BasicValueType sourceType,
        BasicValueType targetType);

    #endregion

    #region Synchronization

    /// <summary>
    /// Emits a thread group/workgroup barrier.
    /// </summary>
    public abstract string EmitBarrier();

    /// <summary>
    /// Emits a memory fence to ensure memory consistency.
    /// </summary>
    public abstract string EmitMemoryFence();

    /// <summary>
    /// Emits a barrier of the given kind.
    /// </summary>
    /// <param name="kind">The barrier kind (warp or group level).</param>
    public virtual string EmitBarrier(BarrierKind kind) =>
        kind == BarrierKind.WarpLevel ? EmitWarpBarrier() : EmitBarrier();

    /// <summary>
    /// Emits a barrier that synchronizes only the lanes of the current warp
    /// (sub-group, SIMD-group, wavefront), with the memory guarantees that
    /// <see cref="EmitBarrier()"/> gives to the group. Other warps of the group
    /// do not take part, so the barrier is valid in branches that are uniform
    /// per warp.
    /// </summary>
    public abstract string EmitWarpBarrier();

    /// <summary>
    /// Emits a memory fence of the given scope.
    /// </summary>
    /// <param name="kind">The fence scope (group, device or system).</param>
    public virtual string EmitMemoryFence(MemoryBarrierKind kind) =>
        EmitMemoryFence();

    /// <summary>
    /// Emits a barrier that also combines a predicate across all threads of
    /// the warp or group: the number of threads for which it is true, or the
    /// logical and/or of it.
    /// </summary>
    /// <param name="predicate">The bool predicate expression.</param>
    /// <param name="kind">The barrier kind (warp or group level).</param>
    /// <param name="predicateKind">The combination of the predicate.</param>
    public virtual string EmitPredicateBarrier(
        string predicate,
        PredicateBarrierKind kind,
        PredicateBarrierPredicateKind predicateKind) =>
        throw new NotSupportedException(
            $"{kind} {predicateKind} predicate barriers are not supported by this " +
            "backend");

    /// <summary>
    /// Emits a warp-level vote that the compiler created while lowering another
    /// operation, not a <c>Warp</c> predicate barrier of the program: only the
    /// active lanes of the warp may execute it, and it need not order memory. The
    /// default is the warp predicate barrier.
    /// </summary>
    /// <param name="predicate">The bool predicate expression.</param>
    /// <param name="predicateKind">The combination of the predicate.</param>
    public virtual string EmitWarpVote(
        string predicate,
        PredicateBarrierPredicateKind predicateKind) =>
        EmitPredicateBarrier(predicate, PredicateBarrierKind.WarpLevel, predicateKind);

    /// <summary>
    /// Emits the number of lanes of the warp that run, which the compiler counts
    /// while it lowers another operation: the warp-level vote of a constant true.
    /// The default is that vote.
    /// </summary>
    /// <param name="predicate">The bool predicate expression, a constant true.</param>
    public virtual string EmitRunningLaneCount(string predicate) =>
        EmitWarpVote(predicate, PredicateBarrierPredicateKind.PopCount);

    #endregion

    #region Warp/Wave Primitives

    /// <summary>
    /// Emits a shuffle operation.
    /// </summary>
    /// <param name="variable">The variable to shuffle.</param>
    /// <param name="origin">The source lane/offset (meaning depends on kind).</param>
    /// <param name="kind">The shuffle kind.</param>
    /// <param name="type">The value type being shuffled.</param>
    public abstract string EmitShuffle(
        string variable,
        string origin,
        ShuffleKind kind,
        ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a broadcast operation.
    /// </summary>
    /// <param name="variable">The variable to broadcast.</param>
    /// <param name="origin">The source thread index.</param>
    /// <param name="kind">The broadcast kind (warp or group level).</param>
    /// <param name="type">The value type being broadcast.</param>
    public abstract string EmitBroadcast(
        string variable,
        string origin,
        BroadcastKind kind,
        ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a native warp reduce intrinsic. Only called for backends that
    /// advertise native support; others are lowered to shuffles before codegen.
    /// </summary>
    /// <param name="variable">The input value expression.</param>
    /// <param name="operation">The recognized binary arithmetic operation.</param>
    /// <param name="kind">Reduce (first-lane) or AllReduce (all-lanes).</param>
    /// <param name="type">The arithmetic value type.</param>
    public abstract string EmitWarpReduce(
        string variable,
        BinaryArithmeticKind operation,
        WarpReduceKind kind,
        ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a native warp scan intrinsic. Only called for backends that
    /// advertise native support; others are lowered to shuffles before codegen.
    /// </summary>
    /// <param name="variable">The input value expression.</param>
    /// <param name="operation">The recognized binary arithmetic operation.</param>
    /// <param name="kind">Inclusive or Exclusive.</param>
    /// <param name="type">The arithmetic value type.</param>
    public abstract string EmitWarpScan(
        string variable,
        BinaryArithmeticKind operation,
        WarpScanKind kind,
        ArithmeticBasicValueType type);

    /// <summary>
    /// Emits a native group reduce intrinsic. Only called for backends whose
    /// group collectives lowering keeps the group reduction.
    /// </summary>
    /// <param name="variable">The input value expression.</param>
    /// <param name="operation">The recognized binary arithmetic operation.</param>
    /// <param name="kind">Reduce (first-thread) or AllReduce (all-threads).</param>
    /// <param name="type">The arithmetic value type.</param>
    public virtual string EmitGroupReduce(
        string variable,
        BinaryArithmeticKind operation,
        GroupReduceKind kind,
        ArithmeticBasicValueType type) =>
        throw new NotSupportedException(
            "Native group reductions are not supported by this backend");

    /// <summary>
    /// Emits a native group scan intrinsic. Only called for backends whose group
    /// collectives lowering keeps the group scan.
    /// </summary>
    /// <param name="variable">The input value expression.</param>
    /// <param name="operation">The recognized binary arithmetic operation.</param>
    /// <param name="kind">Inclusive or Exclusive.</param>
    /// <param name="type">The arithmetic value type.</param>
    public virtual string EmitGroupScan(
        string variable,
        BinaryArithmeticKind operation,
        GroupScanKind kind,
        ArithmeticBasicValueType type) =>
        throw new NotSupportedException(
            "Native group scans are not supported by this backend");

    #endregion

    #region Thread/Block Identification

    /// <summary>
    /// Emits lane index within a warp (relative thread index within a warp).
    /// </summary>
    /// <param name="dimension">0=x, 1=y, 2=z</param>
    public abstract string EmitLaneIdx(int dimension);

    /// <summary>
    /// Emits warp index within a block/workgroup.
    /// </summary>
    /// <param name="dimension">0=x, 1=y, 2=z</param>
    public abstract string EmitWarpIdx(int dimension);

    /// <summary>
    /// Emits warp dimension (size of a warp).
    /// </summary>
    /// <param name="dimension">0=x, 1=y, 2=z</param>
    public abstract string EmitWarpDim(int dimension);

    /// <summary>
    /// Emits thread index within a block/workgroup.
    /// </summary>
    /// <param name="dimension">0=x, 1=y, 2=z</param>
    public abstract string EmitThreadIdx(int dimension);

    /// <summary>
    /// Emits block/workgroup index within the grid.
    /// </summary>
    /// <param name="dimension">0=x, 1=y, 2=z</param>
    public abstract string EmitBlockIdx(int dimension);

    /// <summary>
    /// Emits block/workgroup dimension (size).
    /// </summary>
    /// <param name="dimension">0=x, 1=y, 2=z</param>
    public abstract string EmitBlockDim(int dimension);

    /// <summary>
    /// Emits the number of threads of the current block/workgroup, which is its
    /// dimension unless the backend dispatches a smaller last group.
    /// </summary>
    /// <param name="dimension">0=x, 1=y, 2=z</param>
    public virtual string EmitGroupThreadCount(int dimension) =>
        EmitBlockDim(dimension);

    /// <summary>
    /// Emits grid dimension (number of blocks/workgroups).
    /// </summary>
    /// <param name="dimension">0=x, 1=y, 2=z</param>
    public abstract string EmitGridDim(int dimension);

    /// <summary>
    /// Returns the built-in expression a thread or group device constant is
    /// emitted as, or null for all other values.
    /// </summary>
    /// <param name="value">The value.</param>
    public string? TryEmitThreadBuiltIn(Value value) =>
        value switch
        {
            SubGroupIndexValue => EmitWarpIdx(0),
            SubGroupLaneIndexValue => EmitLaneIdx(0),
            GroupIndexValue => EmitThreadIdx(0),
            GridIndexValue => EmitBlockIdx(0),
            SubGroupDimensionValue => EmitWarpDim(0),
            GroupDimensionValue => EmitBlockDim(0),
            GroupThreadCountValue => EmitGroupThreadCount(0),
            GridDimensionValue => EmitGridDim(0),
            _ => null,
        };

    #endregion

    #region Device Output and Inline Assembly

    /// <summary>
    /// Returns the function that writes formatted output on the device, which
    /// takes a printf format string followed by the arguments to format.
    /// </summary>
    public virtual string PrintFFunction => "printf";

    /// <summary>
    /// Returns the printf conversion of an output argument and the expression
    /// that passes it: arguments that printf promotes or does not accept are
    /// converted.
    /// </summary>
    /// <param name="argument">
    /// The argument expression, cast to the type of the argument.
    /// </param>
    /// <param name="type">The arithmetic type of the managed argument.</param>
    /// <returns>The conversion specification and the argument expression.</returns>
    public virtual (string Specifier, string Argument) GetPrintFArgument(
        string argument,
        ArithmeticBasicValueType type) =>
        type switch
        {
            ArithmeticBasicValueType.UInt1 or
            ArithmeticBasicValueType.Int8 or
            ArithmeticBasicValueType.Int16 => ("%d", $"(int){argument}"),
            ArithmeticBasicValueType.UInt8 or
            ArithmeticBasicValueType.UInt16 => ("%u", $"(unsigned int){argument}"),
            ArithmeticBasicValueType.Int32 => ("%d", argument),
            ArithmeticBasicValueType.UInt32 => ("%u", argument),
            ArithmeticBasicValueType.Int64 => ($"%{PrintFInt64Modifier}d", argument),
            ArithmeticBasicValueType.UInt64 => ($"%{PrintFInt64Modifier}u", argument),
            ArithmeticBasicValueType.Float16 => ("%f", $"(float){argument}"),
            _ => ("%f", argument),
        };

    /// <summary>
    /// Returns the printf length modifier of 64-bit integers.
    /// </summary>
    protected virtual string PrintFInt64Modifier => "ll";

    /// <summary>
    /// Returns true if the backend supports inline PTX assembly.
    /// </summary>
    public virtual bool SupportsInlinePTX => false;

    #endregion

    #region Constant Emission

    /// <summary>
    /// Emits a Half (Float16) constant as a bit-precise value.
    /// </summary>
    /// <param name="rawBits">The raw 16-bit representation of the half value.</param>
    /// <returns>Backend-specific code for the half constant.</returns>
    /// <remarks>
    /// This emits the constant as a bit-precise representation to avoid precision
    /// loss during parsing. For example, in CUDA this might emit:
    /// __float2half_rn(*(const __half*)&amp;(ushort){0x3C00})
    /// or as_half((ushort)0x3C00) depending on backend support.
    /// </remarks>
    public abstract string EmitHalfConstant(ushort rawBits);

    #endregion

    #region Precise Arithmetic

    /// <summary>
    /// Emits a correctly rounded Half (Float16) division by a constant divisor,
    /// which is used unless a fast math mode is requested.
    /// </summary>
    /// <param name="left">The dividend expression.</param>
    /// <param name="divisor">The constant divisor.</param>
    /// <returns>
    /// The backend-specific division, or null to emit the division operator.
    /// </returns>
    public virtual string? EmitPreciseHalfDivision(string left, Half divisor) => null;

    #endregion
}
