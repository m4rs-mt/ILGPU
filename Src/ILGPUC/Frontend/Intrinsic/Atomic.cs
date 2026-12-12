// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2018-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Atomic.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
using ILGPU.Util;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.Util;
using System;
using System.Reflection;

namespace ILGPUC.Frontend.Intrinsic;

partial class Intrinsics
{
    /// <summary>
    /// Determines atomic flags for internal operations.
    /// </summary>
    private static AtomicFlags DetermineAtomicFlags(ref InvocationContext context) =>
        context.HasUnsignedArguments
        ? AtomicFlags.Unsigned
        : AtomicFlags.None;

    /// <summary>
    /// Handles atomic operations.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    /// <param name="kind">Atomic kind to be used.</param>
    /// <returns>The resulting value.</returns>
    private static Value? Atomic_Operation(
        ref InvocationContext context,
        GenericAtomicKind kind)
    {
        var flags = DetermineAtomicFlags(ref context);
        return context.Builder.CreateAtomic(
            context.Location,
            context.Pull(),
            context.Pull(),
            kind,
            flags);
    }

    /// <summary>
    /// Creates an atomic compare-exchange operation. The two intrinsic entry points
    /// differ only in the order in which they pull their arguments.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    /// <param name="valueFirst">
    /// True, if the new value is pulled before the comparand.
    /// </param>
    /// <returns>The resulting value.</returns>
    private static Value? CreateCompareExchange(
        ref InvocationContext context,
        bool valueFirst)
    {
        var flags = DetermineAtomicFlags(ref context);
        var target = context.Pull();
        var first = context.Pull();
        var second = context.Pull();
        var (compare, value) = valueFirst ? (second, first) : (first, second);
        return context.Builder.CreateAtomicCAS(
            context.Location,
            target,
            value,
            compare,
            flags);
    }

    /// <summary>
    /// Handles atomic compare-exchange operations:
    /// <c>CompareExchange(ref target, compare, value)</c>.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    /// <returns>The resulting value.</returns>
    private static Value? Atomic_CompareExchange(ref InvocationContext context) =>
        CreateCompareExchange(ref context, valueFirst: false);

    /// <summary>
    /// Handles <see cref="System.Threading.Interlocked"/> compare-exchange
    /// operations, which take the value before the comparand:
    /// <c>CompareExchange(ref location, value, comparand)</c>.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    /// <returns>The resulting value.</returns>
    private static Value? Interlocked_CompareExchange(ref InvocationContext context) =>
        CreateCompareExchange(ref context, valueFirst: true);

    /// <summary>
    /// Handles <see cref="System.Threading.Interlocked"/> operations that
    /// <see cref="PlatformSupport.Interlocked"/> implements in C#, such as the
    /// compare-exchange loops of 8-bit and 16-bit values: calls the method of the
    /// same parameters whose name is the name of the intrinsic followed by
    /// "Implementation". As a code generator, unlike a plain remapping, this also
    /// applies to calls that the frontend first reaches during code generation,
    /// such as calls in assemblies that it does not walk.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    /// <returns>The resulting value.</returns>
    private static Value? Interlocked_CallImplementation(ref InvocationContext context)
    {
        var parameterTypes = Array.ConvertAll(
            context.Method.GetParameters(),
            parameter => parameter.ParameterType);
        var implementation = typeof(PlatformSupport.Interlocked).GetMethod(
            context.Method.Name + "Implementation",
            BindingFlags.NonPublic | BindingFlags.Static,
            parameterTypes).AsNotNull();
        return context.Builder.CreateCall(
            context.Location,
            context.CodeGenerator.GetMethod(implementation),
            ref context.Arguments);
    }

    /// <summary>
    /// Handles <see cref="ILGPU.Atomic.MakeAtomic{T}"/>. Resolves the
    /// user's binary operation delegate to an IR method and its closure (the
    /// variables a lambda captures) and constructs a
    /// <see cref="IR.BasicBlockValues.CustomAtomic"/> node. The user's
    /// <c>CompareExchangeOperation&lt;T&gt;</c> delegate is resolved and must be
    /// <see cref="ILGPU.Atomic"/>.CompareExchange (see
    /// <see cref="CompareExchangeOperations"/>), but it is not called — the lowering
    /// pass always emits <see cref="IR.BasicBlockValues.AtomicCAS"/>, which every
    /// backend handles natively.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    /// <returns>The resulting value.</returns>
    private static Value? Atomic_MakeAtomic(ref InvocationContext context)
    {
        var flags = DetermineAtomicFlags(ref context);
        var target = context.Pull();                  // ref T target
        var value = context.Pull();                   // T value
        var (operation, closure) =
            context.PullDelegateMethodAndClosure();   // MakeAtomicOperation<T>
        var compareExchange =
            context.PullDelegateMethodBase();         // CompareExchangeOperation<T>

        // The operations are checked once the module has been generated: a
        // code generator without them would accept any operation
        var compareExchangeOperations =
            context.CodeGenerator.CompareExchangeOperations ??
            throw context.Location.GetInvalidOperationException();
        compareExchangeOperations.Add(
            context.CodeGenerator,
            compareExchange,
            context.Location);
        return context.Builder.CreateCustomAtomic(
            context.Location, target, value, operation, closure, flags);
    }
}
