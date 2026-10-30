// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: IntegerAddresses.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace ILGPUC.IR.Analyses;

/// <summary>
/// Traces native integers that are converted to pointers: which of them are used
/// as addresses, and which address spaces the addresses they hold belong to.
/// Native integers are untyped pointers in the IR, so integers such as the
/// difference of two addresses are converted to pointers even if they never
/// become addresses again.
/// </summary>
/// <remarks>
/// Both traces follow the integers through phis, selects, fields of structures,
/// helper parameters and helper results. Fields are identified by the index of the
/// flattened field of a structure: structure types of the IR only hold scalar
/// fields, and the operands of a <see cref="StructureValue"/> are these fields in
/// order, which is why an operand index equals a flattened field index.
/// The calls of the module are collected on first use and shared by all traces.
/// </remarks>
/// <param name="module">The module to analyze.</param>
/// <param name="results">
/// The address space results of the module, ignoring generic address spaces.
/// </param>
sealed class IntegerAddresses(Module module, AddressSpaceResults results)
{
    #region Static

    /// <summary>
    /// The address spaces that cannot be addressed without generic pointers.
    /// </summary>
    private const AddressSpaceFlags LocalSpaces =
        AddressSpaceFlags.Shared | AddressSpaceFlags.Local;

    /// <summary>
    /// Returns true if the given field span contains the given flattened field
    /// of a structure value.
    /// </summary>
    private static bool Contains(FieldSpan span, int field) =>
        field >= span.Index && field < span.Index + span.Span;

    #endregion

    #region Instance

    private Dictionary<Method, List<MethodCall>>? _calls;

    /// <summary>
    /// Returns the calls of each method of the module.
    /// </summary>
    private Dictionary<Method, List<MethodCall>> Calls => _calls ??= GetCalls(module);

    #endregion

    #region Methods

    /// <summary>
    /// Returns true if the given value is a pointer to known memory only, not a
    /// native integer or a pointer of unknown origin, such as a pointer loaded
    /// from memory. Offsets move such a pointer inside its memory, while native
    /// integers moved by an offset, such as <c>n + (nint)(long)&amp;x</c>, hold
    /// the sum of both integers.
    /// </summary>
    /// <param name="value">The value to test.</param>
    public bool IsKnownAddress(Value value)
    {
        if (value.Type is not AddressSpaceType)
            return false;
        var flags = results[value].Flags;
        return flags != AddressSpaceFlags.None &&
            (flags & AddressSpaceFlags.Generic) == AddressSpaceFlags.None;
    }

    /// <summary>
    /// Returns the integer that the given value turns into an address, which has
    /// to be traced to the addresses it can hold: the source of an integer
    /// converted to a pointer, and the offset of an address computation whose
    /// source is not a known address, as in <c>n + (nint)(long)&amp;x</c>, if the
    /// value is used as an address.
    /// </summary>
    /// <param name="value">The value to test.</param>
    /// <param name="integer">The integer to trace (if any).</param>
    /// <returns>True, if the value turns an integer into an address.</returns>
    public bool TryGetAddressInteger(
        Value value,
        [NotNullWhen(true)] out Value? integer)
    {
        integer = value switch
        {
            IntAsPointerCast cast when IsUsedAsAddress(cast) => cast.Source,
            LoadElementAddress address when
                !IsKnownAddress(address.Source) && IsUsedAsAddress(address) =>
                address.Offset,
            _ => null,
        };
        return integer is not null;
    }

