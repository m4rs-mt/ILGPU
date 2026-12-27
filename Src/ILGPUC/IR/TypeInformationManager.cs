// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: TypeInformationManager.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Resources;
using ILGPU.Util;
using ILGPUC.Util;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.InteropServices;

namespace ILGPUC.IR;

/// <summary>
/// Represents a context that manages type information.
/// </summary>
sealed class TypeInformationManager
{
    #region Nested Types

    /// <summary>
    /// Represents a type information about a managed type.
    /// </summary>
    /// <remarks>Members of this class are not thread safe.</remarks>
    internal sealed class TypeInformation
    {
        #region Instance

        /// <summary>
        /// Constructs a new type information.
        /// </summary>
        /// <param name="parent">The parent type manager.</param>
        /// <param name="type">The .Net type.</param>
        /// <param name="size">The size in bytes (if any).</param>
        /// <param name="fields">All managed fields.</param>
        /// <param name="fieldOffsets">All field offsets.</param>
        /// <param name="fieldTypes">All managed field types.</param>
        /// <param name="numFlattenedFields">The number of flattened fields.</param>
        /// <param name="isBlittable">True, if this type is blittable.</param>
        /// <param name="isValidKernelParameter">
        /// True, if a valid kernel parameter.
        /// </param>
        internal TypeInformation(
            TypeInformationManager parent,
            Type type,
            int size,
            ImmutableArray<FieldInfo> fields,
            ImmutableArray<int> fieldOffsets,
            ImmutableArray<Type> fieldTypes,
            int numFlattenedFields,
            bool isBlittable,
            bool isValidKernelParameter)
        {
            Parent = parent;
            ManagedType = type;
            Size = size;
            Fields = fields;
            FieldOffsets = fieldOffsets;
            FieldTypes = fieldTypes;
            IsBlittable = isBlittable;
            IsValidKernelParameter = isValidKernelParameter;
            NumFlattenedFields = numFlattenedFields;
        }

        #endregion

        #region Properties

        /// <summary>
        /// Returns the parent information manager.
        /// </summary>
        public TypeInformationManager Parent { get; }

        /// <summary>
        /// Returns the .Net type.
        /// </summary>
        public Type ManagedType { get; }

        /// <summary>
        /// Returns the type size in bytes (if any).
        /// </summary>
        public int Size { get; }

        /// <summary>
        /// Returns the number of fields.
        /// </summary>
        public int NumFields => Fields.Length;

        /// <summary>
        /// Returns all fields.
        /// </summary>
        public ImmutableArray<FieldInfo> Fields { get; }

        /// <summary>
        /// Returns all field types.
        /// </summary>
        public ImmutableArray<Type> FieldTypes { get; }

        /// <summary>
        /// Returns all field offsets.
        /// </summary>
        public ImmutableArray<int> FieldOffsets { get; }

        /// <summary>
        /// Returns true if the associated .Net type is blittable.
        /// </summary>
        public bool IsBlittable { get; }

        /// <summary>
        /// Returns true if the type can be used as a kernel parameter.
        /// </summary>
        internal bool IsValidKernelParameter { get; }

        /// <summary>
        /// Returns the number of flattened fields.
        /// </summary>
        public int NumFlattenedFields { get; }

        #endregion

        #region Methods

        /// <summary>
        /// Gets nested field type information.
        /// </summary>
        /// <param name="index">The field index.</param>
        /// <returns>The resulting type information.</returns>
        public TypeInformation GetFieldTypeInfo(int index) =>
            Parent.GetTypeInfo(FieldTypes[index]);

        /// <summary>
        /// Tries to resolve the field of the given field.
        /// </summary>
        /// <param name="index">The target index.</param>
        /// <param name="field">The resolved field.</param>
        /// <returns>True, if the field could be resolved.</returns>
        public bool TryResolveField(
            int index,
            [NotNullWhen(true)] out FieldInfo? field)
        {
            field = default;
            if (index < 0 || index >= NumFields)
                return false;
            field = Fields[index];
            return true;
        }

        /// <summary>
        /// Gets the absolute index of the given field.
        /// </summary>
        /// <param name="info">The field to get.</param>
        /// <returns>The absolute field index.</returns>
        public int GetAbsoluteIndex(FieldInfo info)
        {
            for (int i = 0, e = NumFields; i < e; ++i)
            {
                if (Fields[i] == info)
                    return FieldOffsets[i];
            }
            return -1;
        }

