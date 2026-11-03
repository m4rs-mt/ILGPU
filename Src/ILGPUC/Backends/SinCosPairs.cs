// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SinCosPairs.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR;
using ILGPUC.IR.Analyses;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using System.Collections.Generic;

namespace ILGPUC.Backends;

/// <summary>
/// Pairs the sine and the cosine of the same operand in a block (for example
/// the two results of <c>XMath.SinCos</c>), so that both are computed by a
/// single sincos call where the language has one. Both values of a pair get
/// variables: the sincos statement is emitted in place of the value placed
/// first and assigns both variables, the value placed second emits nothing.
/// </summary>
sealed class SinCosPairs
{
    /// <summary>
    /// Maps the first value of each pair to the sine and the cosine.
    /// </summary>
    private readonly Dictionary<
        Value,
        (UnaryArithmeticValue Sin, UnaryArithmeticValue Cos)> _first = [];

    /// <summary>
    /// Contains the second value of each pair.
    /// </summary>
    private readonly HashSet<Value> _second = [];

    /// <summary>
    /// Finds all pairs of the given method.
    /// </summary>
    /// <param name="method">The method.</param>
    /// <param name="placement">The code placement of the method.</param>
    /// <param name="intrinsicEmitter">The intrinsic emitter of the language.</param>
    public SinCosPairs(
        Method method,
        CodePlacement placement,
        IntrinsicEmitter intrinsicEmitter)
    {
        var pending =
            new Dictionary<(Value, UnaryArithmeticKind), UnaryArithmeticValue>();
        foreach (var block in method.Blocks)
        {
            pending.Clear();
            foreach (var value in placement.GetPlacedBlock(block))
            {
                if (value is not UnaryArithmeticValue
                    {
                        Kind: UnaryArithmeticKind.Sin or UnaryArithmeticKind.Cos
                    } unary
                    || unary.Uses.Count == 0
                    || !IsSupported(intrinsicEmitter, unary.ArithmeticBasicValueType))
                {
                    continue;
                }

                var partnerKind = unary.Kind == UnaryArithmeticKind.Sin
                    ? UnaryArithmeticKind.Cos
                    : UnaryArithmeticKind.Sin;
                if (pending.TryGetValue((unary.Value, partnerKind), out var partner)
                    && partner.Flags == unary.Flags)
                {
                    pending.Remove((unary.Value, partnerKind));
                    _first[partner] = unary.Kind == UnaryArithmeticKind.Sin
                        ? (unary, partner)
                        : (partner, unary);
                    _second.Add(unary);
                }
                else
                {
                    pending.TryAdd((unary.Value, unary.Kind), unary);
                }
            }
        }
    }

    /// <summary>
    /// Returns true if the language computes sine and cosine of the given type
    /// at once. Half values are computed in single precision and stay apart.
    /// </summary>
    private static bool IsSupported(
        IntrinsicEmitter intrinsicEmitter,
        ArithmeticBasicValueType type) =>
        type is ArithmeticBasicValueType.Float32 or ArithmeticBasicValueType.Float64
        && intrinsicEmitter.EmitSinCos("x", "s", "c", type) is not null;

    /// <summary>
    /// Returns true if the given value belongs to a pair.
    /// </summary>
    public bool Contains(Value value) =>
        _first.ContainsKey(value) || _second.Contains(value);

    /// <summary>
    /// Returns true if the given value is placed second in its pair: it has
    /// already been assigned by the sincos statement of the first value.
    /// </summary>
    public bool IsSecond(Value value) => _second.Contains(value);

    /// <summary>
    /// Returns the sine and the cosine of the pair if the given value is
    /// placed first in its pair.
    /// </summary>
    public bool TryGetPair(
        Value value,
        out UnaryArithmeticValue sin,
        out UnaryArithmeticValue cos)
    {
        if (_first.TryGetValue(value, out var pair))
        {
            (sin, cos) = pair;
            return true;
        }
        sin = cos = null!;
        return false;
    }
}
