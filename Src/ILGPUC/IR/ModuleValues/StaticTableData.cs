// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StaticTableData.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR.PureValues;
using System;

namespace ILGPUC.IR.ModuleValues;

/// <summary>
/// The constant contents of a <see cref="Global"/> that holds a read-only table, such
/// as the contents of a <c>static readonly</c> array at compile time. The table is
/// emitted once per module as read-only data of the target.
/// </summary>
/// <remarks>
/// The contents are stored as the flat list of the primitive values of all fields of
/// all elements, in row-major element order. A field is a field of the structure
/// type of the elements (see <see cref="StructureType.Fields"/>), including its
/// padding fields; an element of a primitive type consists of a single value.
/// </remarks>
sealed class StaticTableData
{
    /// <summary>
    /// Constructs a new table.
    /// </summary>
    /// <param name="name">The name of the table in diagnostics.</param>
    /// <param name="numElements">The number of elements.</param>
    /// <param name="valuesPerElement">The number of primitive values per element.</param>
    /// <param name="values">The primitive values of all elements.</param>
    public StaticTableData(
        string name,
        int numElements,
        int valuesPerElement,
        ReadOnlyMemory<PrimitiveValueBox> values)
    {
        if (valuesPerElement < 1 ||
            values.Length != (long)numElements * valuesPerElement)
        {
            throw new ArgumentException(
                "The values do not match the table shape.",
                nameof(values));
        }

        Name = name;
        NumElements = numElements;
        ValuesPerElement = valuesPerElement;
        Values = values;
    }

    /// <summary>
    /// Returns the name of the table (e.g. <c>Type.Field</c>) for diagnostics.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Returns the number of elements of the table.
    /// </summary>
    public int NumElements { get; }

    /// <summary>
    /// Returns the number of primitive values of every element.
    /// </summary>
    public int ValuesPerElement { get; }

    /// <summary>
    /// Returns the primitive values of all elements.
    /// </summary>
    public ReadOnlyMemory<PrimitiveValueBox> Values { get; }

    /// <summary>
    /// Returns the primitive values of the given element.
    /// </summary>
    /// <param name="element">The element index.</param>
    public ReadOnlySpan<PrimitiveValueBox> GetElement(int element) =>
        Values.Span.Slice(element * ValuesPerElement, ValuesPerElement);
}
