// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2019-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Reduction.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.CodeGeneration;
using ILGPU.CodeGeneration.Algorithms;
using ILGPU.Initialization;
using ILGPU.Runtime;
using System;
using System.Runtime.CompilerServices;

namespace ILGPU.ScanReduce;

/// <summary>
/// Reduce functionality for accelerators.
/// </summary>
/// <remarks>
/// ILGPUC compiles each call of a reduction as the call site of its kernels,
/// completed with the operations of the call. The operation <c>apply</c> must return
/// one operation of its two operands: +, *, &amp;, |, ^, Math.Min or Math.Max, as in
/// <c>(a, b) =&gt; a + b</c>. The reduction combines the values of each group with
/// a group collective, which supports no other operation; ILGPUC reports other
/// operations, and operations on structures that the collectives cannot treat as
/// one scalar value, as error ILGPU1223.
/// </remarks>
public static class Reduction
{
    #region Planning

    /// <summary>
    /// Adds the temporary buffer of one reduction that returns its value
    /// (<see cref="Reduce{T}(AcceleratorStream, ArrayView{T}, T, Func{T, T, T},
    /// AtomicApplyAction{T})"/>) to the given builder, for example to the builder of
    /// <see cref="AcceleratorStream.ConfigureTemporaryBuffers"/>. The reductions that
    /// write into an output view need no temporary buffer.
    /// </summary>
    /// <typeparam name="T">The element type of the reduction.</typeparam>
    /// <param name="builder">The allocation builder.</param>
    [NotInsideKernel]
    public static void AddReduceBuffer<T>(this AllocationBuilder builder)
        where T : unmanaged =>
        builder.AddBuffer<T>(1);

    #endregion

    #region Lambda-Based Entry Points

    /// <summary>
    /// Reduces the elements of the input to one value and returns it.
    /// </summary>
    /// <typeparam name="T">The underlying type of the reduction.</typeparam>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="input">The input elements to reduce.</param>
    /// <param name="identity">
    /// The neutral element of the operation, such as 0 for an addition. The
    /// reduction combines it with the elements several times, so any other value
    /// gives unspecified results.
    /// </param>
    /// <param name="apply">
    /// The binary reduction operation: one operation of the two operands: +, *, &amp;,
    /// |, ^, Math.Min or Math.Max, as in <c>(a, b) =&gt; a + b</c>. The algorithm
    /// combines values with group and warp collectives, which support no other
    /// operation; ILGPUC reports other operations, and operations on structures
    /// that the collectives cannot treat as one scalar value, as error ILGPU1223.
    /// </param>
    /// <param name="atomicApply">
    /// The atomic form of <paramref name="apply"/>, such as
    /// <c>(ref int target, int value) =&gt; Atomic.Add(ref target, value)</c>.
    /// </param>
    /// <returns>The reduced value.</returns>
    /// <remarks>
    /// The call waits for the result. It takes a temporary buffer of one element
    /// from the temporary buffers of the stream
    /// (<see cref="AcceleratorStream.ConfigureTemporaryBuffers"/>; plan it with
    /// <see cref="AddReduceBuffer{T}(AllocationBuilder)"/>). Without configured
    /// temporary buffers, the call allocates its own memory and completes
    /// synchronously.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="input"/> is empty.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The configured temporary buffers of the stream are exhausted.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, CompiledAtCallSite]
    public static T Reduce<T>(
        this AcceleratorStream stream,
        ArrayView<T> input,
        T identity,
        Func<T, T, T> apply,
        AtomicApplyAction<T> atomicApply)
        where T : unmanaged
    {
        AlgorithmSupport.ThrowNotCompiled("Reduction.Reduce");
        return stream.Reduce<T, Stride1D.Dense>(
            input.AsDense(),
            identity,
            apply,
            atomicApply);
    }

    /// <summary>
    /// Reduces the elements of the input to one value and returns it.
    /// </summary>
    /// <typeparam name="T">The underlying type of the reduction.</typeparam>
    /// <typeparam name="TStride">The 1D stride of the input view.</typeparam>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="input">The input elements to reduce.</param>
    /// <param name="identity">
    /// The neutral element of the operation, such as 0 for an addition. The
    /// reduction combines it with the elements several times, so any other value
    /// gives unspecified results.
    /// </param>
    /// <param name="apply">
    /// The binary reduction operation: one operation of the two operands: +, *, &amp;,
    /// |, ^, Math.Min or Math.Max, as in <c>(a, b) =&gt; a + b</c>. The algorithm
    /// combines values with group and warp collectives, which support no other
    /// operation; ILGPUC reports other operations, and operations on structures
    /// that the collectives cannot treat as one scalar value, as error ILGPU1223.
    /// </param>
    /// <param name="atomicApply">
    /// The atomic form of <paramref name="apply"/>, such as
    /// <c>(ref int target, int value) =&gt; Atomic.Add(ref target, value)</c>.
    /// </param>
    /// <returns>The reduced value.</returns>
    /// <remarks>
    /// The call waits for the result. It takes a temporary buffer of one element
    /// from the temporary buffers of the stream
    /// (<see cref="AcceleratorStream.ConfigureTemporaryBuffers"/>; plan it with
    /// <see cref="AddReduceBuffer{T}(AllocationBuilder)"/>). Without configured
    /// temporary buffers, the call allocates its own memory and completes
    /// synchronously.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="input"/> is empty.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The configured temporary buffers of the stream are exhausted.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, CompiledAtCallSite]
    public static T Reduce<T, TStride>(
        this AcceleratorStream stream,
        ArrayView1D<T, TStride> input,
        T identity,
        Func<T, T, T> apply,
        AtomicApplyAction<T> atomicApply)
        where T : unmanaged
        where TStride : struct, IStride1D
    {
        AlgorithmSupport.ThrowNotCompiled("Reduction.Reduce");
        AlgorithmSupport.ThrowIfEmpty(input.Extent.Size, nameof(input));
        using var output = stream.AllocateTemporary<T>(1);
        stream.Reduce(input, output.View, identity, apply, atomicApply);

        T result = default;
        output.View.CopyToCPU(stream, ref result, 1);
        return result;
    }