        #endregion

        #region Object

        /// <summary>
        /// Returns the string representation of this type.
        /// </summary>
        /// <returns>The string representation of this type.</returns>
        public override string ToString() => ManagedType.Name;

        #endregion
    }

    #endregion

    #region Instance

    private readonly Dictionary<Type, TypeInformation> _typeInfoMapping = [];

    /// <summary>
    /// Constructs a new type context.
    /// </summary>
    public TypeInformationManager()
    {
        AddTypeInfo(typeof(bool), false);

        // NB: UInt128 and Int128 are deliberately absent from this list. Each is a
        // 16-byte struct with two 64-bit fields (_lower, _upper), exactly like
        // decimal, and is described by the reflective path below. Minting a
        // registration here instead would claim zero fields and a single flattened
        // slot, contradicting the two-word structure the module builder creates for
        // the same type, and sending GetAbsoluteIndex to return -1 for a field the
        // reflective path would have located.

        AddTypeInfo(typeof(byte), true);
        AddTypeInfo(typeof(ushort), true);
        AddTypeInfo(typeof(uint), true);
        AddTypeInfo(typeof(ulong), true);
        AddTypeInfo(typeof(UIntPtr), true);

        AddTypeInfo(typeof(sbyte), true);
        AddTypeInfo(typeof(short), true);
        AddTypeInfo(typeof(int), true);
        AddTypeInfo(typeof(long), true);
        AddTypeInfo(typeof(IntPtr), true);

        AddTypeInfo(typeof(float), true);
        AddTypeInfo(typeof(double), true);

        AddTypeInfo(typeof(char), false);
        AddTypeInfo(typeof(string), false);
    }

    #endregion

    #region Methods

    /// <summary>
    /// Resolves type information for the given type.
    /// </summary>
    /// <param name="type">The type to resolve.</param>
    /// <returns>The resolved type information.</returns>
    public TypeInformation GetTypeInfo(Type type)
    {
        lock (_typeInfoMapping)
        {
            if (!_typeInfoMapping.TryGetValue(type, out TypeInformation? typeInfo))
            {
                // Synchronize all accesses below using a write scope
                typeInfo = CreateTypeInfo(type);
            }
            return typeInfo;
        }
    }

    /// <summary>
    /// Resolves type information for the given type.
    /// </summary>
    /// <param name="type">The type to resolve.</param>
    /// <returns>The resolved type information.</returns>
    private TypeInformation GetTypeInfoInternal(Type type)
    {
        if (!_typeInfoMapping.TryGetValue(type, out TypeInformation? typeInfo))
            typeInfo = CreateTypeInfo(type);
        return typeInfo;
    }

    /// <summary>
    /// Adds primitive type information.
    /// </summary>
    /// <param name="type">The type to add.</param>
    /// <param name="isBlittable">True, if this type is blittable.</param>
    /// <returns>The created type information instance.</returns>
    private TypeInformation AddTypeInfo(Type type, bool isBlittable) =>
        AddTypeInfo(type, isBlittable, isValidKernelParameter: isBlittable);

    /// <summary>
    /// Adds primitive type information.
    /// </summary>
    /// <param name="type">The type to add.</param>
    /// <param name="isBlittable">True, if this type is blittable.</param>
    /// <param name="isValidKernelParameter">
    /// True, if a valid kernel parameter.
    /// </param>
    /// <returns>The created type information instance.</returns>
    private TypeInformation AddTypeInfo(
        Type type,
        bool isBlittable,
        bool isValidKernelParameter)
    {
        var result = new TypeInformation(
            this,
            type,
            0,
            ImmutableArray<FieldInfo>.Empty,
            ImmutableArray<int>.Empty,
            ImmutableArray<Type>.Empty,
            1,
            isBlittable,
            isValidKernelParameter);
        _typeInfoMapping.Add(type, result);
        return result;
    }

