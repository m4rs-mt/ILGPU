// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Convert.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Resources;
using ILGPU.Util;
using ILGPUC.IR.ModuleValues;
using ILGPUC.Util;
using System;
using System.Diagnostics.CodeAnalysis;

namespace ILGPUC.IR.PureValues.Construction;

partial class PureValueBuilder
{
    /// <summary>
    /// Creates a convert operation to a 32bit integer.
    /// </summary>
    /// <param name="location">The current location.</param>
    /// <param name="node">The operand.</param>
    /// <returns>A node that represents the convert operation.</returns>
    [return: NotNullIfNotNull(nameof(node))]
    public Value? CreateConvertToInt32(Location location, Value? node) =>
        CreateConvert(location, node, BasicValueType.Int32);

    /// <summary>
    /// Creates a convert operation to a 64bit integer.
    /// </summary>
    /// <param name="location">The current location.</param>
    /// <param name="node">The operand.</param>
    /// <returns>A node that represents the convert operation.</returns>
    [return: NotNullIfNotNull(nameof(node))]
    public Value? CreateConvertToInt64(Location location, Value? node) =>
        CreateConvert(location, node, BasicValueType.Int64);

    /// <summary>
    /// Creates a convert operation.
    /// </summary>
    /// <param name="location">The current location.</param>
    /// <param name="node">The operand.</param>
    /// <param name="basicValueType">The target basic value type.</param>
    /// <returns>A node that represents the convert operation.</returns>
    [return: NotNullIfNotNull(nameof(node))]
    public Value? CreateConvert(
        Location location,
        Value? node,
        BasicValueType basicValueType) =>
        CreateConvert(
            location,
            node,
            ModuleBuilder.GetPrimitiveType(basicValueType));

    /// <summary>
    /// Creates a convert operation.
    /// </summary>
    /// <param name="location">The current location.</param>
    /// <param name="node">The operand.</param>
    /// <param name="targetType">The target type.</param>
    /// <returns>A node that represents the convert operation.</returns>
    [return: NotNullIfNotNull(nameof(node))]
    public Value? CreateConvert(
        Location location,
        Value? node,
        TypeValue targetType) =>
        CreateConvert(
            location,
            node,
            targetType,
            ConvertFlags.None);

