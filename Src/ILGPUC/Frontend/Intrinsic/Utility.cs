// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2019-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Utility.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Resources;
using ILGPU.Runtime.Cuda;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.Util;
using System;
using System.Collections.Immutable;
using System.Text.RegularExpressions;
using static ILGPUC.Util.FormatString;
using FormatArray = System.Collections.Immutable.ImmutableArray<
    ILGPUC.Util.FormatString.FormatExpression>;

namespace ILGPUC.Frontend.Intrinsic;

partial class Intrinsics
{
    /// <summary>
    /// Handles utility select functions.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    /// <returns>The resulting value.</returns>
    private static Value? Utilities_Select(ref InvocationContext context) =>
        context.Builder.CreatePredicate(
            context.Location,
            context.Pull(),
            context.Pull(),
            context.Pull());

    /// <summary>
    /// Regex for parsing PTX assembly instructions.
    /// </summary>
    private static readonly Regex PTXExpressionRegex = PTXExpressionRegexGenerator();

    /// <summary>
    /// Handles <see cref="CudaAsm"/> emit operations.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    /// <returns>The resulting value.</returns>
    private static Value? CudaAsm_Emit(ref InvocationContext context) =>
        CreateLanguageEmitPTX(ref context, usingRefParams: false);

    /// <summary>
    /// Handles <see cref="CudaAsm"/> emit operations whose arguments are passed by
    /// reference in <see cref="Input{T}"/>, <see cref="Output{T}"/> and
    /// <see cref="Ref{T}"/> wrappers.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    /// <returns>The resulting value.</returns>
    private static Value? CudaAsm_EmitRef(ref InvocationContext context) =>
        CreateLanguageEmitPTX(ref context, usingRefParams: true);

    /// <summary>
    /// Creates a new inline PTX instruction to the standard output stream.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    /// <param name="usingRefParams">True, if passing parameters by reference.</param>
    private static LanguageEmitValue? CreateLanguageEmitPTX(
        ref InvocationContext context,
        bool usingRefParams) =>
        CreateLanguageEmitPTX(
            GetEmitPTXExpression(ref context),
            usingRefParams,
            ref context);


