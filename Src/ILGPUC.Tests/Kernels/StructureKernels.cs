// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StructureKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Tests.Framework;
using System.Runtime.CompilerServices;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// A value with a bool flag, passed to kernels by value.
/// </summary>
public struct FlaggedValue
{
    public int Value;
    public bool Enabled;
}

/// <summary>
/// The element type of a view in <see cref="UnusedViews"/>, which no value of
/// the kernel taking it uses.
/// </summary>
public struct UnusedElement
{
    public int X;
    public long Y;
}

/// <summary>
/// Views of a tuple and of a structure next to an integer.
/// </summary>
public struct UnusedViews
{
    public ArrayView<(int, int)> Tuples;
    public ArrayView<UnusedElement> Elements;
    public int K;
}

/// <summary>
/// A structure with two bytes of padding between its fields.
/// </summary>
public struct ConstantPair
{
    public short A;
    public int B;
}

/// <summary>
/// An inline array of three structures with padding.
/// </summary>
[InlineArray(3)]
public struct ConstantPair3
{
    private ConstantPair _element0;
}

/// <summary>
/// An inline array of four integers.
/// </summary>
[InlineArray(4)]
public struct ConstantInt4
{
    private int _element0;
}

/// <summary>
/// An inline array of two inline arrays.
/// </summary>
[InlineArray(2)]
public struct ConstantInt4x2
{
    private ConstantInt4 _element0;
}

/// <summary>
/// A generic inline array of two elements.
/// </summary>
[InlineArray(2)]
public struct ConstantBuffer2<T>
{
    private T _element0;
}

/// <summary>
/// A structure holding a character next to an inline array.
/// </summary>
public struct ConstantCharHolder
{
    public char C;
    public int N;
    public ConstantInt4 Values;
}

/// <summary>
/// Kernel definitions for structure access tests.
/// </summary>
static class StructureKernels
{
    static readonly ConstantPair3 ConstantPairs = MakeConstantPairs();
    static readonly ConstantInt4x2 ConstantNested = MakeConstantNested();
    static readonly ConstantBuffer2<ConstantPair> ConstantBuffer =
        MakeConstantBuffer();
    static readonly ConstantCharHolder ConstantHolder = new() { C = 'Z', N = 3 };
    static readonly char ConstantChar = '\u00e9';

    static ConstantPair3 MakeConstantPairs()
    {
        var pairs = new ConstantPair3();
        for (int i = 0; i < 3; ++i)
            pairs[i] = new ConstantPair { A = (short)(20 + i), B = 30 + i };
        return pairs;
    }

    static ConstantInt4x2 MakeConstantNested()
    {
        var nested = new ConstantInt4x2();
        for (int i = 0; i < 2; ++i)
        {
            for (int j = 0; j < 4; ++j)
                nested[i][j] = 10 * i + j;
        }
        return nested;
    }

    static ConstantBuffer2<ConstantPair> MakeConstantBuffer()
    {
        var buffer = new ConstantBuffer2<ConstantPair>();
        buffer[0] = new ConstantPair { A = 40, B = 50 };
        buffer[1] = new ConstantPair { A = 41, B = 51 };
        return buffer;
    }

    static TestStruct ModifyStruct(TestStruct s)
    {
        s.X = s.X + 1;
        s.Y = s.Y + 10L;
        s.Z = (short)(s.Z + 100);
        s.W = s.W + 1000;
        return s;
    }

    /// <summary>
    /// Read/write struct fields.
    /// </summary>
    public static void StructFieldAccessKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        TestStruct input)
    {
        // Store a combination of struct fields
        data[index] = input.X + (int)input.Y + (int)input.Z + input.W;
    }

    /// <summary>
    /// Pass struct to helper by value, modify, and use returned value.
    /// </summary>
    public static void StructPassByValueKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        TestStruct input)
    {
        TestStruct modified = ModifyStruct(input);
        data[index] = modified.X + (int)modified.Y + (int)modified.Z + modified.W;
    }

    /// <summary>
    /// Build a struct locally (alloca) with per-field writes, then output
    /// a summary. This exercises LoadFieldAddress on local struct allocas,
    /// which is the vectorized LFA path on CPU.
    /// </summary>
    public static void StructLocalBuildKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int value)
    {
        TestStruct local;
        local.X = value;
        local.Y = value * 2L;
        local.Z = (short)(value * 3);
        local.W = value * 4;
        data[index] = local.X + (int)local.Y + (int)local.Z + local.W;
    }

    /// <summary>
    /// A bool kernel argument and a by-value struct argument with a bool field.
    /// </summary>
    public static void BoolArgumentKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        bool flag,
        FlaggedValue value)
    {
        data[index] = (flag ? 1 : 0) + (value.Enabled ? value.Value : 0);
    }

    /// <summary>
    /// A structure parameter holding views whose element types no value of the
    /// kernel uses. The generated source declares these element types.
    /// </summary>
    public static void UnusedViewParameterKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        UnusedViews views,
        int value)
    {
        data[index] = value + index;
    }

    /// <summary>
    /// Stores static readonly inline arrays of structures with padding, of inline
    /// arrays and of a generic element type, a structure holding a character, and
    /// a static readonly character. Their constants read every element of inline
    /// arrays as the first one, and the constants of characters failed with an
    /// internal compiler error.
    /// </summary>
    public static void StaticConstantKernel(
        Index1D index,
        ArrayView<ConstantPair3> pairs,
        ArrayView<ConstantInt4x2> nested,
        ArrayView<ConstantBuffer2<ConstantPair>> buffers,
        ArrayView<ConstantCharHolder> holders,
        ArrayView<int> data)
    {
        pairs[0] = ConstantPairs;
        nested[0] = ConstantNested;
        buffers[0] = ConstantBuffer;
        holders[0] = ConstantHolder;
        var copy = ConstantNested;
        data[0] = ConstantChar + copy[1][2];
    }
}