    /// <summary>
    /// Creates new type information and registers the created object
    /// in the internal cache.
    /// </summary>
    /// <param name="type">The base .Net type.</param>
    /// <returns>The created type information object.</returns>
    private TypeInformation CreateTypeInfo(Type type)
    {
        TypeInformation result;

        // Check for pointers and arrays
        if (type.IsPointer || type.IsByRef || type.IsArray)
        {
            var elementInfo = GetTypeInfoInternal(type.GetElementType().AsNotNull());
            result = AddTypeInfo(type, elementInfo.IsBlittable);
        }
        // Check for enum types
        else if (type.IsEnum)
        {
            var baseInfo = GetTypeInfoInternal(type.GetEnumUnderlyingType());
            result = AddTypeInfo(type, baseInfo.IsBlittable);
        }
        // Check for opaque view types
        else if (type.IsArrayViewType(out Type? elementType))
        {
            var elementInfo = GetTypeInfoInternal(elementType);
            result = AddTypeInfo(type, false, elementInfo.IsBlittable);
        }
        else
        {
            result = CreateCompoundTypeInfo(type);
            _typeInfoMapping.Add(type, result);
        }

        return result;
    }

    /// <summary>
    /// Creates new type information for compound types.
    /// </summary>
    /// <param name="type">The base .Net type.</param>
    /// <returns>The created type information object.</returns>
    private TypeInformation CreateCompoundTypeInfo(Type type)
    {
        var fieldArray = type.GetFields(
            BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
        Array.Sort(fieldArray, (left, right) =>
            left.MetadataToken.CompareTo(right.MetadataToken));

        // Handle [InlineArray(N)]: the C# compiler declares such structs
        // with a single element field but the struct is sized as N copies
        // of that field. Replicate the field N times so the IR sees the
        // full layout. Without this, struct sizes and field access
        // through Unsafe.Add are wrong (e.g. IntBuffer4 { int _element0; }
        // decorated with [InlineArray(4)] would appear to be 1 int / 4
        // bytes instead of 4 ints / 16 bytes).
        var inlineArrayAttr = type.GetCustomAttribute<
            System.Runtime.CompilerServices.InlineArrayAttribute>(inherit: false);
        if (inlineArrayAttr is not null
            && fieldArray.Length == 1
            && inlineArrayAttr.Length > 1)
        {
            var original = fieldArray[0];
            var expanded = new FieldInfo[inlineArrayAttr.Length];
            for (int i = 0; i < inlineArrayAttr.Length; i++)
                expanded[i] = original;
            fieldArray = expanded;
        }

        int size = 0;
        if (type.IsValueType && type.StructLayoutAttribute != null)
        {
            // NB: In C# 8, System.ValueTuple is considered 'unmanaged' if all of its
            // fields are unmanaged types.
            if (type.IsValueTuple())
            {
                // System.ValueTuple uses LayoutKind.Auto, so the fields may not be
                // strictly in sequential order. Therefore, we reorder the fields
                // according to the field offsets.
                var genericArgs = type.GetGenericArguments();
                var offsets = ValueTuples.GetOffsets(genericArgs);
                Array.Sort(offsets, fieldArray);

                // Retrieve the size of the ValueTuple, which may include trailing
                // padding bytes.
                size = type.SizeOf();
            }
            else
            {
                size = type.StructLayoutAttribute.Value == LayoutKind.Sequential
                    ? type.StructLayoutAttribute.Size
                    : throw new NotSupportedException(
                        string.Format(
                            ErrorMessages.NotSupportedStructureLayout,
                            type));
            }
        }

        var fields = ImmutableArray.Create(fieldArray);
        var fieldTypesBuilder = ImmutableArray.CreateBuilder<Type>(fields.Length);
        var fieldOffsetsBuilder = ImmutableArray.CreateBuilder<int>(fields.Length);
        int flattenedFields = 0;
        bool isBlittable = true;
        bool isValidKernelParameter = true;
        foreach (var field in fields)
        {
            fieldOffsetsBuilder.Add(flattenedFields);
            fieldTypesBuilder.Add(field.FieldType);

            var nestedTypeInfo = GetTypeInfoInternal(field.FieldType);
            isBlittable &= nestedTypeInfo.IsBlittable;
            isValidKernelParameter &= nestedTypeInfo.IsValidKernelParameter;

            // Empty structures are treated as having a single field.
            flattenedFields += nestedTypeInfo.NumFlattenedFields > 0
                ? nestedTypeInfo.NumFlattenedFields
                : 1;
        }

        return new TypeInformation(
            this,
            type,
            size,
            fields,
            fieldOffsetsBuilder.MoveToImmutable(),
            fieldTypesBuilder.MoveToImmutable(),
            flattenedFields,
            isBlittable,
            isValidKernelParameter);
    }

    #endregion
}
