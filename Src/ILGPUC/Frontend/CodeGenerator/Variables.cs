// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2018-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Variables.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Resources;
using ILGPU.Util;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.Roslyn.Analysis;
using ILGPUC.Util;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;

namespace ILGPUC.Frontend;

partial class CodeGenerator
{
    /// <summary>
    /// Loads a variable. This can be an argument or a local reference.
    /// </summary>
    /// <param name="var">The variable reference.</param>
    private void LoadVariable(VariableRef var)
    {
        Debug.Assert(
            var.RefType == VariableRefType.Argument ||
            var.RefType == VariableRefType.Local);
        VerifyLocalSupported(var);
        VerifyNoCaughtException(var);
        VerifyNoAddressTakenDelegate(var);
        var (type, flags) = _variableTypes[var];
        if (_constantLocals.TryGetValue(var, out var constant))
        {
            Block.Push(LoadOntoEvaluationStack(constant, flags));
            return;
        }

        var addressOrValue = Block.GetValue(var);
        if (_variables.Contains(var))
            Block.Push(CreateLoad(addressOrValue, type, flags));
        else
            Block.Push(LoadOntoEvaluationStack(addressOrValue, flags));
        LoadDelegateTag(
            var,
            Block.GetValue(
                new VariableRef(Block.StackCounter - 1, VariableRefType.Stack)));
    }

    /// <summary>
    /// Loads a variable address. This can be an argument or a local reference.
    /// </summary>
    /// <param name="var">The variable reference.</param>
    private void LoadVariableAddress(VariableRef var)
    {
        Location.Assert(
            var.RefType == VariableRefType.Argument ||
            var.RefType == VariableRefType.Local);
        // Check whether we can load the address of a non-SSA value
        VerifyLocalSupported(var);
        VerifyNoCaughtException(var);
        Location.Assert(_variables.Contains(var));
        VerifyNoAddressTakenDelegate(var);
        var address = Block.GetValue(var);
        Block.Push(address);
    }

    /// <summary>
    /// Rejects uses of locals whose type is not supported in kernels.
    /// </summary>
    /// <param name="var">The variable reference.</param>
    private void VerifyLocalSupported(VariableRef var)
    {
        if (var.RefType == VariableRefType.Local &&
            _unsupportedLocals.TryGetValue(var.Index, out var exception))
        {
            throw Location.GetException(exception);
        }
    }

    /// <summary>
    /// Rejects uses of the variables of catch clauses, which hold caught
    /// exceptions and are reported as exception handling.
    /// </summary>
    /// <remarks>
    /// This is a backstop that handler code never reaches: handlers and filters
    /// are only entered by the runtime, so the frontend does not generate their
    /// code, and the exception handling error is reported earlier, at the throw or
    /// at the leave of the try block. No test can reach it.
    /// </remarks>
    /// <param name="var">The variable reference.</param>
    private void VerifyNoCaughtException(VariableRef var)
    {
        if (var.RefType == VariableRefType.Local &&
            _exceptionLocals.Contains(var.Index))
        {
            throw GetExceptionHandlingException(CurrentInstructionIndex);
        }
    }

    /// <summary>
    /// Rejects uses of delegate variables whose addresses are taken, such as
    /// variables passed as <c>ref</c> or <c>out</c> arguments: delegates are
    /// bound to their targets through the SSA values of their variables,
    /// which do not see stores through references.
    /// </summary>
    /// <param name="var">The variable reference.</param>
    private void VerifyNoAddressTakenDelegate(VariableRef var)
    {
        if (!_variables.Contains(var) ||
            _variableTypes[var].Type is not PointerType
            {
                ElementType: DelegateHandleType,
            })
        {
            return;
        }

        string? name;
        if (var.RefType == VariableRefType.Argument)
        {
            int index = var.Index - Method.GetParameterOffset();
            var parameters = Method.GetParameters();
            name = index >= 0 && index < parameters.Length
                ? parameters[index].Name
                : null;
        }
        else
        {
            name = LocalVariableNames?.Invoke(var.Index);
        }
        name ??= var.Index.ToString(CultureInfo.InvariantCulture);

        throw new KernelCompilationException(
            KernelDiagnostic.AddressTakenDelegateId,
            string.Format(
                ErrorMessages.KernelDiagnosticAddressTakenDelegate,
                name,
                Method.GetDisplayName()),
            _addressLocations.GetValueOrDefault(var, Location));
    }