    /// <summary>
    /// Returns true if the given native integer, an integer converted to a
    /// pointer or a native integer moved by an offset, is used as an address.
    /// Converting it back to an integer, comparing it and storing it are no
    /// address uses, also after phis, selects, fields of structures, helper
    /// parameters, helper results and moves by bytes, such as
    /// <c>(int)(b - a)</c>. All other uses are, such as loads and stores to the
    /// address.
    /// </summary>
    /// <param name="value">The value to trace.</param>
    public bool IsUsedAsAddress(Value value)
    {
        // Fields are the indices of the flattened fields of structure values
        // that hold the native integer, or -1 for other values
        var visited = new HashSet<(Value, int)>();
        var worklist = new Stack<(Value Value, int Field)>();
        worklist.Push((value, -1));
        while (worklist.TryPop(out var entry))
        {
            if (!visited.Add(entry))
                continue;
            var field = entry.Field;
            foreach (Use use in entry.Value.Uses)
            {
                switch (use.Target)
                {
                    case PointerAsIntCast:
                    case CompareValue:
                        // Converted back to an integer or compared
                        break;
                    case Store when use.Index == 1:
                        // Stored integers are not traced: integers loaded from
                        // memory are assumed to hold global addresses
                        break;
                    case Method:
                        // The method declaring a parameter
                        break;
                    case PhiValue:
                    case Predicate when use.Index > 0:
                        // Values: an address only if they are used as one
                        worklist.Push((use.Target, field));
                        break;
                    case PointerCast:
                    case AddressSpaceCast:
                    case LoadElementAddress:
                        // Typed or moved addresses: an address only if they are
                        // used as one
                        worklist.Push((use.Target, -1));
                        break;
                    case StructureValue:
                        // Fields of structures: an address only if they are
                        // loaded and used as one
                        worklist.Push((use.Target, use.Index));
                        break;
                    case SetField setField when use.Index == 1:
                        worklist.Push((
                            setField,
                            setField.FieldSpan.Index + Math.Max(field, 0)));
                        break;
                    case SetField setField:
                        // Other fields keep the native integer
                        if (!Contains(setField.FieldSpan, field))
                            worklist.Push((setField, field));
                        break;
                    case GetField getField:
                        if (Contains(getField.FieldSpan, field))
                        {
                            worklist.Push((
                                getField,
                                getField.FieldSpan.HasSpan
                                    ? field - getField.FieldSpan.Index
                                    : -1));
                        }
                        break;
                    case MethodCall { Target.HasImplementation: true } call
                        when use.Index > 0:
                        // Arguments are the parameters of the called helper
                        worklist.Push((
                            call.Target.Parameters[use.Index - 1],
                            field));
                        break;
                    case BasicBlock
                    {
                        TerminationKind: BlockTerminationKind.Return
                    } block:
                        // Returned values are the results of all calls
                        if (Calls.TryGetValue(block.Scope, out var methodCalls))
                        {
                            foreach (var call in methodCalls)
                                worklist.Push((call, field));
                        }
                        break;
                    default:
                        return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Returns the shared and local address spaces of the memory whose addresses
    /// the given integer, which becomes an address, holds. Without generic
    /// pointers, integers converted to pointers refer to global memory, which is
    /// what addresses of unknown origin, such as addresses passed by the host,
    /// refer to. The integer is traced through phis, selects, fields of
    /// structures, helper parameters, helper results, arithmetic and the native
    /// integers it was converted from. Integers loaded from memory are assumed to
    /// hold global addresses.
    /// </summary>
    /// <param name="integer">The integer to trace.</param>
    /// <returns>
    /// The shared and local address spaces the integer can hold addresses of, or
    /// <see cref="AddressSpaceFlags.None"/>.
    /// </returns>
    public AddressSpaceFlags GetLocalSpaces(Value integer)
    {
        var flags = AddressSpaceFlags.None;
        var visited = new HashSet<(Value, int)>();
        var worklist = new Stack<(Value Value, int Field)>();
        worklist.Push((integer, -1));
        while (worklist.TryPop(out var entry))
        {
            var (value, field) = entry;
            if (!visited.Add(entry))
                continue;
            if (value.Type is AddressSpaceType)
            {
                // Pointers hold the addresses of the memory they point to
                flags |= results[value].Flags & LocalSpaces;
                if (IsKnownAddress(value))
                    continue;
            }
            switch (value)
            {
                case PhiValue phi:
                    foreach (var argument in phi.Arguments)
                        worklist.Push((argument, field));
                    break;
                case Predicate predicate:
                    worklist.Push((predicate.TrueValue, field));
                    worklist.Push((predicate.FalseValue, field));
                    break;
                case Parameter parameter when parameter.Method != module.EntryPoint:
                    // Helper parameters hold the arguments of all calls
                    if (!Calls.TryGetValue(parameter.Method, out var methodCalls))
                        break;
                    foreach (var call in methodCalls)
                        worklist.Push((call.Arguments[parameter.Index], field));
                    break;
                case MethodCall { Target.HasImplementation: true } call:
                    foreach (var block in call.Target.Blocks)
                    {
                        if (block.TerminationKind == BlockTerminationKind.Return &&
                            block.TerminationValue is { } returnValue)
                        {
                            worklist.Push((returnValue, field));
                        }
                    }
                    break;
                case StructureValue structure
                    when field >= 0 && field < structure.Count:
                    worklist.Push((structure.Values[field], -1));
                    break;
                case GetField getField:
                    for (int i = 0; i < getField.FieldSpan.Span; ++i)
                    {
                        if (field < 0 || field == i)
                        {
                            worklist.Push((
                                getField.Source,
                                getField.FieldSpan.Index + i));
                        }
                    }
                    break;
                case SetField setField when Contains(setField.FieldSpan, field):
                    worklist.Push((
                        setField.Value,
                        setField.FieldSpan.HasSpan
                            ? field - setField.FieldSpan.Index
                            : -1));
                    break;
                case SetField setField when field >= 0:
                    worklist.Push((setField.Source, field));
                    break;
                case PureValue:
                    foreach (var operand in value.Values)
                        worklist.Push((operand, -1));
                    break;
            }
        }
        return flags;
    }

    /// <summary>
    /// Returns the calls of each method of the given module.
    /// </summary>
    private static Dictionary<Method, List<MethodCall>> GetCalls(Module module)
    {
        var calls = new Dictionary<Method, List<MethodCall>>();
        foreach (var method in module.Methods)
        {
            if (!method.HasImplementation)
                continue;
            method.ForEachValue<MethodCall>(call =>
            {
                if (!calls.TryGetValue(call.Target, out var targetCalls))
                    calls.Add(call.Target, targetCalls = []);
                targetCalls.Add(call);
            });
        }
        return calls;
    }

    #endregion
}
