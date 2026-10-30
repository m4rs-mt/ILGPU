// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GlobalTableEmitter.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using System;
using System.Text;

namespace ILGPUC.Backends;

/// <summary>
/// Emits the constant contents of the read-only tables of static arrays (see
/// <see cref="Global.TableData"/>) as initializers of the target language.
/// </summary>
static class GlobalTableEmitter
{
    /// <summary>
    /// The width of the lines of table initializers.
    /// </summary>
    private const int LineWidth = 88;

    /// <summary>
    /// Writes the braced initializer of the given table, after the declaration of the
    /// array that holds it.
    /// </summary>
    /// <param name="context">The generation context.</param>
    /// <param name="global">The global holding the table.</param>
    /// <param name="table">The table contents.</param>
    /// <param name="leadingZeroElement">
    /// True to start the initializer with a zeroed element in front of the table.
    /// </param>
    public static void WriteInitializer(
        GenerationContext context,
        Global global,
        StaticTableData table,
        bool leadingZeroElement)
    {
        var typeEmitter = new TypeEmitter(context);
        var expressions = new ExpressionEmitter(context, typeEmitter);
        context.Write("{");
        context.WriteLine();

        var line = new StringBuilder("  ");
        void Add(string element)
        {
            if (line.Length > 2 && line.Length + element.Length + 2 > LineWidth)
            {
                context.WriteLine(line.ToString().TrimEnd());
                line.Clear().Append("  ");
            }
            line.Append(element).Append(", ");
        }
        if (leadingZeroElement)
            Add("{0}");
        bool halfBits = context.LanguageConfig.HoldsHalfTableAsBits(global);
        for (int i = 0; i < table.NumElements; ++i)
        {
            if (halfBits)
            {
                // The table holds the bit patterns of its half values
                var half = table.GetElement(i)[0].Float16Value;
                Add($"0x{BitConverter.HalfToUInt16Bits(half):X4}");
                continue;
            }
            Add(FormatElement(
                context,
                typeEmitter,
                expressions,
                global.AllocType,
                table.GetElement(i)));
        }
        context.WriteLine(line.ToString().TrimEnd());
        context.Write("}");
    }

    /// <summary>
    /// Formats the given element of a table.
    /// </summary>
    /// <param name="context">The generation context.</param>
    /// <param name="typeEmitter">The type emitter.</param>
    /// <param name="expressions">The expression emitter to format literals.</param>
    /// <param name="elementType">The element type of the table.</param>
    /// <param name="values">The primitive values of the element.</param>
    public static string FormatElement(
        GenerationContext context,
        TypeEmitter typeEmitter,
        ExpressionEmitter expressions,
        TypeValue elementType,
        ReadOnlySpan<PrimitiveValueBox> values)
    {
        if (elementType is not StructureType structure)
            return expressions.FormatPrimitive(values[0]);

        var builder = new StringBuilder();
        if (context.LanguageConfig.UsesCStyleStructLiterals)
        {
            // Padding fields take part in the positional initializer
            builder.Append("{ ");
            for (int i = 0; i < values.Length; ++i)
            {
                if (i > 0)
                    builder.Append(", ");
                builder.Append(expressions.FormatPrimitive(values[i]));
            }
            return builder.Append(" }").ToString();
        }

        // Object initializers name the fields and leave the padding at zero
        builder.Append($"new {typeEmitter.GetTypeName(structure)} {{ ");
        bool first = true;
        for (int i = 0; i < values.Length; ++i)
        {
            if (structure.Fields[i] is PaddingType)
                continue;
            if (!first)
                builder.Append(", ");
            first = false;
            builder
                .Append(StructureType.GetFieldName(i))
                .Append(" = ")
                .Append(expressions.FormatPrimitive(values[i]));
        }
        return builder.Append(" }").ToString();
    }
}
