// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2018-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Convert.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Resources;
using ILGPU.Util;
using ILGPUC.IR;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.Util;
using System;

namespace ILGPUC.Frontend;

partial class CodeGenerator
{
    /// <summary>
    /// Realizes a convert instruction.
    /// </summary>
    /// <remarks>
    /// The checked forms (<c>conv.ovf.*</c>) convert like the unchecked ones: kernels
    /// do not check for overflow.
    /// </remarks>
    /// <param name="targetType">The target type.</param>
    /// <param name="instructionFlags">The instruction flags.</param>
    private void MakeConvert(Type targetType, ILInstructionFlags instructionFlags)
    {
        var value = Block.Pop();
        if (targetType == typeof(sbyte) || targetType == typeof(short))
        {
            MakeSignedNarrowing(value, targetType, instructionFlags);
            return;
        }
        var convertFlags = ConvertFlags.None;
        if (instructionFlags.HasFlags(ILInstructionFlags.Unsigned))
            convertFlags |= ConvertFlags.SourceUnsigned;
        bool isTargetUnsigned = targetType.IsUnsignedInt();
        if (isTargetUnsigned)
        {
            // conv.u* reads its source as unsigned, while the checked forms read
            // it as signed unless they are .un forms. Kernels do not check for
            // overflow, so (ulong) of a negative int extends it with its sign, like
            // the unchecked cast in C#
            if (!instructionFlags.HasFlags(ILInstructionFlags.Overflow))
                convertFlags |= ConvertFlags.SourceUnsigned;
            convertFlags |= ConvertFlags.TargetUnsigned;
        }
        var targetTypeNode = ModuleBuilder.CreateType(targetType);
        var conversion = CreateConversion(
            value,
            targetTypeNode,
            convertFlags);

        // The evaluation stack holds byte and ushort values zero-extended to 32
        // bits, as loads of them do: uses of 8 and 16-bit values on the stack
        // extend them with their signs, and conversions to the same size, such as
        // from sbyte to byte, keep the signed value
        Block.Push(isTargetUnsigned
            ? LoadOntoEvaluationStack(conversion, ConvertFlags.TargetUnsigned)
            : conversion);
    }

    /// <summary>
    /// Realizes a conversion to sbyte or short (conv.i1, conv.i2 and their checked
    /// forms).
    /// </summary>
    /// <param name="value">The value to convert.</param>
    /// <param name="targetType">The target type.</param>
    /// <param name="instructionFlags">The instruction flags.</param>
    private void MakeSignedNarrowing(
        Value value,
        Type targetType,
        ILInstructionFlags instructionFlags)
    {
        // Values narrowed to byte or ushort before are read as the 32-bit
        // integers they stand for, so that narrowing them again, such as in
        // (sbyte)(byte)x, reinterprets their bits instead of keeping them unsigned
        if (value.BasicValueType is BasicValueType.Int8 or BasicValueType.Int16)
        {
            value = CreateConversion(
                value,
                ModuleBuilder.GetPrimitiveType(BasicValueType.Int32),
                ConvertFlags.None);
        }
        var conversion = CreateConversion(
            value,
            ModuleBuilder.CreateType(targetType),
            instructionFlags.HasFlags(ILInstructionFlags.Unsigned)
                ? ConvertFlags.SourceUnsigned
                : ConvertFlags.None);

        // The evaluation stack holds sbyte and short values sign-extended to 32
        // bits, as loads of them do, so that unsigned uses, such as (uint)(sbyte)x
        // or (sbyte)x >>> 1, read the signed value
        Block.Push(LoadOntoEvaluationStack(conversion, ConvertFlags.None));
    }

    /// <summary>
    /// Coverts the given value to the target type.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="targetType">The target type.</param>
    /// <param name="flags">
    /// True, if the comparison should be forced to be unsigned.
    /// </param>
    public Value CreateConversion(Value value, TypeValue targetType, ConvertFlags flags)
    {
        // The null reference of ldnull becomes the null array, such as a null
        // array stored to a local or passed to a parameter
        if (targetType is ArrayType && value is NullValue)
            return Builder.CreateNull(Location, targetType);

        if (value.Type is AddressSpaceType)
        {
            // Native integers are pointers: conversions to other primitive
            // types convert their integer values
            if (value.Type is PointerType && targetType is PrimitiveType)
            {
                var integer = Builder.CreatePointerAsIntCast(
                    Location,
                    value,
                    ModuleBuilder.IntPointerType.BasicValueType);
                return Builder.CreateConvert(Location, integer, targetType, flags);
            }
            if (targetType is not AddressSpaceType otherType)
            {
                throw Location.GetNotSupportedException(
                    ErrorMessages.NotSupportedConversion,
                    value.Type,
                    targetType);
            }

            var source = value;
            value = Builder.CreateAddressSpaceCast(
                Location,
                value,
                otherType.AddressSpace);
            value = otherType is ViewType
                ? Builder.CreateViewCast(
                    Location,
                    value,
                    otherType.ElementType)
                : Builder.CreatePointerCast(
                    Location,
                    value,
                    otherType.ElementType);

            // Delegate handles keep their targets when they are converted, such
            // as when they are passed to a parameter of a delegate type
            if (value != source && source.Type is PointerType)
                _delegateAliases[value] = source;
            return value;
        }
        else if (
            targetType is PointerType { ElementType: VoidType } &&
            value.Type is PrimitiveType)
        {
            // Floating-point values convert through the integer of the native
            // size: conv.i truncates them to a signed and conv.u to an unsigned
            // integer, like conv.i8 and conv.u8
            if (value.BasicValueType.IsFloat())
            {
                if ((flags & ConvertFlags.SourceUnsigned) != ConvertFlags.None)
                    flags |= ConvertFlags.TargetUnsigned;
                return Builder.CreateConvert(Location, value, targetType, flags);
            }

            // Integer casts to pointers extend integers with their signs, while
            // conv.u extends them with zeros, which differs for negative values
            if ((flags & ConvertFlags.SourceUnsigned) != ConvertFlags.None &&
                value.BasicValueType < ModuleBuilder.IntPointerType.BasicValueType &&
                value is not PrimitiveValue { Int64Value: >= 0 })
            {
                value = Builder.CreateConvert(
                    Location,
                    value,
                    ModuleBuilder.IntPointerType,
                    flags);
            }
            return Builder.CreateIntAsPointerCast(Location, value);
        }
        else if (
            targetType is PointerType targetPointerType &&
            targetPointerType.ElementType is KindType)
        {
            // Must be a reflection array call
            // FIXME: note that we have to update this spot once we add support
            // for class types
            Location.Assert(value.Type is StructureType);
            return value;
        }
        return Builder.CreateConvert(
            Location,
            value,
            targetType,
            flags);
    }
}
