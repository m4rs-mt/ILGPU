// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ValueTupleKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// A structure holding a view between a padded and a reordered tuple.
/// </summary>
// Only kernels read the fields, so the C# compiler can't see an assignment.
#pragma warning disable CS0649
struct TupleViewHolder
{
    public int A;
    public (int, int) P;
    public ArrayView<long> V;
    public (byte, short, long, byte) T;
    public byte B;
}
#pragma warning restore CS0649

/// <summary>
/// A structure holding a view of nested tuples, whose elements kernels read at the
/// layout of the compiler.
/// </summary>
#pragma warning disable CS0649
struct TupleElementViewHolder
{
    public int A;
    public ArrayView<(int, (int, int))> V;
}
#pragma warning restore CS0649

/// <summary>
/// ValueTuple creation and access kernels.
/// </summary>
static class ValueTupleKernels
{
    public static void TupleCreateKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> intOutput,
        ArrayView1D<float, Stride1D.Dense> floatOutput)
    {
        var tuple = (index.X * 2, index.X * 3.0f);
        intOutput[index] = tuple.Item1;
        floatOutput[index] = tuple.Item2;
    }

    static (int, float) CreateTuple(int a, float b)
    {
        return (a + 1, b + 1.0f);
    }

    public static void TuplePassKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> intOutput,
        ArrayView1D<float, Stride1D.Dense> floatOutput)
    {
        var tuple = CreateTuple(index.X, (float)index.X);
        intOutput[index] = tuple.Item1;
        floatOutput[index] = tuple.Item2;
    }

    /// <summary>
    /// Reads and writes buffers of tuples and takes a nested tuple parameter
    /// behind an int parameter. The runtime aligns the nested tuples to 8 bytes
    /// and pads the tuple of three floats to 16 bytes, which the native
    /// structures follow.
    /// </summary>
    public static void HostTupleKernel(
        Index1D index,
        ArrayView<(int, (int, int))> tuples,
        int scale,
        (int, (int, int)) parameter,
        ArrayView<(float, float, float)> floats)
    {
        var t = tuples[index];
        tuples[index] = (
            t.Item1 * scale,
            (t.Item2.Item1 + parameter.Item1, t.Item2.Item2 + parameter.Item2.Item2));
        var f = floats[index];
        floats[index] = (f.Item3, f.Item1, f.Item2 * scale);
    }

    /// <summary>
    /// Takes a tuple whose long comes first in the runtime layout and a
    /// structure holding a view next to tuples, which launchers marshal field by
    /// field.
    /// </summary>
    public static void TupleParameterKernel(
        Index1D index,
        (int, long) pair,
        TupleViewHolder holder)
    {
        holder.V[index] = pair.Item1 + pair.Item2 + holder.A + holder.P.Item2 +
            holder.T.Item1 + holder.T.Item2 + holder.T.Item3 + holder.T.Item4 +
            holder.B;
    }

    /// <summary>
    /// Takes a structure holding a view of nested tuples.
    /// </summary>
    public static void TupleElementViewKernel(
        Index1D index,
        TupleElementViewHolder holder)
    {
        var t = holder.V[index];
        holder.V[index] = (t.Item1 + holder.A, t.Item2);
    }
}
