// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2018-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Compare.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Util;
using ILGPUC.IR;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;

namespace ILGPUC.Frontend;

partial class CodeGenerator
{
    /// <summary>
    /// Realizes a compare instruction of the given type.
    /// </summary>
    /// <param name="compareKind">The comparison kind.</param>
    /// <param name="instructionFlags">The instruction flags.</param>
    private void MakeCompare(
        CompareKind compareKind,
        ILInstructionFlags instructionFlags)
    {
        var value = CreateCompare(compareKind, instructionFlags);
        Block.Push(value);
    }

    /// <summary>
    /// Creates a compare instruction of the given type.
    /// </summary>
    /// <param name="compareKind">The comparison kind.</param>
    /// <param name="instructionFlags">The instruction flags.</param>
    private Value CreateCompare(
        CompareKind compareKind,
        ILInstructionFlags instructionFlags)
    {
        var compareFlags = CompareFlags.None;
        if (instructionFlags.HasFlags(ILInstructionFlags.Unsigned))
            compareFlags |= CompareFlags.UnsignedOrUnordered;
        return CreateCompare(compareKind, compareFlags);
    }

    /// <summary>
    /// Creates a compare instruction of the given type.
    /// </summary>
    /// <param name="compareKind">The comparison kind.</param>
    /// <param name="flags">The comparison flags.</param>
    private Value CreateCompare(CompareKind compareKind, CompareFlags flags)
    {
        var right = Block.PopCompareValue(Location, ConvertFlags.None);
        var left = Block.PopCompareValue(Location, ConvertFlags.None);
        VerifyNoDelegateComparison(left, right);
        return CreateCompare(
            left,
            right,
            compareKind,
            flags);
    }

    /// <summary>
    /// Creates a compare instruction of the given type.
    /// </summary>
    /// <param name="left">The left operand.</param>
    /// <param name="right">The right operand.</param>
    /// <param name="compareKind">The comparison kind.</param>
    /// <param name="flags">The comparison flags.</param>
    internal Value CreateCompare(
        Value left,
        Value right,
        CompareKind compareKind,
        CompareFlags flags)
    {
        if (TryCreateNullableBoxCompare(left, right, compareKind) is Value test)
            return test;
        if (TryFoldReferenceCompare(left, right, compareKind, out bool constant))
            return Builder.CreatePrimitiveValue(Location, constant);
        if (left.Type is ArrayType || right.Type is ArrayType)
            return CreateArrayCompare(left, right, compareKind, flags);

        var convertFlags = ConvertFlags.None;
        if ((flags & CompareFlags.UnsignedOrUnordered) ==
            CompareFlags.UnsignedOrUnordered)
        {
            convertFlags = ConvertFlags.SourceUnsigned;
        }
        if (IsNativeIntegerCompare(left, right, compareKind, flags))
        {
            var nativeIntType = ModuleBuilder.IntPointerType;
            left = CreateConversion(left, nativeIntType, convertFlags);
            right = CreateConversion(right, nativeIntType, convertFlags);
        }
        if (IsBoolIntegerCompare(left, right))
            left = CreateConversion(left, right.Type, convertFlags);
        if (IsOrderedBoolCompare(left, right, compareKind))
        {
            // Bools compare as the integers 0 and 1 in IL: ordered comparisons
            // of two bools must not be signed comparisons of single bits, for
            // which true would be -1, and are not supported by all backends
            var intType = ModuleBuilder.GetPrimitiveType(BasicValueType.Int32);
            left = CreateConversion(left, intType, ConvertFlags.SourceUnsigned);
            right = CreateConversion(right, intType, ConvertFlags.SourceUnsigned);
        }
        right = CreateConversion(right, left.Type, convertFlags);
        left = CreateConversion(left, right.Type, convertFlags);
        Location.Assert(left.BasicValueType == right.BasicValueType);
        return Builder.CreateCompare(
            Location,
            left,
            right,
            compareKind,
            flags).ThrowIfNull();
    }

    /// <summary>
    /// Returns true if the given comparison compares a bool on the left with an
    /// integer other than the constants 0 and 1 on the right, such as
    /// <c>(flag ? 1 : 0) &lt; 2</c>, which optimized IL compares as
    /// <c>ldarg flag; ldc.i4.0; cgt.un; ldc.i4.2; clt</c>. IL compares bools as the
    /// integers 0 and 1, so the bool has to become an integer: converting the
    /// integer to a bool instead (x != 0) changes the result for all other
    /// integers. Bools on the right become integers anyway.
    /// </summary>
    /// <param name="left">The left operand.</param>
    /// <param name="right">The right operand.</param>
    /// <returns>True if the bool on the left has to become an integer.</returns>
    private static bool IsBoolIntegerCompare(Value left, Value right) =>
        left.BasicValueType == BasicValueType.Int1 &&
        right.BasicValueType is
            BasicValueType.Int8 or
            BasicValueType.Int16 or
            BasicValueType.Int32 or
            BasicValueType.Int64 &&
        right is not PrimitiveValue { RawValue: 0 or 1 };

    /// <summary>
    /// Returns true if the given comparison orders two bools, such as
    /// <c>(a ? 1 : 0) &lt; (b ? 1 : 0)</c>.
    /// </summary>
    /// <param name="left">The left operand.</param>
    /// <param name="right">The right operand.</param>
    /// <param name="compareKind">The comparison kind.</param>
    /// <returns>True if two bools are ordered.</returns>
    private static bool IsOrderedBoolCompare(
        Value left,
        Value right,
        CompareKind compareKind) =>
        left.BasicValueType == BasicValueType.Int1 &&
        right.BasicValueType == BasicValueType.Int1 &&
        compareKind is not (CompareKind.Equal or CompareKind.NotEqual);