    /// <summary>
    /// Rejects a value that is stored in a local variable that holds box
    /// references but is neither null nor a box reference, such as an array or a
    /// delegate: boxes and null are the only objects that kernels have.
    /// </summary>
    /// <param name="var">The local variable that is stored to.</param>
    /// <param name="value">The value to store.</param>
    private void VerifyBoxReference(VariableRef var, Value value)
    {
        if (value is NullValue || value.Type is PointerType)
            return;
        var localType = Method.GetMethodBody().AsNotNull()
            .LocalVariables[var.Index].LocalType;
        throw GetClassTypeException(string.Format(
            ErrorMessages.NotSupportedBoxReferenceStore,
            FrontendDisplay.Format(localType)));
    }

    /// <summary>
    /// Stores a value to the given variable slot.
    /// </summary>
    /// <param name="var">The variable reference.</param>
    private void StoreVariable(VariableRef var)
    {
        Location.Assert(
            var.RefType == VariableRefType.Argument ||
            var.RefType == VariableRefType.Local);
        VerifyLocalSupported(var);
        VerifyNoCaughtException(var);
        VerifyNoAddressTakenDelegate(var);
        var (type, flags) = _variableTypes[var];

        // Resolve a delegate handle before the value is converted/popped: the
        // handle is either registered or a phi-merged value of a control flow
        // merge whose paths agree on a single lambda body (e.g. the static
        // lambda caching pattern)
        MethodBase? delegateMethod = null;
        var rawValue = Block.StackCounter > 0
            ? Block.GetValue(
                new VariableRef(Block.StackCounter - 1, VariableRefType.Stack))
            : null;
        if (rawValue is not null &&
            !_delegateTable.TryGetValue(rawValue, out delegateMethod) &&
            (rawValue is not PhiValue ||
            !TryTraceDelegateHandle(rawValue, out delegateMethod)))
        {
            delegateMethod = null;
        }

        // A fixed statement on an array unpins the array at its end by storing
        // null to the pinned local, which becomes the null value of the array
        Value storeValue;
        if (rawValue is NullValue && _pinnedArrayLocals.Contains(var))
        {
            Block.Pop();
            storeValue = Builder.CreateNull(Location, type);
        }
        else if (_boxReferenceLocals.Contains(var))
        {
            // Box references keep their values, as on the IL stack
            var box = Block.Pop();
            VerifyBoxReference(var, box);
            storeValue = DetachLoopCarriedBox(var, box);
        }
        else
        {
            storeValue = Block.Pop(type, flags);
        }
        if (_variables.Contains(var))
        {
            // Address-taken variables never hold delegates (see above)
            var address = Block.GetValue(var);
            Builder.CreateStore(Location, address, storeValue);
        }
        else
        {
            Block.SetValue(var, storeValue);
            StoreDelegateTag(var, rawValue, delegateMethod);

            // Register the converted value, so that loads in other blocks
            // resolve the delegate through their SSA values, and trace values
            // selecting different delegates back to their sources
            if (delegateMethod is not null)
                _delegateTable[storeValue] = delegateMethod;
            else if (rawValue is not null && rawValue != storeValue)
                _delegateAliases[storeValue] = rawValue;

            // A local that is stored exactly once and never has its address
            // taken holds this value at every read: C#'s definite assignment
            // makes the only store dominate all reads, and reads before it in
            // processing order still go through SSA. Reading the constant
            // directly lets a type test hoisted out of a loop fold inside the
            // loop, where SSA would only see an incomplete header phi. The same
            // holds for a box in an object local, whose null and type tests fold
            // only on the box reference itself, not on a phi joining it.
            if (var.RefType == VariableRefType.Local &&
                _localStoreCounts.GetValueOrDefault(var.Index) == 1 &&
                (storeValue is PrimitiveValue or HandleValue { Handle: Type } ||
                _boxReferenceLocals.Contains(var) &&
                (_boxedTypes.ContainsKey(storeValue) ||
                _boxedNullables.ContainsKey(storeValue))))
            {
                _constantLocals[var] = storeValue;
            }
        }
    }

    /// <summary>
    /// Rejects <c>stackalloc</c>, which kernels do not support, with advice
    /// on how to express the most common uses.
    /// </summary>
    private void MakeLocalloc() =>
        throw Location.GetNotSupportedException(
            ErrorMessages.NotSupportedStackalloc,
            Method.GetDisplayName());
}
