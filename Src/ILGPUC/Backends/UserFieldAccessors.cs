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

using ILGPU.Resources;
using ILGPUC.IR;
using ILGPUC.IR.ModuleValues;
using ILGPUC.Roslyn.Analysis;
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
    /// <param name="parameter">The managed parameter (if known).</param>
    /// <param name="location">The location to report errors at.</param>
    /// <returns>The accessor of every field of the structure type.</returns>
    /// <exception cref="KernelCompilationException">
    /// Thrown if the accessors cannot be paired with the fields of the structure
    /// type, such as the halves of Int128 values, which the launcher cannot reach.
    /// </exception>
    public static string?[] Map(
        StructureType structureType,
        string[] accessors,
        System.Reflection.ParameterInfo? parameter,
        Location location)
    {
        var result = new string?[structureType.NumFields];
        if (parameter is not null &&
            TryMapResolved(
                structureType,
                accessors,
                parameter.ParameterType,
                parameter.Member.Module.Assembly,
                result))
        {
            return result;
        }
        throw new KernelCompilationException(
            KernelDiagnostic.UnsupportedConstructId,
            string.Format(
                CultureInfo.InvariantCulture,
                ErrorMessages.KernelDiagnosticUnpairedParameterFields,
                parameter?.Name,
                parameter is null
                    ? structureType.ToString()
                    : TypeDisplay.Format(parameter.ParameterType)),
            location);
    }

    /// <summary>
    /// Returns the IR field names of all fields of the given structure type, or
    /// <see langword="null"/> for padding fields, which stand for the accessors
    /// of structures whose user fields are not known.
    /// </summary>
    /// <param name="structureType">The structure type of the parameter.</param>
    /// <returns>The field name of every field of the structure type.</returns>
    public static string?[] GetFieldNames(StructureType structureType)
    {
        var result = new string?[structureType.NumFields];
        for (int i = 0; i < result.Length; ++i)
        {
            if (structureType.Fields[i] is not PaddingType)
                result[i] = StructureType.GetFieldName(i);
        }
        return result;
    }

    /// <summary>
    /// Resolves every accessor to the field of the structure type it reads.
    /// </summary>
    /// <returns>
    /// True if all accessors map to distinct fields the launcher can access.
    /// </returns>
    private static bool TryMapResolved(
        StructureType structureType,
        string[] accessors,
        Type managedType,
        Assembly assembly,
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
            if (!TryResolve(
                types,
                assembly,
                managedType,
                accessor,
                out int index,
                out var type) || index >= numFields)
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
        Assembly assembly,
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
                    if (!TryAddField(types, assembly, ref fieldType, "Rest", ref index))
                        return false;
                    memberName = $"Item{item - 7}";
                    continue;
                }
                if (!TryAddField(types, assembly, ref fieldType, memberName, ref index))
                    return false;
                break;
            }
        }
        return true;
    }

    /// <summary>
    /// Moves to the field of the given name or to the backing field of the
    /// property of this name, and adds the index of its first flattened field.
    /// The field or the getter of the property must be accessible to the
    /// launcher, which the kernel assembly holds: private fields, such as the
    /// fields of KeyValuePair, cannot be read.
    /// </summary>
    private static bool TryAddField(
        TypeInformationManager types,
        Assembly assembly,
        ref Type type,
        string name,
        ref int index)
    {
        if (!type.IsValueType)
            return false;
        var field = type.GetField(name, FieldFlags);
        if (field is null)
        {
            field = type.GetField($"<{name}>k__BackingField", FieldFlags);
            var getter = field is null
                ? null
                : type.GetProperty(name, FieldFlags)?.GetMethod;
            if (field is null || getter is null ||
                !IsAccessible(getter.IsPublic, getter.IsAssembly, type, assembly))
            {
                return false;
            }
        }
        else if (!IsAccessible(field.IsPublic, field.IsAssembly, type, assembly))
        {
            return false;
        }
        int fieldIndex = types.GetTypeInfo(type).GetAbsoluteIndex(field);
        if (fieldIndex < 0)
            return false;
        index += fieldIndex;
        type = field.FieldType;
        return true;
    }

    /// <summary>
    /// Returns true if a public or internal member of the given type is
    /// accessible to launchers in the given assembly.
    /// </summary>
    private static bool IsAccessible(
        bool isPublic,
        bool isInternal,
        Type type,
        Assembly assembly) =>
        isPublic || isInternal && type.Assembly == assembly;
}
