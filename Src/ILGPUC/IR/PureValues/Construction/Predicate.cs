// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Predicate.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Util;
using ILGPUC.IR.ModuleValues;

namespace ILGPUC.IR.PureValues.Construction;

partial class PureValueBuilder
{
    /// <summary>
    /// Creates a conditional if predicate.
    /// </summary>
    /// <param name="location">The current location.</param>
    /// <param name="condition">The condition.</param>
    /// <param name="trueValue">The true value.</param>
    /// <param name="falseValue">The false value.</param>
    /// <returns>A node that represents the predicate operation.</returns>
    public Value? CreatePredicate(
        Location location,
        Value? condition,
        Value? trueValue,
        Value? falseValue)
    {
        if (condition is null || trueValue is null) return falseValue;
        if (trueValue == falseValue || falseValue is null) return trueValue;

        location.Assert(condition.Type.BasicValueType == BasicValueType.Int1);

        if (!trueValue.Type.Equals(falseValue.Type))
        {
            if (trueValue.Type is PointerType truePointerType &&
                falseValue.Type is PointerType falsePointerType &&
                truePointerType.ElementType.Equals(falsePointerType.ElementType) &&
                (trueValue is NullValue || falseValue is NullValue))
            {
                // A null pointer is null in every address space, such as the
                // null arm of the pointer of a fixed statement on an array
                if (falseValue is NullValue)
                    falseValue = CreateNull(location, truePointerType);
                else
                    trueValue = CreateNull(location, falsePointerType);
            }
            else if (trueValue.Type is PointerType { ElementType: AddressSpaceType } &&
                falseValue.Type is PointerType { ElementType: AddressSpaceType })
            {
                // Pointers to pointers or views whose pointees differ in address
                // spaces are selected as pointers to generic pointees, like the
                // pointers held in structures: casting the false arm to the pointee
                // of the true arm would read its pointers in the wrong space
                var type = GetGenericType(trueValue.Type, falseValue.Type);
                trueValue = CreateAddressSpaceCoercion(location, trueValue, type);
                falseValue = CreateAddressSpaceCoercion(location, falseValue, type);
            }
            else if (trueValue.Type is PointerType truePointer &&
                falseValue.Type is PointerType)
            {
                // Pointers into different address spaces (e.g. a local closure
                // and a null delegate handle) are selected as generic pointers
                trueValue = CreateAddressSpaceCast(
                    location,
                    trueValue,
                    MemoryAddressSpace.Generic).AsNotNull();
                falseValue = CreatePointerCast(
                    location,
                    CreateAddressSpaceCast(
                        location,
                        falseValue,
                        MemoryAddressSpace.Generic),
                    truePointer.ElementType).AsNotNull();
            }
            else if (trueValue.Type is StructureType trueStructure &&
                falseValue.Type is StructureType falseStructure &&
                trueStructure.NumFields == falseStructure.NumFields)
            {
                // Structures holding pointers into different address spaces
                // (also nested in the element types of pointers and views) are
                // selected as structures holding generic pointers
                var type = GetGenericType(trueStructure, falseStructure);
                trueValue = CreateAddressSpaceCoercion(location, trueValue, type);
                falseValue = CreateAddressSpaceCoercion(location, falseValue, type);
            }
            else
            {
                falseValue = CreateConvert(
                    location,
                    falseValue,
                    trueValue.GetTypeAs<PrimitiveType>()).AsNotNull();
            }
        }

        // Match simple constant predicates
        if (condition is PrimitiveValue constant)
            return constant.Int1Value ? trueValue : falseValue;

        // Match bool predicates that can be represented via simple expressions
        if (trueValue.BasicValueType == BasicValueType.Int1)
        {
            // Check for two cases: condition ? True : falseValue
            //                       --> condition | falseValue
            //                      condition ? False : falseValue
            //                       --> !condition & falseValue
            if (trueValue is PrimitiveValue truePrimitive)
            {
                var kind = BinaryArithmeticKind.Or;
                // Check for: condition ? False ...
                if (!truePrimitive.Int1Value)
                {
                    kind = BinaryArithmeticKind.And;
                    condition = CreateArithmetic(
                        location,
                        condition,
                        UnaryArithmeticKind.Not);
                }
                return CreateArithmetic(
                    location,
                    condition,
                    falseValue,
                    kind,
                    ArithmeticFlags.Unsigned);
            }
            // Move constants to the left
            else if (falseValue is PrimitiveValue)
            {
                return CreatePredicate(
                    location,
                    CreateArithmetic(
                        location,
                        condition,
                        UnaryArithmeticKind.Not),
                    falseValue,
                    trueValue);
            }

            // If we arrive here we cannot merge any constants
        }

        // Match negated predicates
        return condition is UnaryArithmeticValue unary &&
            unary.Kind == UnaryArithmeticKind.Not
            ? CreatePredicate(
                location,
                unary.Value,
                falseValue,
                trueValue)
            : Append(new Predicate(
                GetInitializer(location),
                condition,
                trueValue,
                falseValue));
    }

    /// <summary>
    /// Returns the common type of the given types that differ in address spaces
    /// only: every pointer and view whose address space differs is generic, and
    /// the element types of pointers and views and the fields of structures
    /// are unified the same way. Returns the first type if the types cannot be
    /// unified.
    /// </summary>
    private TypeValue GetGenericType(TypeValue first, TypeValue second)
    {
        if (first.Equals(second))
            return first;

        switch (first)
        {
            case AddressSpaceType firstSpace
                when second is AddressSpaceType secondSpace &&
                first.GetType() == second.GetType():
                {
                    var elementType = GetGenericType(
                        firstSpace.ElementType,
                        secondSpace.ElementType);
                    var addressSpace = firstSpace.AddressSpace ==
                        secondSpace.AddressSpace
                        ? firstSpace.AddressSpace
                        : MemoryAddressSpace.Generic;
                    return first is PointerType
                        ? ModuleBuilder.CreatePointerType(elementType, addressSpace)
                        : ModuleBuilder.CreateViewType(elementType, addressSpace);
                }
            case StructureType firstStructure
                when second is StructureType secondStructure &&
                firstStructure.NumFields == secondStructure.NumFields:
                {
                    var builder = ModuleBuilder.CreateStructureType(
                        firstStructure.NumFields);
                    for (int i = 0; i < firstStructure.NumFields; ++i)
                    {
                        builder.Add(GetGenericType(
                            firstStructure[i],
                            secondStructure[i]));
                    }
                    return builder.Seal();
                }
            default:
                return first;
        }
    }
}
