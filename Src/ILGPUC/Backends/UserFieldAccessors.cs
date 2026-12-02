// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: UserFieldAccessors.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR;
using ILGPUC.IR.ModuleValues;
using ILGPUC.Util;
using System;
using System.Globalization;
using System.Reflection;

namespace ILGPUC.Backends;

/// <summary>
/// Pairs the fields of the structure type of a kernel parameter with the user
/// fields that launchers marshal into them one by one.
/// </summary>
static class UserFieldAccessors
{
    /// <summary>
    /// The binding flags of the instance fields of user types.
    /// </summary>
    private const BindingFlags FieldFlags =
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>
    /// Returns the user accessor of every field of the given structure type, or
    /// <see langword="null"/> for fields without a user value: padding fields and
    /// the fields of empty structures. The accessors are given in declaration
    /// order, while the fields of value tuples are ordered by their runtime
    /// offsets, such as the long of the tuple (int, long), which comes first.
    /// Each accessor is therefore resolved to the field it reads.
    /// </summary>
    /// <param name="structureType">The structure type of the parameter.</param>
    /// <param name="accessors">The accessors of the user fields.</param>
    /// <param name="managedType">The managed type of the parameter (if any).</param>
    /// <returns>The accessor of every field of the structure type.</returns>
    public static string?[] Map(
        StructureType structureType,
        string[] accessors,
        Type? managedType)
    {
        var result = new string?[structureType.NumFields];
        if (managedType is not null &&
            TryMapResolved(structureType, accessors, managedType, result))
        {
            return result;
        }

        // Accessors that cannot be resolved pair with the fields in order, and
        // the small fields of structures holding views stand for empty
        // structures, such as Stride1D.Dense, whose values cannot be converted
        Array.Clear(result);
        bool hasViews = structureType.HasFlags(TypeFlags.ViewDependent);
        int accessorIndex = 0;
        for (int i = 0; i < result.Length; ++i)
        {
            var fieldType = structureType.Fields[i];
            if (fieldType is PaddingType)
                continue;
            int userIndex = accessorIndex++;
            if (userIndex >= accessors.Length ||
                hasViews && fieldType is PrimitiveType { Size: <= 2 })
            {
                continue;
            }
            result[i] = accessors[userIndex];
        }
        return result;
    }

    /// <summary>
    /// Resolves every accessor to the field of the structure type it reads.
    /// </summary>
    /// <returns>True if all accessors map to distinct fields.</returns>
    private static bool TryMapResolved(
        StructureType structureType,
        string[] accessors,
        Type managedType,
        string?[] result)
    {
        // Every field that is not padding holds the value of one accessor
        int numFields = 0;
        foreach (var fieldType in structureType.Fields)
            numFields += fieldType is PaddingType ? 0 : 1;
        if (accessors.Length != numFields)
            return false;

        var types = new TypeInformationManager();
        var assigned = new bool[result.Length];
        foreach (var accessor in accessors)
        {
            if (!TryResolve(types, managedType, accessor, out int index, out var type) ||
                index >= numFields)
            {
                return false;
            }
            index = structureType.RemapFieldIndex(index);
            if (assigned[index])
                return false;
            assigned[index] = true;

            // Empty structures occupy a field without a value
            if (type.IsValueType && !type.IsPrimitive && !type.IsEnum &&
                type.GetFields(FieldFlags).Length == 0)
            {
                continue;
            }
            result[index] = accessor;
        }
        return true;
    }

    /// <summary>
    /// Resolves the given accessor to the index of the field it reads among the
    /// flattened fields of the managed type that are not padding.
    /// </summary>
    private static bool TryResolve(
        TypeInformationManager types,
        Type type,
        string accessor,
        out int index,
        out Type fieldType)
    {
        index = 0;
        fieldType = type;
        foreach (var name in accessor.Split('.'))
        {
            var memberName = name;
            while (true)
            {
                // Roslyn names the elements of long tuples Item8, Item9 and
                // so on, which the runtime holds in its Rest tuples
                if (fieldType.IsValueTuple() &&
                    fieldType.GetGenericArguments().Length == 8 &&
                    memberName.StartsWith("Item", StringComparison.Ordinal) &&
                    int.TryParse(
                        memberName.AsSpan(4),
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out int item) &&
                    item >= 8)
                {
                    if (!TryAddField(types, ref fieldType, "Rest", ref index))
                        return false;
                    memberName = $"Item{item - 7}";
                    continue;
                }
                if (!TryAddField(types, ref fieldType, memberName, ref index))
                    return false;
                break;
            }
        }
        return true;
    }

    /// <summary>
    /// Moves to the field of the given name or to the backing field of the
    /// property of this name, and adds the index of its first flattened field.
    /// </summary>
    private static bool TryAddField(
        TypeInformationManager types,
        ref Type type,
        string name,
        ref int index)
    {
        if (!type.IsValueType)
            return false;
        var field = type.GetField(name, FieldFlags) ??
            type.GetField($"<{name}>k__BackingField", FieldFlags);
        if (field is null)
            return false;
        int fieldIndex = types.GetTypeInfo(type).GetAbsoluteIndex(field);
        if (fieldIndex < 0)
            return false;
        index += fieldIndex;
        type = field.FieldType;
        return true;
    }
}
