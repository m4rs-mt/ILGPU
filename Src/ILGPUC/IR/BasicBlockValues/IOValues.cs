// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: IOValues.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Util;
using ILGPUC.IR.BasicBlockValues.Construction;
using ILGPUC.IR.ModuleValues;
using ILGPUC.Util;
using System;
using System.Collections;
using System.Collections.Immutable;
using System.Text;
using FormatArray = System.Collections.Immutable.ImmutableArray<
    ILGPUC.Util.FormatString.FormatExpression>;
using TypeArray = System.Collections.Immutable.ImmutableArray<
    ILGPUC.ArithmeticBasicValueType>;

namespace ILGPUC.IR.BasicBlockValues;

/// <summary>
/// Represents an abstract Input/Output (IO) value with side effects.
/// </summary>
/// <param name="initializer">The value initializer.</param>
/// <param name="type">
/// The type to use (not part of the generic initializer provided).
/// </param>
abstract class IOValue(in BasicBlockValueInitializer initializer, TypeValue type) :
    MemoryValue(initializer, type);

/// <summary>
/// Represents a console output.
/// </summary>
sealed partial class WriteToOutput : IOValue
{
    #region Nested Types and Constants

    /// <summary>
    /// All native PrintF formats for all arithmetic basic value types.
    /// </summary>
    private static readonly ImmutableArray<string> PrintFFormats =
        ImmutableArray.Create(
            "%n", "%u",
            "%d", "%d", "%d", "%lld",
            "%n", "%f", "%lf",
            "%u", "%u", "%u", "%llu");

    /// <summary>
    /// The native PrintF percent format.
    /// </summary>
    private const string PrintFPercentFormat = "%%";

    /// <summary>
    /// Returns the native PrintF format for the given basic value type.
    /// </summary>
    /// <param name="valueType">The basic value type.</param>
    /// <returns>The resolved PrintF format.</returns>
    public static string GetPrintFFormat(ArithmeticBasicValueType valueType) =>
        PrintFFormats[(int)valueType];

    #endregion

    #region WriteToOutput Instance

    /// <summary>
    /// Constructs a new debug operation.
    /// </summary>
    /// <param name="initializer">The value initializer.</param>
    /// <param name="expressions">The list of all format expressions.</param>
    /// <param name="argumentTypes">
    /// The arithmetic types of the managed arguments, which tell whether
    /// integers are signed.
    /// </param>
    /// <param name="arguments">The arguments to format.</param>
    public WriteToOutput(
        in BasicBlockValueInitializer initializer,
        FormatArray expressions,
        TypeArray argumentTypes,
        ref ValueBuilderList arguments)
        : base(initializer, initializer.ModuleBuilder.VoidType)
    {
#if DEBUG
        this.Assert(
            argumentTypes.Length == arguments.Count,
            "WriteToOutput requires the type of every argument");
        foreach (var argument in arguments)
        {
            this.Assert(
                argument.BasicValueType != BasicValueType.None,
                "WriteToOutput argument has BasicValueType.None");
        }
        foreach (var expression in expressions)
        {
            this.Assert(
                !expression.HasArgument ||
                expression.Argument >= 0 && expression.Argument < arguments.Count,
                $"WriteToOutput expression argument index {expression.Argument} out of"
                + $" range [0, {arguments.Count})");
        }
#endif

        Expressions = expressions;
        ArgumentTypes = argumentTypes;
        Seal(ref arguments);
    }

    /// <summary>
    /// Returns the underlying native format expressions.
    /// </summary>
    public FormatArray Expressions { get; }

    /// <summary>
    /// Returns the arithmetic types of the managed arguments.
    /// </summary>
    public TypeArray ArgumentTypes { get; }

    /// <inheritdoc/>
    public override Value? Rewrite<TRewriter>(in TRewriter rewriter)
    {
        var arguments = ValueBuilderList.Create(rewriter.Builder.Generation, Count);
        foreach (Value argument in Values)
            arguments.Add(rewriter.Rewrite(argument));
        return rewriter.Builder.CreateWriteToOutput(
            Location,
            Expressions,
            ArgumentTypes,
            ref arguments);
    }

    /// <summary>
    /// Converts the internal format expressions into a printf string.
    /// </summary>
    /// <returns>The converted printf string.</returns>
    public string ToPrintFExpression()
    {
        var result = new StringBuilder();
        foreach (var expression in Expressions)
        {
            if (expression.HasArgument)
            {
                result.Append(GetPrintFFormat(ArgumentTypes[expression.Argument]));
            }
            else
            {
                // Append the underlying expression string and escape % characters
                result.Append(
                    expression.String.AsNotNull().Replace(
                        "%",
                        PrintFPercentFormat,
                        StringComparison.Ordinal));
            }
        }
        return result.ToString();
    }

    /// <summary cref="Value.ToPrefixString"/>
    protected override string ToPrefixString() => "write";

    /// <inheritdoc cref="Value.ToArgString()"/>
    protected override string ToArgString() =>
        ToPrintFExpression().Replace(
            Environment.NewLine,
            string.Empty,
            StringComparison.Ordinal) +
        " " + base.ToArgString();

    #endregion
}
