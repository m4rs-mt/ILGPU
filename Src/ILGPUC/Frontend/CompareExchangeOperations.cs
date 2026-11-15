// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CompareExchangeOperations.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Resources;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.Roslyn.Analysis;
using ILGPUC.Util;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace ILGPUC.Frontend;

/// <summary>
/// Collects the compare-exchange operations passed to
/// <see cref="ILGPU.Atomic.MakeAtomic{T}"/> and rejects those that are not
/// <see cref="ILGPU.Atomic"/>.CompareExchange. The compare-and-swap loop that the
/// atomic is lowered to always uses the built-in compare-exchange, which compares the
/// bits of floats and so terminates for -0.0 and NaN, and does not call the
/// operation; any other operation would be ignored.
/// </summary>
/// <remarks>
/// An operation is accepted if it is <see cref="ILGPU.Atomic"/>.CompareExchange
/// itself (also through an intrinsic remapping) or if the IR that the frontend
/// generated for it does nothing but return the atomic compare-exchange of its
/// parameters in order: a lambda, local function or method forwarding to
/// <see cref="ILGPU.Atomic"/>.CompareExchange. The check runs once all methods of
/// a module have been generated, as the body of an operation may be generated after
/// the method calling the atomic, and inspects the IR instead of the IL, which
/// differs between Debug and Release builds.
/// </remarks>
sealed class CompareExchangeOperations
{
    #region Nested Types

    /// <summary>
    /// A compare-exchange operation passed to an atomic.
    /// </summary>
    /// <param name="Source">The method of the operation.</param>
    /// <param name="Method">The IR method of the operation.</param>
    /// <param name="Location">The location of the atomic.</param>
    private sealed record Operation(MethodBase Source, Method Method, Location Location);

    #endregion

    #region Instance

    private readonly List<Operation> _operations = [];

    #endregion

    #region Methods

    /// <summary>
    /// Records the compare-exchange operation of an atomic, unless it is
    /// <see cref="ILGPU.Atomic"/>.CompareExchange itself.
    /// </summary>
    /// <param name="codeGenerator">The code generator of the atomic.</param>
    /// <param name="operation">The resolved method of the operation.</param>
    /// <param name="location">The location of the atomic.</param>
    public void Add(CodeGenerator codeGenerator, MethodBase operation, Location location)
    {
        if (IsAtomicCompareExchange(operation))
            return;
        _operations.Add(new(operation, codeGenerator.GetMethod(operation), location));
    }

    /// <summary>
    /// Rejects the first recorded operation that is not a compare-exchange.
    /// </summary>
    public void Verify()
    {
        foreach (var operation in _operations)
        {
            if (operation.Source.GetParameterOffset() == 0 &&
                IsCompareExchange(operation.Method))
            {
                continue;
            }
            throw new KernelCompilationException(
                KernelDiagnostic.UnsupportedConstructId,
                string.Format(
                    ErrorMessages.KernelDiagnosticUnsupportedCompareExchangeOperation,
                    GetDisplayName(operation.Source)),
                operation.Location);
        }
    }

    /// <summary>
    /// Returns true if the given method is an overload of
    /// <see cref="ILGPU.Atomic"/>.CompareExchange, which the frontend implements
    /// as the atomic compare-exchange.
    /// </summary>
    private static bool IsAtomicCompareExchange(MethodBase method) =>
        method.DeclaringType == typeof(ILGPU.Atomic) &&
        method.Name == nameof(ILGPU.Atomic.CompareExchange);

    /// <summary>
    /// Returns true if the given method does nothing but return the atomic
    /// compare-exchange of its parameters in order (target, compare and value), apart
    /// from unconditional branches between its blocks.
    /// </summary>
    /// <param name="method">The IR method of the operation.</param>
    private static bool IsCompareExchange(Method method)
    {
        if (!method.HasImplementation || !method.IsSealed || method.NumParameters != 3)
            return false;

        // The only value of all blocks and the returned value
        var values = new List<Value>(1);
        var results = new List<Value?>(1);
        foreach (var block in method.Blocks)
        {
            foreach (var (value, _) in block.BasicBlockValues)
                values.Add(value);
            switch (block.TerminationKind)
            {
                case BlockTerminationKind.Unconditional:
                    break;
                case BlockTerminationKind.Return:
                    results.Add(block.TerminationValue);
                    break;
                default:
                    return false;
            }
        }

        var parameters = method.Parameters;
        return values.Count == 1 &&
            results.Count == 1 &&
            values[0] is AtomicCAS compareExchange &&
            results[0] == compareExchange &&
            compareExchange.Target == parameters[0] &&
            compareExchange.Compare == parameters[1] &&
            compareExchange.Value == parameters[2];
    }

    /// <summary>
    /// Returns the name of an operation as written in source code: the method
    /// containing a lambda, the name of a local function, or the name of a method.
    /// </summary>
    private static string GetDisplayName(MethodBase method)
    {
        if (!method.Name.StartsWith('<'))
            return $"method '{FrontendDisplay.Format(method)}'";
        return method.Name.Contains(">g__", StringComparison.Ordinal)
            ? $"local function '{method.GetDisplayName()}'"
            : $"a lambda in method '{method.GetDisplayName()}'";
    }

    #endregion
}