    /// <summary>
    /// Creates a new inline PTX instruction.
    /// </summary>
    /// <param name="ptxExpression">The PTX expression string.</param>
    /// <param name="usingRefParams">True, if passing parameters by reference.</param>
    /// <param name="context">The current invocation context.</param>
    private static LanguageEmitValue? CreateLanguageEmitPTX(
        string ptxExpression,
        bool usingRefParams,
        ref InvocationContext context)
    {
        // Parse PTX expression and ensure valid argument references
        var location = context.Location;
        if (!TryParse(ptxExpression, out var expressions))
        {
            throw location.GetNotSupportedException(
                ErrorMessages.NotSupportedInlinePTXFormat,
                ptxExpression);
        }

        // Validate all expressions
        foreach (var expression in expressions)
        {
            if (!expression.HasArgument)
                continue;
            if (expression.Argument < 0 ||
                expression.Argument >= context.NumArguments - 1)
            {
                throw location.GetNotSupportedException(
                    ErrorMessages.NotSupportedInlinePTXFormatArgumentRef,
                    ptxExpression,
                    expression.Argument);
            }
        }

        // Gather all arguments
        // The method parameter at position 0 is the PTX string.
        // The method parameter at position 1 is the first argument to the PTX string.
        var capacity = context.Arguments.Count - 1;
        var arguments = ValueBuilderList.Create(context.Builder.Generation, capacity);
        var directions = ImmutableArray.CreateBuilder<EmitParameterDirection>(
            capacity);
        var argumentTypes = ImmutableArray.CreateBuilder<ArithmeticBasicValueType>(
            capacity);
        var argumentTypeNames = ImmutableArray.CreateBuilder<string>(capacity);
        var methodParams = context.Method.GetParameters();
        var genericArgs = context.Method.GetGenericArguments();

        for (int i = 1; i < context.Arguments.Count; i++)
        {
            var argument = context[i];
            arguments.Add(argument);

            // The managed types of the values tell whether integers are signed
            var valueType = genericArgs[i - 1];
            if (usingRefParams && valueType.IsGenericType)
                valueType = valueType.GetGenericArguments()[0];
            argumentTypes.Add(valueType.GetArithmeticBasicValueType());
            argumentTypeNames.Add(TypeDisplay.Format(valueType));

            EmitParameterDirection direction;
            if (usingRefParams)
            {
                var genericArg = genericArgs[i - 1];
                var genericArgType = genericArg.IsGenericType
                    ? genericArg.GetGenericTypeDefinition()
                    : genericArg;

                if (typeof(Input<>).IsAssignableFrom(genericArgType))
                {
                    direction = EmitParameterDirection.In;
                }
                else if (typeof(Output<>).IsAssignableFrom(genericArgType))
                {
                    direction = EmitParameterDirection.Out;
                }
                else if (typeof(Ref<>).IsAssignableFrom(genericArgType))
                {
                    direction = EmitParameterDirection.Both;
                }
                else
                {
                    throw location.GetNotSupportedException(
                        ErrorMessages.NotSupportedInlinePTXFormatArgumentType,
                        ptxExpression,
                        TypeDisplay.Format(genericArg));
                }

                // The wrapped values are passed in registers
                if (argument.Type is not PointerType { ElementType: PrimitiveType })
                {
                    throw location.GetNotSupportedException(
                        ErrorMessages.NotSupportedInlinePTXFormatArgumentType,
                        ptxExpression,
                        TypeDisplay.Format(genericArg.GetGenericArguments()[0]));
                }
            }
            else
            {
                direction = methodParams[i].IsOut
                    ? EmitParameterDirection.Out
                    : EmitParameterDirection.In;
            }
            directions.Add(direction);
        }

        // Valid all argument types
        int argumentIndex = 0;
        foreach (var arg in arguments)
        {
            ++argumentIndex;
            if (arg.BasicValueType != BasicValueType.None)
                continue;
            var parameterType = methodParams[argumentIndex].ParameterType;
            throw location.GetNotSupportedException(
                ErrorMessages.NotSupportedInlinePTXFormatArgumentType,
                ptxExpression,
                TypeDisplay.Format(
                    parameterType.IsByRef
                    ? parameterType.GetElementType()!
                    : parameterType));
        }

        // Create the language statement
        return context.Builder.CreateLanguageEmit(
            location,
            LanguageEmitKind.PTX,
            usingRefParams,
            expressions,
            directions.ToImmutable(),
            argumentTypes.MoveToImmutable(),
            argumentTypeNames.MoveToImmutable(),
            ref arguments);
    }

    // Escape sequence, %n arguments, singular % detection.
    [GeneratedRegex("(%%|%\\d+|%)")]
    private static partial Regex PTXExpressionRegexGenerator();

    /// <summary>
    /// Resolves a PTX expression string.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    /// <returns>The resolved PTX expression string.</returns>
    private static string GetEmitPTXExpression(ref InvocationContext context) =>
        context[0] is not StringValue ptxExpression
        ? throw context.Location.GetNotSupportedException(
            ErrorMessages.NotSupportedInlinePTXFormatConstant,
            context[0].ToString())
        : ptxExpression.String ?? string.Empty;

    /// <summary>
    /// Parses the given PTX expression into an array of format expressions.
    /// </summary>
    /// <param name="ptxExpression">The PTX format expression.</param>
    /// <param name="expressions">The array of managed format expressions.</param>
    /// <returns>True, if all expressions could be parsed successfully.</returns>
    private static bool TryParse(
        string ptxExpression,
        out FormatArray expressions)
    {
        // Search for '%n' format arguments
        var parts = PTXExpressionRegex.Split(ptxExpression);
        var result = ImmutableArray.CreateBuilder<FormatExpression>(parts.Length);

        foreach (var part in parts)
        {
            if (part.Equals("%%", StringComparison.Ordinal))
            {
                result.Add(new FormatExpression("%"));
            }
            else if (part.StartsWith("%", StringComparison.Ordinal))
            {
                // Check whether the argument can be resolved to an integer.
                if (int.TryParse(part[1..], out int argument))
                {
                    result.Add(new FormatExpression(argument));
                }
                else
                {
                    // Singular % or remaining text was not a number.
                    expressions = FormatArray.Empty;
                    return false;
                }
            }
            else if (part.Length > 0)
            {
                result.Add(new FormatExpression(part));
            }
        }

        expressions = result.ToImmutable();
        return true;
    }
}