    /// <summary>
    /// Creates a convert operation.
    /// </summary>
    /// <param name="location">The current location.</param>
    /// <param name="node">The operand.</param>
    /// <param name="targetType">The target type.</param>
    /// <param name="flags">Operation flags.</param>
    /// <returns>A node that represents the convert operation.</returns>
    [return: NotNullIfNotNull(nameof(node))]
    public Value? CreateConvert(
        Location location,
        Value? node,
        TypeValue targetType,
        ConvertFlags flags)
    {
        // Check for identity conversions
        if (node is null || node.Type.Equals(targetType))
            return node;

        // Native integers are pointers: floating-point values convert to and from
        // them through the integer of the native size, with the signedness of the
        // flags, such as in the conversions between Half and nint or nuint
        if (targetType is PointerType { ElementType: VoidType } &&
            node.Type is PrimitiveType &&
            node.BasicValueType.IsFloat())
        {
            return CreateIntAsPointerCast(
                location,
                CreateConvert(
                    location,
                    node,
                    ModuleBuilder.IntPointerType,
                    flags));
        }
        if (node.Type is PointerType && targetType is PrimitiveType)
        {
            return CreateConvert(
                location,
                CreatePointerAsIntCast(
                    location,
                    node,
                    ModuleBuilder.IntPointerType.BasicValueType),
                targetType,
                flags);
        }

        // Check for int to pointer casts
        if (targetType is PointerType pointerType && pointerType.ElementType is VoidType)
        {
            return CreateIntAsPointerCast(
                location,
                node);
        }

        location.Assert(targetType.BasicValueType != BasicValueType.None);
        if (!(targetType is PrimitiveType targetPrimitiveType))
        {
            throw location.GetNotSupportedException(
                ErrorMessages.NotSupportedConversion,
                TypeDisplay.Format(node.Type),
                TypeDisplay.Format(targetType));
        }

        bool isSourceUnsigned = (flags & ConvertFlags.SourceUnsigned) ==
            ConvertFlags.SourceUnsigned;
        bool isTargetUnsigned = (flags & ConvertFlags.TargetUnsigned) ==
            ConvertFlags.TargetUnsigned;

        // Match nested conversions
        if (node is ConvertValue convert)
        {
            var canSimplify = false;
            var sourceBasicType = convert.BasicValueType;
            var targetBasicType = targetPrimitiveType.BasicValueType;

            // Zero-extending an 8 or 16-bit integer of a signed conversion extends
            // its bits with zeros: the evaluation stack holds sbyte and short
            // values sign-extended to 32 bits, so this reads a value of an unsigned
            // type, such as a byte loaded after a signed truncation stored it or
            // returned it. Neither the signedness of the inner conversion nor a
            // single conversion of the inner value does this. Zero-extending a
            // sign extension, such as in (ulong)(uint) of a short, extends the
            // result of the inner conversion with zeros as well.
            if (isSourceUnsigned &&
                targetBasicType.IsInt() &&
                sourceBasicType.IsInt() &&
                convert.Value.BasicValueType.IsInt() &&
                sourceBasicType < targetBasicType)
            {
                if (sourceBasicType < BasicValueType.Int32 &&
                    !convert.IsResultUnsigned)
                {
                    return Append(new ConvertValue(
                        GetInitializer(location),
                        node,
                        targetType,
                        flags));
                }
                if (!convert.IsSourceUnsigned &&
                    convert.Value.BasicValueType < sourceBasicType)
                {
                    return Append(new ConvertValue(
                        GetInitializer(location),
                        node,
                        targetType,
                        flags));
                }
            }

            if (sourceBasicType == targetBasicType)
            {
                // The target conversion is the same basic type as the existing
                // conversion. This indicates a sign change, because we have
                // already handled identity conversions.
                location.Assert(convert.TargetType !=
                    targetBasicType.GetArithmeticBasicValueType(isTargetUnsigned));
                canSimplify = true;
            }
            else if (targetBasicType.IsInt() && sourceBasicType.IsInt())
            {
                // The target conversion and existing conversion are integer types,
                // but different sizes, attempt to consolidate them.
                //
                // If the existing conversion converts the inner type into a
                // larger type, we can simplify this into a single conversion
                // - it does not matter if the target conversion makes it larger,
                // smaller or the same integer size.
                //
                // Otherwise, if the existing conversion converts the inner type
                // into a smaller (and truncated) type, normally, we could not
                // simplify this. However, if the target conversion is making the
                // inner type even smaller, this can be simplified because we
                // are truncating in one hit.
                var innerBasicType = convert.Value.BasicValueType;
                canSimplify = innerBasicType < sourceBasicType ||
                    innerBasicType > sourceBasicType &&
                    targetBasicType < sourceBasicType;

                // Folding into an inner conversion of the target type returns
                // that conversion, which keeps its signedness: (sbyte)(byte)x
                // would stay unsigned and (byte)(sbyte)x signed. Truncating the
                // extension back to the size of the inner conversion yields its
                // bits, which converting its integer operand again yields with
                // the requested signedness, such as for a byte value stored with
                // stind.i1. The bits of float conversions depend on it.
                if (canSimplify &&
                    innerBasicType == targetBasicType &&
                    convert.Value is ConvertValue innerConvert &&
                    innerConvert.IsResultUnsigned != isTargetUnsigned)
                {
                    if (innerConvert.Value.BasicValueType.IsInt())
                    {
                        return CreateConvert(
                            location,
                            innerConvert.Value,
                            targetType,
                            innerConvert.Flags & ConvertFlags.SourceUnsigned |
                            flags & ~ConvertFlags.SourceUnsigned);
                    }
                    canSimplify = false;
                }

                // A sign extension to a small unsigned type, such as (ushort) of
                // an sbyte, extends further with zeros (see below), which no single
                // conversion of the inner value does
                if (canSimplify &&
                    innerBasicType.IsInt() &&
                    innerBasicType < sourceBasicType &&
                    sourceBasicType < BasicValueType.Int32 &&
                    targetBasicType > sourceBasicType &&
                    convert.IsResultUnsigned &&
                    !convert.IsSourceUnsigned)
                {
                    canSimplify = false;
                }
            }
            else if (
                sourceBasicType == BasicValueType.Float64 &&
                targetBasicType == BasicValueType.Float32)
            {
                // Integers of up to 32 bits convert to double exactly, so
                // rounding the double to float equals a direct conversion.
                var innerBasicType = convert.Value.BasicValueType;
                canSimplify = innerBasicType.IsInt() &&
                    innerBasicType <= BasicValueType.Int32;
            }

            // A simplified conversion reads the operand of the existing
            // conversion, which extends it with the existing source signedness.
            // Otherwise, it reads the result of the existing conversion. Integers
            // of 32 and 64 bits are read as the instruction says, such as conv.i8
            // of a uint reinterpreted as int. Smaller integers and floats are read
            // with the signedness of their type, which is unsigned only if the
            // existing conversion's target type is: a truncation that read its
            // source as unsigned, such as (sbyte) of a ushort, yields a signed
            // value.
            var sourceFlags = canSimplify
                ? convert.Flags & ConvertFlags.SourceUnsigned
                : sourceBasicType.IsInt() && sourceBasicType >= BasicValueType.Int32
                    ? flags & ConvertFlags.SourceUnsigned
                    : convert.IsResultUnsigned
                        ? ConvertFlags.SourceUnsigned
                        : ConvertFlags.None;
            ConvertFlags newFlags =
                sourceFlags |
                flags & ~ConvertFlags.SourceUnsigned;
            if (canSimplify)
            {
                return CreateConvert(
                    location,
                    convert.Value,
                    targetType,
                    newFlags);
            }

            // The new conversion still reads the result of the existing one, so
            // it keeps its own source signedness: the type of the result is not
            // tracked by the IR, and a narrowing to 8 or 16 bits, such as the one
            // that restores the type of a lowered warp reduction of bytes, does
            // not know whether the value is read as unsigned afterwards.
            return Append(new ConvertValue(
                GetInitializer(location),
                node,
                targetType,
                newFlags | flags & ConvertFlags.SourceUnsigned));
        }

        // Match X to bool
        if (targetPrimitiveType.IsBool)
        {
            return CreateCompare(
                location,
                node,
                CreatePrimitiveValue(
                    location,
                    node.BasicValueType,
                    0),
                CompareKind.NotEqual).AsNotNull();
        }
        // Match bool to X
        else if (node.BasicValueType == BasicValueType.Int1)
        {
            return CreatePredicate(
                location,
                node,
                CreateBoolAs(location, targetPrimitiveType.BasicValueType, true),
                CreateBoolAs(location, targetPrimitiveType.BasicValueType, false))
                .AsNotNull();
        }


        // Match primitive types
        if (node is PrimitiveValue value)
        {
            var targetBasicValueType = targetType.BasicValueType;

            switch (value.BasicValueType)
            {
                case BasicValueType.Int1:
                    return CreateBoolAs(
                        location,
                        targetBasicValueType,
                        value.Int1Value);
                case BasicValueType.Int8:
                case BasicValueType.Int16:
                case BasicValueType.Int32:
                case BasicValueType.Int64:
                    switch (targetBasicValueType)
                    {
                        case BasicValueType.Float16:
                            return isSourceUnsigned
                                ? CreatePrimitiveValue(
                                    location,
                                    (Half)value.UInt64Value)
                                : CreatePrimitiveValue(
                                    location,
                                    (Half)value.Int64Value);
                        case BasicValueType.Float32:
                            return isSourceUnsigned
                                ? CreatePrimitiveValue(
                                    location,
                                    Convert.ToSingle(value.UInt64Value))
                                : CreatePrimitiveValue(
                                    location,
                                    Convert.ToSingle(value.Int64Value));
                        case BasicValueType.Float64:
                            return isSourceUnsigned
                                ? CreatePrimitiveValue(
                                    location,
                                    Convert.ToDouble(value.UInt64Value))
                                : CreatePrimitiveValue(
                                    location,
                                    Convert.ToDouble(value.Int64Value));
                        default:
                            var rawValue = value.BasicValueType switch
                            {
                                BasicValueType.Int8 => isSourceUnsigned
                                    ? (long)value.UInt8Value
                                    : value.Int8Value,
                                BasicValueType.Int16 => isSourceUnsigned
                                    ? (long)value.UInt16Value
                                    : value.Int16Value,
                                BasicValueType.Int32 => isSourceUnsigned
                                    ? (long)value.UInt32Value
                                    : value.Int32Value,
                                BasicValueType.Int64 => isSourceUnsigned
                                    ? (long)value.UInt64Value
                                    : value.Int64Value,
                                _ => throw location.GetNotSupportedException(
                                    ErrorMessages.NotSupportedConversion,
                                    TypeDisplay.Format(value.BasicValueType),
                                    TypeDisplay.Format(targetBasicValueType))
                            };
                            return CreatePrimitiveValue(
                                location,
                                targetBasicValueType,
                                rawValue);
                    }
                case BasicValueType.Float16:
                    switch (targetBasicValueType)
                    {
                        case BasicValueType.Int1:
                            return CreatePrimitiveValue(
                                location,
                                targetBasicValueType,
                                value.Float16Value == Half.Zero ? 0 : 1);
                        case BasicValueType.Int8:
                        case BasicValueType.Int16:
                        case BasicValueType.Int32:
                        case BasicValueType.Int64:
                            return isTargetUnsigned
                                ? CreatePrimitiveValue(
                                    location,
                                    targetBasicValueType,
                                    (long)(ulong)value.Float16Value)
                                : CreatePrimitiveValue(
                                    location,
                                    targetBasicValueType,
                                    (long)value.Float16Value);
                        case BasicValueType.Float32:
                            return CreatePrimitiveValue(
                                location,
                                (float)value.Float16Value);
                        case BasicValueType.Float64:
                            return CreatePrimitiveValue(
                                location,
                                (double)value.Float16Value);
                    }
                    throw location.GetNotSupportedException(
                        ErrorMessages.NotSupportedConversion,
                        TypeDisplay.Format(value.BasicValueType),
                        TypeDisplay.Format(targetBasicValueType));
                case BasicValueType.Float32:
                    switch (targetBasicValueType)
                    {
                        case BasicValueType.Int1:
                            return CreatePrimitiveValue(
                                location,
                                targetBasicValueType,
                                value.Float32Value != 0.0f ? 1 : 0);
                        case BasicValueType.Int8:
                        case BasicValueType.Int16:
                        case BasicValueType.Int32:
                        case BasicValueType.Int64:
                            return isTargetUnsigned
                                ? CreatePrimitiveValue(
                                    location,
                                    targetBasicValueType,
                                    (long)(ulong)value.Float32Value)
                                : CreatePrimitiveValue(
                                    location,
                                    targetBasicValueType,
                                    (long)value.Float32Value);
                        case BasicValueType.Float16:
                            return CreatePrimitiveValue(
                                location,
                                (Half)value.Float32Value);
                        case BasicValueType.Float64:
                            return CreatePrimitiveValue(
                                location,
                                (double)value.Float32Value);
                    }
                    throw location.GetNotSupportedException(
                        ErrorMessages.NotSupportedConversion,
                        TypeDisplay.Format(value.BasicValueType),
                        TypeDisplay.Format(targetBasicValueType));
                case BasicValueType.Float64:
                    switch (targetBasicValueType)
                    {
                        case BasicValueType.Int1:
                        case BasicValueType.Int8:
                        case BasicValueType.Int16:
                        case BasicValueType.Int32:
                        case BasicValueType.Int64:
                            return isTargetUnsigned
                                ? CreatePrimitiveValue(
                                    location,
                                    targetBasicValueType,
                                    (long)(ulong)value.Float64Value)
                                : CreatePrimitiveValue(
                                    location,
                                    targetBasicValueType,
                                    (long)value.Float64Value);
                        case BasicValueType.Float16:
                            return CreatePrimitiveValue(
                                location,
                                (Half)value.Float64Value);
                        case BasicValueType.Float32:
                            return CreatePrimitiveValue(
                                location,
                                (float)value.Float64Value);
                    }
                    throw location.GetNotSupportedException(
                        ErrorMessages.NotSupportedConversion,
                        TypeDisplay.Format(value.BasicValueType),
                        TypeDisplay.Format(targetBasicValueType));
                default:
                    throw location.GetNotSupportedException(
                        ErrorMessages.NotSupportedConversion,
                        TypeDisplay.Format(value.Type),
                        TypeDisplay.Format(targetType));
            }
        }

        return Append(new ConvertValue(
            GetInitializer(location),
            node,
            targetType,
            flags));
    }

    /// <summary>
    /// Creates the given bool as a primitive value of the given type: 1 or 0 for
    /// integers and 1.0 or 0.0 for floats.
    /// </summary>
    /// <param name="location">The current location.</param>
    /// <param name="type">The target basic value type.</param>
    /// <param name="value">The bool value.</param>
    /// <returns>The created primitive value.</returns>
    private PrimitiveValue CreateBoolAs(
        Location location,
        BasicValueType type,
        bool value) =>
        type switch
        {
            BasicValueType.Float16 => CreatePrimitiveValue(
                location,
                value ? Half.One : Half.Zero),
            BasicValueType.Float32 => CreatePrimitiveValue(
                location,
                Convert.ToSingle(value)),
            BasicValueType.Float64 => CreatePrimitiveValue(
                location,
                Convert.ToDouble(value)),
            _ => CreatePrimitiveValue(location, type, value ? 1 : 0),
        };
}