    /// <summary>
    /// Returns true if the given comparison compares native integers, which are
    /// pointers in the IR, by their integer values: comparisons of pointers with
    /// integers and signed comparisons, which pointers never use.
    /// </summary>
    /// <param name="left">The left operand.</param>
    /// <param name="right">The right operand.</param>
    /// <param name="compareKind">The comparison kind.</param>
    /// <param name="flags">The comparison flags.</param>
    /// <returns>True if the comparison compares integer values.</returns>
    private static bool IsNativeIntegerCompare(
        Value left,
        Value right,
        CompareKind compareKind,
        CompareFlags flags)
    {
        if (left.Type is not PointerType && right.Type is not PointerType)
            return false;
        return left.Type is PrimitiveType || right.Type is PrimitiveType ||
            IsIntegerPointer(left) || IsIntegerPointer(right) ||
            (flags & CompareFlags.UnsignedOrUnordered) == CompareFlags.None &&
            compareKind != CompareKind.Equal &&
            compareKind != CompareKind.NotEqual;
    }

    /// <summary>
    /// Returns true if the given value is an integer other than zero cast to a
    /// pointer: zeros cast to pointers are null pointers, which pointers compare
    /// with as pointers.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>True if the value is an integer cast to a pointer.</returns>
    private static bool IsIntegerPointer(Value value) =>
        value is IntAsPointerCast { Source: not PrimitiveValue { Int64Value: 0 } };

    /// <summary>
    /// Creates comparisons of boxed <c>Nullable&lt;T&gt;</c> values with null,
    /// such as <c>box !!T; ldnull; ceq</c> of <c>value is null</c> in generic
    /// code: the reference is null exactly if the value has no value, so the
    /// comparison tests the <c>hasValue</c> field of the value.
    /// </summary>
    /// <param name="left">The left operand.</param>
    /// <param name="right">The right operand.</param>
    /// <param name="compareKind">The comparison kind.</param>
    /// <returns>The comparison, or null if it compares other values.</returns>
    private Value? TryCreateNullableBoxCompare(
        Value left,
        Value right,
        CompareKind compareKind)
    {
        Value hasValue;
        if (_boxedNullables.TryGetValue(left, out var boxed) && right is NullValue)
        {
            hasValue = boxed.HasValue;
        }
        else if (_boxedNullables.TryGetValue(right, out boxed) && left is NullValue)
        {
            // Compare the reference with null in the order of the operands
            hasValue = boxed.HasValue;
            compareKind = compareKind switch
            {
                CompareKind.GreaterThan => CompareKind.LessThan,
                CompareKind.GreaterEqual => CompareKind.LessEqual,
                CompareKind.LessThan => CompareKind.GreaterThan,
                CompareKind.LessEqual => CompareKind.GreaterEqual,
                _ => compareKind,
            };
        }
        else
        {
            return null;
        }

        // Compare references as addresses: null is 0, and the reference is
        // greater than 0 exactly if the value has a value
        return compareKind switch
        {
            CompareKind.NotEqual or CompareKind.GreaterThan => hasValue,
            CompareKind.GreaterEqual => Builder.CreatePrimitiveValue(Location, true),
            CompareKind.LessThan => Builder.CreatePrimitiveValue(Location, false),
            _ => Builder.CreateCompare(
                Location,
                hasValue,
                Builder.CreatePrimitiveValue(Location, false),
                CompareKind.Equal,
                CompareFlags.None).ThrowIfNull(),
        };
    }

    /// <summary>
    /// Folds comparisons of boxed values with null, such as the
    /// <c>isinst; ldnull; cgt.un</c> sequence of a type test in Debug builds: a
    /// boxed value is never null.
    /// </summary>
    /// <param name="left">The left operand.</param>
    /// <param name="right">The right operand.</param>
    /// <param name="compareKind">The comparison kind.</param>
    /// <param name="result">The result, if folded.</param>
    /// <returns>True if the comparison was folded.</returns>
    private bool TryFoldReferenceCompare(
        Value left,
        Value right,
        CompareKind compareKind,
        out bool result)
    {
        result = false;
        bool leftBoxed = _boxedTypes.ContainsKey(left);
        bool rightBoxed = _boxedTypes.ContainsKey(right);
        bool leftKnown = leftBoxed || left is NullValue;
        bool rightKnown = rightBoxed || right is NullValue;
        if (!leftKnown || !rightKnown || !leftBoxed && !rightBoxed)
            return false;

        // Two boxes are the same object only if they come from the same box
        // instruction; their order as addresses is unknown
        if (leftBoxed && rightBoxed)
        {
            if (compareKind is not (CompareKind.Equal or CompareKind.NotEqual))
                return false;
            result = (left == right) == (compareKind == CompareKind.Equal);
            return true;
        }

        // Compare references as addresses: null is 0, a boxed value is not
        int leftAddress = leftBoxed ? 1 : 0;
        int rightAddress = rightBoxed ? 1 : 0;
        result = compareKind switch
        {
            CompareKind.Equal => leftAddress == rightAddress,
            CompareKind.NotEqual => leftAddress != rightAddress,
            CompareKind.GreaterThan => leftAddress > rightAddress,
            CompareKind.GreaterEqual => leftAddress >= rightAddress,
            CompareKind.LessThan => leftAddress < rightAddress,
            _ => leftAddress <= rightAddress,
        };
        return true;
    }
}