    /// <summary>
    /// Reduces the elements of the input to one value in the first element of the
    /// output.
    /// </summary>
    /// <typeparam name="T">The underlying type of the reduction.</typeparam>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="input">The input elements to reduce.</param>
    /// <param name="output">
    /// The output view, whose first element receives the reduced value.
    /// </param>
    /// <param name="identity">
    /// The neutral element of the operation, such as 0 for an addition. The
    /// reduction combines it with the elements several times, so any other value
    /// gives unspecified results.
    /// </param>
    /// <param name="apply">
    /// The binary reduction operation: one operation of the two operands: +, *, &amp;,
    /// |, ^, Math.Min or Math.Max, as in <c>(a, b) =&gt; a + b</c>. The algorithm
    /// combines values with group and warp collectives, which support no other
    /// operation; ILGPUC reports other operations, and operations on structures
    /// that the collectives cannot treat as one scalar value, as error ILGPU1223.
    /// </param>
    /// <param name="atomicApply">
    /// The atomic form of <paramref name="apply"/>, such as
    /// <c>(ref int target, int value) =&gt; Atomic.Add(ref target, value)</c>.
    /// </param>
    /// <remarks>
    /// The call needs no temporary buffer and runs asynchronously on the stream.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="input"/> or <paramref name="output"/> is empty.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, CompiledAtCallSite]
    public static void Reduce<T>(
        this AcceleratorStream stream,
        ArrayView<T> input,
        ArrayView<T> output,
        T identity,
        Func<T, T, T> apply,
        AtomicApplyAction<T> atomicApply)
        where T : unmanaged
    {
        AlgorithmSupport.ThrowNotCompiled("Reduction.Reduce");
        stream.Reduce<T, Stride1D.Dense>(
            input.AsDense(),
            output,
            identity,
            apply,
            atomicApply);
    }

    /// <summary>
    /// Reduces the elements of the input to one value in the first element of the
    /// output.
    /// </summary>
    /// <typeparam name="T">The underlying type of the reduction.</typeparam>
    /// <typeparam name="TStride">The 1D stride of the input view.</typeparam>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="input">The input elements to reduce.</param>
    /// <param name="output">
    /// The output view, whose first element receives the reduced value.
    /// </param>
    /// <param name="identity">
    /// The neutral element of the operation, such as 0 for an addition. The
    /// reduction combines it with the elements several times, so any other value
    /// gives unspecified results.
    /// </param>
    /// <param name="apply">
    /// The binary reduction operation: one operation of the two operands: +, *, &amp;,
    /// |, ^, Math.Min or Math.Max, as in <c>(a, b) =&gt; a + b</c>. The algorithm
    /// combines values with group and warp collectives, which support no other
    /// operation; ILGPUC reports other operations, and operations on structures
    /// that the collectives cannot treat as one scalar value, as error ILGPU1223.
    /// </param>
    /// <param name="atomicApply">
    /// The atomic form of <paramref name="apply"/>, such as
    /// <c>(ref int target, int value) =&gt; Atomic.Add(ref target, value)</c>.
    /// </param>
    /// <remarks>
    /// The call needs no temporary buffer and runs asynchronously on the stream. It
    /// initializes the first element of the output with the identity and launches
    /// one kernel with a number of groups that depends only on the input length and
    /// the device; the launch chooses the group size that fits the kernel.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="input"/> or <paramref name="output"/> is empty.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, CompiledAtCallSite]
    public static void Reduce<T, TStride>(
        this AcceleratorStream stream,
        ArrayView1D<T, TStride> input,
        ArrayView<T> output,
        T identity,
        Func<T, T, T> apply,
        AtomicApplyAction<T> atomicApply)
        where T : unmanaged
        where TStride : struct, IStride1D
    {
        AlgorithmSupport.ThrowNotCompiled("Reduction.Reduce");
        AlgorithmSupport.ThrowIfEmpty(input.Extent.Size, nameof(input));
        AlgorithmSupport.ThrowIfEmpty(output.Length, nameof(output));

        // The first element of the output starts with the identity
        var target = output.SubView(0, 1);
        stream.Initialize(target, identity);

        // Groups of any size: the kernel loops over all elements of the input (its
        // extent, which is less than its length for strides above one)
        int numGroups = AlgorithmSupport.GetDefaultNumGroups(stream, input.Extent.Size);
        stream.Launch(KernelConfig.ForGroups(numGroups), index =>
            ReductionKernels.Reduce(input, target, identity, apply, atomicApply));
    }

    #endregion
}
