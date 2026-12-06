// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2018-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Interop.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Resources;
using ILGPUC.IR;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.Util;
using System;
using System.Collections.Immutable;
using System.Linq;

namespace ILGPUC.Frontend.Intrinsic;

partial class Intrinsics
{
    /// <summary>
    /// Handles interop sizeof operations.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    /// <returns>The resulting value.</returns>
    private static Value? Interop_SizeOf(ref InvocationContext context) =>
        context.Builder.CreateSizeOf(
            context.Location,
            context.ModuleBuilder.CreateType(
                context.GetMethodGenericArguments().First()));

    /// <summary>
    /// Creates a new offset-of computation.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    private static Value? Interop_OffsetOf(ref InvocationContext context)
    {
        var builder = context.Builder;
        var typeInfo = builder.ModuleBuilder.GetTypeInfo(
            context.GetMethodGenericArguments().First());
        var fieldName = context.Pull<StringValue>();
        int? foundIndex = null;
        foreach (var field in typeInfo.Fields)
        {
            if (field.Name == fieldName.String)
            {
                foundIndex = typeInfo.GetAbsoluteIndex(field);
                break;
            }
        }
        if (foundIndex is not { } fieldIndex)
        {
            throw context.Location.GetNotSupportedException(
                ErrorMessages.NotSupportedInteropOffsetOfField,
                typeInfo.ManagedType.Name,
                fieldName.String);
        }
        var irType = context.ModuleBuilder.CreateType(typeInfo.ManagedType);

        // The flattened fields of the structure type include the padding of
        // nested structures with explicit sizes, which the managed field index
        // does not count
        if (irType is StructureType structureType)
            fieldIndex = structureType.RemapFieldIndex(fieldIndex);
        return context.Builder.CreateOffsetOf(
            context.Location,
            irType,
            fieldIndex);
    }

    /// <summary>
    /// Creates a new float-as-int cast.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    private static Value? Interop_FloatAsInt(ref InvocationContext context) =>
        context.Builder.CreateFloatAsIntCast(context.Location, context.Pull());

    /// <summary>
    /// Creates a new int-as-float cast.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    private static Value? Interop_IntAsFloat(ref InvocationContext context) =>
        context.Builder.CreateIntAsFloatCast(context.Location, context.Pull());

    /// <summary>
    /// Resolves a format expression string.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    /// <returns>The resolved format expression string.</returns>
    private static string GetFormatExpression(ref InvocationContext context) =>
        context[0] is not StringValue formatExpression
        ? throw context.Location.GetNotSupportedException(
            ErrorMessages.NotSupportedWriteFormatConstant,
            context[0].ToString())
        : formatExpression.String ?? string.Empty;

    /// <summary>
    /// Creates a new write instruction to the standard output stream.
    /// </summary>
    /// <param name="formatExpression">The format expression string.</param>
    /// <param name="context">The current invocation context.</param>
    private static Value? CreateWrite(
        string formatExpression,
        ref InvocationContext context)
    {
        // Parse format expression and ensure valid argument references
        var location = context.Location;
        if (!FormatString.TryParse(formatExpression, out var expressions))
        {
            throw location.GetNotSupportedException(
                ErrorMessages.NotSupportedWriteFormat,
                formatExpression);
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
                    ErrorMessages.NotSupportedWriteFormatArgumentRef,
                    formatExpression,
                    expression.Argument);
            }
        }

        // Gather all arguments
        var arguments = ValueBuilderList.Create(
            context.Builder.Generation,
            context.NumArguments - 1);
        context.Arguments.CopyTo(ref arguments, 1);

        // Valid all argument types
        var parameters = context.Method.GetParameters();
        int argumentIndex = 0;
        foreach (var arg in arguments)
        {
            ++argumentIndex;
            if (arg.Type is PointerType || arg.BasicValueType != BasicValueType.None)
                continue;
            throw location.GetNotSupportedException(
                ErrorMessages.NotSupportedWriteFormatArgumentType,
                formatExpression,
                TypeDisplay.Format(parameters[argumentIndex].ParameterType));
        }

        // The managed argument types tell whether integers are signed
        var genericArguments = context.Method.IsGenericMethod
            ? context.Method.GetGenericArguments()
            : Type.EmptyTypes;
        var argumentTypes = ImmutableArray.CreateBuilder<ArithmeticBasicValueType>(
            arguments.Count);
        for (int i = 0; i < arguments.Count; ++i)
        {
            argumentTypes.Add(GetWriteArgumentType(
                i < genericArguments.Length ? genericArguments[i] : null,
                arguments.Get<Value>(i)));
        }

        // Create the output writer
        return context.Builder.CreateWriteToOutput(
            location,
            expressions,
            argumentTypes.MoveToImmutable(),
            ref arguments);
    }

    /// <summary>
    /// Returns the arithmetic type to write an argument of the given managed type
    /// as. Characters are written as unsigned 16-bit numbers, and native
    /// integers, which are pointers of the 64-bit basic value type, as 64-bit
    /// integers.
    /// </summary>
    /// <param name="type">The managed argument type, if known.</param>
    /// <param name="argument">The argument.</param>
    private static ArithmeticBasicValueType GetWriteArgumentType(
        Type? type,
        Value argument)
    {
        if (type is not null && type.GetBasicValueType() == argument.BasicValueType)
        {
            var arithmeticType = type.GetArithmeticBasicValueType();
            if (arithmeticType != ArithmeticBasicValueType.None)
                return arithmeticType;
        }
        bool isUnsigned = type == typeof(nuint);
        return argument.BasicValueType.GetArithmeticBasicValueType(isUnsigned);
    }

    /// <summary>
    /// Creates a new write instruction to the standard output stream.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    private static Value? Interop_Write(ref InvocationContext context) =>
        CreateWrite(
            GetFormatExpression(ref context),
            ref context);

    /// <summary>
    /// Creates a new write-line instruction to the standard output stream.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    private static Value? Interop_WriteLine(ref InvocationContext context)
    {
        var format = GetFormatExpression(ref context);
        format = Interop.GetWriteLineFormat(format);
        return CreateWrite(format, ref context);
    }
}
