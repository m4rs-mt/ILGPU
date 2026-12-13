// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: HostLayoutVerifier.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Resources;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ILGPU.Runtime;

/// <summary>
/// Measures the layout of value types on the running runtime and verifies it against
/// the layout a kernel was compiled for. The compiler measures the layout of value
/// tuples on its own runtime, a 64-bit .NET runtime, and kernels compiled for that
/// layout would misread the tuples of a runtime that lays them out differently
/// without any error. Used by ILGPUC-generated launchers and not meant to be
/// called directly.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class HostLayoutVerifier
{
    #region Nested Types

    /// <summary>
    /// Gives access to the first byte of boxed value types.
    /// </summary>
    private sealed class RawData
    {
        public byte Data;
    }

    /// <summary>
    /// A structure that places a value behind a byte at its alignment.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct AlignmentProbe<T>
    {
#pragma warning disable CS0649, CA1823, IDE0051
        public byte Padding;
        public T Value;
#pragma warning restore CS0649, CA1823, IDE0051
    }

    #endregion

    #region Static

    private const BindingFlags FieldFlags =
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly Type AlignmentProbeType = typeof(AlignmentProbe<>);

    /// <summary>
    /// Measures the layout of the given value type on the running runtime.
    /// </summary>
    /// <param name="type">The value type to measure.</param>
    /// <returns>
    /// The size and the alignment of the type, the number of its fields and their
    /// offsets in declaration order, followed by the same values of the nested
    /// value types of its fields in the order of the fields.
    /// </returns>
    public static int[] Measure(Type type)
    {
        if (type is null)
            throw new ArgumentNullException(nameof(type));
        var values = new List<int>();
        Measure(type, values, null);
        return [.. values];
    }

    /// <summary>
    /// Verifies that the runtime lays out the given value type like the kernel was
    /// compiled for.
    /// </summary>
    /// <param name="kernelName">The name of the kernel.</param>
    /// <param name="type">The value type of a parameter.</param>
    /// <param name="expected">
    /// The layout the kernel was compiled for, as returned by
    /// <see cref="Measure(Type)"/> on the compiler's runtime.
    /// </param>
    /// <exception cref="NotSupportedException">
    /// Thrown if the layout of the runtime differs.
    /// </exception>
    public static void Verify(string kernelName, Type type, int[] expected)
    {
        if (type is null)
            throw new ArgumentNullException(nameof(type));
        if (expected is null)
            throw new ArgumentNullException(nameof(expected));

        var actual = new List<int>();
        var labels = new List<string>();
        Measure(type, actual, labels);
        for (int i = 0; i < actual.Count; ++i)
        {
            if (i < expected.Length && actual[i] == expected[i])
                continue;
            var (typeName, what) = SplitLabel(labels[i]);
            throw new NotSupportedException(
                string.Format(
                    CultureInfo.InvariantCulture,
                    RuntimeErrorMessages.NotSupportedHostLayout,
                    kernelName,
                    typeName,
                    what,
                    i < expected.Length
                        ? expected[i].ToString(CultureInfo.InvariantCulture)
                        : "unknown",
                    actual[i].ToString(CultureInfo.InvariantCulture)));
        }
    }

    /// <summary>
    /// Verifies that the runtime lays out the elements of the view in the given
    /// field of the given type like the kernel was compiled for.
    /// </summary>
    /// <param name="kernelName">The name of the kernel.</param>
    /// <param name="type">
    /// The type of a parameter, or the view type if the field path is empty.
    /// </param>
    /// <param name="fieldPath">
    /// The dotted path from the parameter to the view, such as <c>Inner.View</c>, or
    /// <see langword="null"/> if the parameter is the view.
    /// </param>
    /// <param name="expected">
    /// The layout the kernel was compiled for, as returned by
    /// <see cref="Measure(Type)"/> on the compiler's runtime.
    /// </param>
    /// <exception cref="NotSupportedException">
    /// Thrown if the layout of the runtime differs.
    /// </exception>
    public static void VerifyViewElement(
        string kernelName,
        Type type,
        string? fieldPath,
        int[] expected)
    {
        if (type is null)
            throw new ArgumentNullException(nameof(type));
        var viewType = fieldPath is null
            ? type
            : ResolveField(type, fieldPath);
        if (viewType is null || !viewType.IsGenericType)
        {
            throw new NotSupportedException(
                string.Format(
                    CultureInfo.InvariantCulture,
                    RuntimeErrorMessages.NotSupportedHostLayoutField,
                    kernelName,
                    fieldPath,
                    type));
        }
        Verify(kernelName, viewType.GetGenericArguments()[0], expected);
    }

    /// <summary>
    /// Resolves the type of the field the given dotted path leads to. Roslyn names
    /// the elements of long tuples Item8, Item9 and so on, which the runtime holds
    /// in the Rest field of its tuples.
    /// </summary>
    /// <param name="type">The type to start at.</param>
    /// <param name="fieldPath">The dotted path of field or property names.</param>
    /// <returns>The type of the field, or null if the path cannot be resolved.</returns>
    internal static Type? ResolveField(Type type, string fieldPath)
    {
        foreach (var name in fieldPath.Split('.'))
        {
            var memberName = name;
            while (true)
            {
                if (IsLongTuple(type) &&
                    memberName.StartsWith("Item", StringComparison.Ordinal) &&
                    int.TryParse(
                        memberName.AsSpan(4),
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out int item) &&
                    item >= 8)
                {
                    type = GetField(type, "Rest")?.FieldType!;
                    memberName = $"Item{item - 7}";
                    continue;
                }
                type = GetField(type, memberName)?.FieldType!;
                break;
            }
            if (type is null)
                return null;
        }
        return type;
    }

    private static bool IsLongTuple(Type type) =>
        type.IsGenericType &&
        type.IsValueType &&
        type.FullName?.StartsWith("System.ValueTuple`8", StringComparison.Ordinal) ==
        true;

    private static FieldInfo? GetField(Type type, string name) =>
        type.GetField(name, FieldFlags) ??
        type.GetField($"<{name}>k__BackingField", FieldFlags);

    /// <summary>
    /// Returns true if the given type is a value type with fields of its own.
    /// </summary>
    private static bool IsCompound(Type type) =>
        type.IsValueType &&
        !type.IsPrimitive &&
        !type.IsEnum &&
        type.GetFields(FieldFlags).Length > 0;

    private static int GetSize(Type type) =>
        RuntimeHelpers.SizeOf(type.TypeHandle);

    /// <summary>
    /// Measures the alignment at which the runtime places the given type in
    /// structures.
    /// </summary>
    private static int GetAlignment(Type type) =>
        GetSize(AlignmentProbeType.MakeGenericType(type)) - GetSize(type);

    /// <summary>
    /// Appends the layout of the given type and of its nested types.
    /// </summary>
    private static void Measure(Type type, List<int> values, List<string>? labels)
    {
        var fields = type.GetFields(FieldFlags);
        Array.Sort(fields, (left, right) =>
            left.MetadataToken.CompareTo(right.MetadataToken));
        var typeName = type.ToString();

        values.Add(GetSize(type));
        labels?.Add($"{typeName}\0size");
        values.Add(GetAlignment(type));
        labels?.Add($"{typeName}\0alignment");
        values.Add(fields.Length);
        labels?.Add($"{typeName}\0number of fields");

        // Set every field of a zeroed instance to bytes of ones, one at a time:
        // the first byte set is the offset of the field. Nullable<T> has no boxed
        // instance (it boxes to null or to its value), so the offsets of its
        // fields and of fields of that type stay unknown
        var box = Activator.CreateInstance(type);
        int size = GetSize(type);
        foreach (var field in fields)
        {
            int offset = -1;
            object? fieldValue = null;
            if (box is not null)
            {
                Clear(box, size);
                fieldValue = CreateFilled(field.FieldType);
            }
            if (box is not null && fieldValue is not null)
            {
                field.SetValue(box, fieldValue);
                offset = FindFirstSet(box, size);
            }
            values.Add(offset);
            labels?.Add($"{typeName}\0offset of the field '{field.Name}'");
        }

        foreach (var field in fields)
        {
            if (IsCompound(field.FieldType))
                Measure(field.FieldType, values, labels);
        }
    }

    private static (string Type, string What) SplitLabel(string label)
    {
        int index = label.IndexOf('\0', StringComparison.Ordinal);
        return (label.Substring(0, index), label.Substring(index + 1));
    }

    /// <summary>
    /// Creates a boxed value of the given type whose bytes are all ones, or null
    /// if there is no such value, as for reference types.
    /// </summary>
    private static unsafe object? CreateFilled(Type type)
    {
        if (type.IsPointer)
            return Pointer.Box((void*)-1, type);
        if (!type.IsValueType)
            return null;
        var box = Activator.CreateInstance(type);
        if (box is null)
            return null;
        Fill(box, GetSize(type), 0xFF);
        return box;
    }

    private static void Clear(object box, int size) => Fill(box, size, 0);

    private static void Fill(object box, int size, byte value) =>
        MemoryMarshal
        .CreateSpan(ref Unsafe.As<RawData>(box).Data, size)
        .Fill(value);

    private static int FindFirstSet(object box, int size) =>
        MemoryMarshal
        .CreateReadOnlySpan(ref Unsafe.As<RawData>(box).Data, size)
        .IndexOfAnyExcept((byte)0);

    #endregion
}
