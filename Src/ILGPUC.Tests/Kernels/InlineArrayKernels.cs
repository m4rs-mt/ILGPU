// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InlineArrayKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using System;
using System.Runtime.CompilerServices;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// An inline array of four integers.
/// </summary>
[InlineArray(4)]
public struct InlineInt4
{
    private int _element0;
}

/// <summary>
/// Kernel definitions for element accesses of inline arrays through read-only
/// references and spans.
/// </summary>
static class InlineArrayKernels
{
    static readonly InlineInt4 Values = MakeValues();

    static InlineInt4 MakeValues()
    {
        var values = new InlineInt4();
        for (int i = 0; i < 4; ++i)
            values[i] = 10 + i;
        return values;
    }

    static int ReadIn(in InlineInt4 values, int k) => values[k];

    static void Add(in int value, int amount) =>
        Unsafe.AsRef(in value) += amount;

    /// <summary>
    /// Reads elements of a static readonly field, a ref readonly local and an in
    /// parameter with constant and dynamic indices, and through read-only spans and
    /// foreach loops.
    /// </summary>
    public static void InlineArrayReadKernel(
        Index1D index,
        ArrayView<InlineInt4> inputs,
        ArrayView<int> output)
    {
        int k = index & 3;
        ref readonly InlineInt4 input = ref inputs[index];
        ReadOnlySpan<int> span = Values;
        int sum = Values[2] + Values[k] + input[1] + input[k] + span[k];
        sum += ReadIn(in input, 3 - k);
        foreach (var value in input)
            sum += value;
        output[index] = sum;
    }

    /// <summary>
    /// Writes elements of a local inline array with dynamic indices through a
    /// span and a reference, and through the reference that <c>Unsafe.AsRef</c>
    /// returns for an in parameter.
    /// </summary>
    public static void InlineArraySpanWriteKernel(
        Index1D index,
        ArrayView<InlineInt4> inputs,
        ArrayView<InlineInt4> outputs)
    {
        int k = index & 3;
        var values = inputs[index];
        Span<int> span = values;
        span[k] += 1000;
        ref int element = ref values[3 - k];
        element += 100;
        Add(in values[0], k);
        outputs[index] = values;
    }
}
