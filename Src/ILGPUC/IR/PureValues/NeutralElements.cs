// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NeutralElements.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;

namespace ILGPUC.IR.PureValues;

/// <summary>
/// The neutral elements of the binary arithmetic operations, which the construction
/// of group collectives and their lowering share.
/// </summary>
static class NeutralElements
{
    /// <summary>
    /// Returns the number of bits of the given integer type, or 0 for any other
    /// type.
    /// </summary>
    private static int GetIntBits(BasicValueType type) =>
        type switch
        {
            BasicValueType.Int1 => 1,
            BasicValueType.Int8 => 8,
            BasicValueType.Int16 => 16,
            BasicValueType.Int32 => 32,
            BasicValueType.Int64 => 64,
            _ => 0,
        };

    /// <summary>
    /// Returns the neutral element of the given operation and type: 0 for an
    /// addition (-0.0 for floats), an or and an exclusive or, 1 for a
    /// multiplication, all bits set for an and, the largest value of the type
    /// for a minimum and the smallest for a maximum, or null if the operation
    /// has none for the type.
    /// </summary>
    public static PrimitiveValueBox? Get(
        BinaryArithmeticKind operation,
        BasicValueType type,
        bool isUnsigned)
    {
        if (type is BasicValueType.Float16 or BasicValueType.Float32 or
            BasicValueType.Float64)
        {
            double? value = operation switch
            {
                BinaryArithmeticKind.Add => -0.0,
                BinaryArithmeticKind.Mul => 1.0,
                BinaryArithmeticKind.Min => double.PositiveInfinity,
                BinaryArithmeticKind.Max => double.NegativeInfinity,
                _ => null,
            };
            return value is not double neutral
                ? null
                : new PrimitiveValueBox(type, type switch
                {
                    BasicValueType.Float16 =>
                        BitConverter.HalfToUInt16Bits((Half)neutral),
                    BasicValueType.Float32 =>
                        BitConverter.SingleToInt32Bits((float)neutral),
                    _ => BitConverter.DoubleToInt64Bits(neutral),
                });
        }

        int bits = GetIntBits(type);
        if (bits == 0 || bits == 1 && operation is
            BinaryArithmeticKind.Add or BinaryArithmeticKind.Mul)
        {
            return null;
        }
        // Raw values are sign-extended to long, and a bool is unsigned
        long largest = bits == 1 ? 1 : long.MaxValue >> (64 - bits);
        long? raw = operation switch
        {
            BinaryArithmeticKind.Add or BinaryArithmeticKind.Or or
                BinaryArithmeticKind.Xor => 0,
            BinaryArithmeticKind.Mul => 1,
            BinaryArithmeticKind.And => bits == 1 ? 1 : -1,
            BinaryArithmeticKind.Min => isUnsigned && bits > 1 ? -1 : largest,
            BinaryArithmeticKind.Max => isUnsigned || bits == 1 ? 0 : ~largest,
            _ => null,
        };
        return raw is long rawValue ? new PrimitiveValueBox(type, rawValue) : null;
    }

    /// <summary>
    /// Returns true if the given identity is a constant that is the neutral
    /// element of the given operation and type (either zero for a float
    /// addition), as a collective that applies it once to its result can then
    /// leave it out.
    /// </summary>
    public static bool IsNeutral(
        Value identity,
        BinaryArithmeticKind operation,
        BasicValueType type,
        bool isUnsigned)
    {
        if (identity is not PrimitiveValue value ||
            Get(operation, type, isUnsigned) is not
                PrimitiveValueBox neutral)
        {
            return false;
        }
        int shift = 64 - GetIntBits(neutral.BasicValueType);
        return neutral.BasicValueType switch
        {
            // Compares -0.0 and +0.0 as equal
            BasicValueType.Float16 => value.Float16Value == neutral.Float16Value,
            BasicValueType.Float32 => value.Float32Value == neutral.Float32Value,
            BasicValueType.Float64 => value.Float64Value == neutral.Float64Value,
            BasicValueType.Int1 => value.Int1Value == neutral.Int1Value,
            _ => value.RawValue << shift == neutral.RawValue << shift,
        };
    }
}
