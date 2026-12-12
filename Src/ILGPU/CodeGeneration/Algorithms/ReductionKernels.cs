// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ReductionKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime;
using ILGPU.ScanReduce;
using System;
using System.ComponentModel;

namespace ILGPU.CodeGeneration.Algorithms;

/// <summary>
/// Device code of the reduction of <c>ILGPU.ScanReduce.Reduction</c>, which ILGPUC
/// compiles at each call of the algorithm.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ReductionKernels
{
    /// <summary>
    /// Reduces all elements of the input into the first element of the output, for
    /// any grid and group size: every thread combines the elements of a bounded
    /// grid-stride loop over the input with <paramref name="apply"/>, starting with
    /// <paramref name="identity"/>, the group combines the values of its threads with
    /// <see cref="Group.Reduce{T}(T, T, Func{T, T, T})"/>, and the first thread of
    /// every group applies the value of its group to the output with
    /// <paramref name="atomicApply"/>.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TStride">The stride of the input view.</typeparam>
    /// <param name="input">The input elements to reduce.</param>
    /// <param name="output">
    /// The output view, whose first element holds the identity before the launch.
    /// </param>
    /// <param name="identity">The neutral element of the operation.</param>
    /// <param name="apply">
    /// The reduction operation, which reaches the group collective unwrapped.
    /// </param>
    /// <param name="atomicApply">The atomic reduction operation.</param>
    public static void Reduce<T, TStride>(
        ArrayView1D<T, TStride> input,
        ArrayView<T> output,
        T identity,
        Func<T, T, T> apply,
        AtomicApplyAction<T> atomicApply)
        where T : unmanaged
        where TStride : struct, IStride1D
    {
        // The loop lives in its own method: a delegate parameter that is read after
        // a loop reaches the collective through the phi of the loop header, which
        // the frontend cannot resolve to the operation statically
        var value = Accumulate(input, identity, apply);

        // Every thread of the group reaches the collective once, also the threads
        // that read no element and contribute the identity
        var groupValue = Group.Reduce(value, identity, apply);
        if (Group.IsFirstThread)
            atomicApply(ref output[0], groupValue);
    }

    /// <summary>
    /// Combines the elements of a bounded grid-stride loop over the input with the
    /// given operation, starting with the identity.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TStride">The stride of the input view.</typeparam>
    /// <param name="input">The input elements.</param>
    /// <param name="identity">The neutral element of the operation.</param>
    /// <param name="apply">The reduction operation.</param>
    /// <returns>
    /// The combined value of the elements of this thread, or the identity if the
    /// thread reads no element.
    /// </returns>
    private static T Accumulate<T, TStride>(
        ArrayView1D<T, TStride> input,
        T identity,
        Func<T, T, T> apply)
        where T : unmanaged
        where TStride : struct, IStride1D
    {
        // A for loop and not Grid.ForEachIndex: the loop body invokes a delegate
        // parameter, which a lambda cannot capture in device code
        // The number of elements is the extent of the view, not its strided length
        var value = identity;
        long length = input.Extent.Size;
        long stride = Grid.GridStrideLoopStride;
        for (long i = Grid.GlobalThreadIndex; i < length; i += stride)
            value = apply(value, input[i]);
        return value;
    }
}
