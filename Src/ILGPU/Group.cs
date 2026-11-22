// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2017-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Group.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Intrinsic;
using ILGPU.RadixSort;
using ILGPU.Runtime;
using System;
using System.Runtime.CompilerServices;

namespace ILGPU;

/// <summary>
/// Contains general grid functions.
/// </summary>
public static partial class Group
{
    #region Properties

    /// <summary>
    /// Returns the linear index withing the scheduled thread group.
    /// </summary>
    /// <returns>The linear group index.</returns>
    public static int Index
    {
        [GroupIntrinsic]
        get => throw new InvalidKernelOperationException();
    }

    /// <summary>
    /// Returns the dimension of the number of threads per group per grid element
    /// in the scheduled thread grid.
    /// </summary>
    /// <remarks>
    /// The value is the group size of the launch in every group of an
    /// implicitly grouped launch, including its partial last group. CUDA, ROCm
    /// and OpenCL launch one group of exactly the number of threads when the
    /// launch fits in a group (at most the maximum group size of the kernel,
    /// which is at most that of the accelerator), so the value is that number
    /// then and not the default group size; Metal and the CPU launch groups of
    /// the default group size and a partial last group.
    /// </remarks>
    /// <returns>The thread dimension for a single group.</returns>
    public static int Dimension
    {
        [GroupIntrinsic]
        get => throw new InvalidKernelOperationException();
    }

    /// <summary>
    /// Returns true if the current thread is the first in the group.
    /// </summary>
    public static bool IsFirstThread => Index == 0;

    /// <summary>
    /// Returns true if the current thread is the last in the group.
    /// </summary>
    public static bool IsLastThread => Index == Dimension - 1;

    /// <summary>
    /// Returns a thread bit mask including all threads in this group.
    /// </summary>
    public static int Mask => Dimension - 1;

    #endregion

    #region Barriers

    /// <summary>
    /// Executes a thread barrier.
    /// </summary>
    [GroupIntrinsic]
    public static void Barrier() => throw new InvalidKernelOperationException();

    /// <summary>
    /// Executes a thread barrier and returns the number of threads for which
    /// the predicate evaluated to true.
    /// </summary>
    /// <param name="predicate">The predicate to check.</param>
    /// <returns>
    /// The number of threads for which the predicate evaluated to true.
    /// </returns>
    /// <remarks>
    /// All threads of the group must call this function, as with
    /// <see cref="Barrier"/>. Shared-memory writes made by the threads before the
    /// call are visible to all threads of the group after it, and every thread
    /// receives the same result. Threads that have already returned from the
    /// kernel, such as the threads beyond the extent of an automatically grouped
    /// launch, do not take part, except on OpenCL, where every work-item of the
    /// work-group must reach the call.
    /// </remarks>
    [GroupIntrinsic]
    public static int BarrierPopCount(bool predicate) =>
        throw new InvalidKernelOperationException();

    /// <summary>
    /// Executes a thread barrier and returns true if the predicate evaluated to
    /// true for all threads in the group.
    /// </summary>
    /// <param name="predicate">The predicate to check.</param>
    /// <returns>
    /// True, if the predicate evaluated to true for all threads in the group.
    /// </returns>
    /// <remarks>
    /// All threads of the group must call this function, as with
    /// <see cref="Barrier"/>. Shared-memory writes made by the threads before the
    /// call are visible to all threads of the group after it, and every thread
    /// receives the same result. Threads that have already returned from the
    /// kernel, such as the threads beyond the extent of an automatically grouped
    /// launch, do not take part, except on OpenCL, where every work-item of the
    /// work-group must reach the call.
    /// </remarks>
    [GroupIntrinsic]
    public static bool BarrierAnd(bool predicate) =>
        throw new InvalidKernelOperationException();

    /// <summary>
    /// Executes a thread barrier and returns true if the predicate evaluated to
    /// true for any thread in the group.
    /// </summary>
    /// <param name="predicate">The predicate to check.</param>
    /// <returns>
    /// True, if the predicate evaluated to true for any thread in the group.
    /// </returns>
    /// <remarks>
    /// All threads of the group must call this function, as with
    /// <see cref="Barrier"/>. Shared-memory writes made by the threads before the
    /// call are visible to all threads of the group after it, and every thread
    /// receives the same result. Threads that have already returned from the
    /// kernel, such as the threads beyond the extent of an automatically grouped
    /// launch, do not take part, except on OpenCL, where every work-item of the
    /// work-group must reach the call.
    /// </remarks>
    [GroupIntrinsic]
    public static bool BarrierOr(bool predicate) =>
        throw new InvalidKernelOperationException();

    #endregion

    #region Broadcast

    /// <summary>
    /// Performs a broadcast operation that broadcasts the given value from the first
    /// thread to all other threads in the group.
    /// </summary>
    /// <param name="value">The value to broadcast.</param>
    /// <remarks>
    /// <para>
    /// Note that the group index must be the same for all threads in the group.
    /// </para>
    /// <para>
    /// In groups of more than one warp, the threads of the group synchronize in the
    /// broadcast with group barriers, which also order their shared memory
    /// accesses (except in the native work-group broadcast that ILGPU emits on
    /// OpenCL). In groups of at most one warp, explicitly grouped kernels of a
    /// warp size known at compile time (CUDA, ROCm, Metal, and the Intel and AMD
    /// OpenCL targets) run a single-warp variant, in which the broadcast is a warp
    /// broadcast without a barrier that orders no memory accesses. Call
    /// <see cref="Barrier"/> to order shared memory accesses in every group.
    /// </para>
    /// </remarks>
    [GroupIntrinsic]
    public static T Broadcast<T>(FirstThreadValue<T> value) where T : unmanaged =>
        throw new InvalidKernelOperationException();

    /// <summary>
    /// Performs a broadcast operation that broadcasts the given value from the last
    /// thread to all other threads in the group.
    /// </summary>
    /// <param name="value">The value to broadcast.</param>
    /// <remarks>
    /// <para>
    /// Note that the group index must be the same for all threads in the group.
    /// </para>
    /// <para>
    /// In groups of more than one warp, the threads of the group synchronize in the
    /// broadcast with group barriers, which also order their shared memory
    /// accesses (except in the native work-group broadcast that ILGPU emits on
    /// OpenCL). In groups of at most one warp, explicitly grouped kernels of a
    /// warp size known at compile time (CUDA, ROCm, Metal, and the Intel and AMD
    /// OpenCL targets) run a single-warp variant, in which the broadcast is a warp
    /// broadcast without a barrier that orders no memory accesses. Call
    /// <see cref="Barrier"/> to order shared memory accesses in every group.
    /// </para>
    /// </remarks>
    [GroupIntrinsic]
    public static T Broadcast<T>(LastThreadValue<T> value) where T : unmanaged =>
        throw new InvalidKernelOperationException();

    /// <summary>
    /// Performs a broadcast operation that broadcasts the given value from the specified
    /// thread to all other threads in the group.
    /// </summary>
    /// <param name="value">The value to broadcast.</param>
    /// <param name="threadIndex">The thread index within the group to read from.</param>
    /// <remarks>
    /// <para>
    /// Note that the group index must be the same for all threads in the group.
    /// </para>
    /// <para>
    /// In groups of more than one warp, the threads of the group synchronize in the
    /// broadcast with group barriers, which also order their shared memory
    /// accesses (except in the native work-group broadcast that ILGPU emits on
    /// OpenCL). In groups of at most one warp, explicitly grouped kernels of a
    /// warp size known at compile time (CUDA, ROCm, Metal, and the Intel and AMD
    /// OpenCL targets) run a single-warp variant, in which the broadcast is a warp
    /// broadcast without a barrier that orders no memory accesses. Call
    /// <see cref="Barrier"/> to order shared memory accesses in every group.
    /// </para>
    /// </remarks>
    [GroupIntrinsic]
    public static T Broadcast<T>(T value, int threadIndex)
        where T : unmanaged =>
        throw new InvalidKernelOperationException();

    #endregion

    #region Shared Memory

    /// <summary>
    /// Allocates a single element in shared memory.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <returns>An allocated element in shared memory.</returns>
    /// <remarks>
    /// Each call site of this method yields one buffer per group and kernel, also
    /// in a helper that a kernel calls or inlines more than once: every call of
    /// the helper returns the same buffer. A helper that stores to its buffer
    /// again must wait with a group barrier until all threads have read the
    /// values of the previous call.
    /// </remarks>
    [GroupIntrinsic]
    public static ref T GetSharedMemory<T>() where T : unmanaged =>
        throw new InvalidKernelOperationException();

    /// <summary>
    /// Allocates a chunk of shared memory with the specified number of elements.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="extent">The extent (number of elements to allocate).</param>
    /// <returns>An allocated region of shared memory.</returns>
    /// <remarks>
    /// Each call site of this method yields one buffer per group and kernel, also
    /// in a helper that a kernel calls or inlines more than once: every call of
    /// the helper returns the same buffer. A helper that stores to its buffer
    /// again must wait with a group barrier until all threads have read the
    /// values of the previous call.
    /// </remarks>
    [GroupIntrinsic]
    public static ArrayView<T> GetSharedMemory<T>(int extent) where T : unmanaged =>
        throw new InvalidKernelOperationException();

    /// <summary>
    /// Allocates a chunk of shared memory with the specified number of elements.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TStride">The shared memory stride.</typeparam>
    /// <param name="extent">The extent (number of elements to allocate).</param>
    /// <returns>An allocated region of shared memory.</returns>
    /// <remarks>
    /// Each call site of this method yields one buffer per group and kernel, also
    /// in a helper that a kernel calls or inlines more than once: every call of
    /// the helper returns the same buffer. A helper that stores to its buffer
    /// again must wait with a group barrier until all threads have read the
    /// values of the previous call.
    /// </remarks>
    [GroupIntrinsic]
    public static ArrayView2D<T, TStride> GetSharedMemory2D<T, TStride>(Index2D extent)
        where T : unmanaged
        where TStride : struct, IStride2D<TStride> =>
        throw new InvalidKernelOperationException();

    /// <summary>
    /// Allocates a chunk of shared memory with the specified number of elements.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TStride">The shared memory stride.</typeparam>
    /// <param name="extent">The extent (number of elements to allocate).</param>
    /// <returns>An allocated region of shared memory.</returns>
    /// <remarks>
    /// The buffer is allocated by a call site in this method, which yields one
    /// buffer per group and kernel: every call of this method with the same type
    /// arguments in a kernel returns the same buffer. A kernel that stores to the
    /// buffer again must wait with a group barrier until all threads have read
    /// the values of the previous call.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ArrayView3D<T, TStride> GetSharedMemory3D<T, TStride>(Index3D extent)
        where T : unmanaged
        where TStride : struct, IStride3D<TStride>
    {
        var stride = TStride.FromExtent(extent);
        int totalLength = stride.ComputeBufferLength(extent);
        var localPerThread = GetSharedMemory<T>(totalLength);
        return localPerThread.AsDense().As3DView(extent, stride);
    }

    /// <summary>
    /// Allocates a single element of the given element type for each thread in the
    /// current group.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <returns>
    /// An allocated region of shared memory holding a single element per thread.
    /// </returns>
    /// <remarks>
    /// Each call site of this method yields one buffer per group and kernel, also
    /// in a helper that a kernel calls or inlines more than once: every call of
    /// the helper returns the same buffer. A helper that stores to its buffer
    /// again must wait with a group barrier until all threads have read the
    /// values of the previous call.
    /// </remarks>
    [GroupIntrinsic]
    public static ArrayView<T> GetSharedMemoryPerThread<T>() where T : unmanaged =>
        throw new InvalidKernelOperationException();

    /// <summary>
    /// Allocates a set of elements of the given element type for each thread in the
    /// current group.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="multiplier">The multiplier to use per element.</param>
    /// <returns>
    /// An allocated region of shared memory holding a set of elements per thread.
    /// </returns>
    /// <remarks>
    /// The multiplier has to be a positive compile-time constant. Each call site
    /// of this method yields one buffer per group and kernel, also in a helper
    /// that a kernel calls or inlines more than once: every call of the helper
    /// returns the same buffer. A helper that stores to its buffer again must
    /// wait with a group barrier until all threads have read the values of the
    /// previous call.
    /// </remarks>
    [GroupIntrinsic]
    public static ArrayView<T> GetSharedMemoryPerThread<T>(int multiplier)
        where T : unmanaged =>
        throw new InvalidKernelOperationException();

    /// <summary>
    /// Allocates a single element of the given element type for each warp in the
    /// current group.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <returns>
    /// An allocated region of shared memory holding a single element per warp.
    /// </returns>
    /// <remarks>
    /// Each call site of this method yields one buffer per group and kernel, also
    /// in a helper that a kernel calls or inlines more than once: every call of
    /// the helper returns the same buffer. A helper that stores to its buffer
    /// again must wait with a group barrier until all threads have read the
    /// values of the previous call.
    /// </remarks>
    [GroupIntrinsic]
    public static ArrayView<T> GetSharedMemoryPerWarp<T>() where T : unmanaged =>
        throw new InvalidKernelOperationException();

    #endregion

    #region Local Memory

    /// <summary>
    /// Allocates a sequence of elements in local memory per thread.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="extent">The extent (number of elements to allocate).</param>
    /// <returns>
    /// An allocated region of local memory for each thread in the group.
    /// </returns>
    /// <remarks>
    /// A call site of this method with a constant extent yields one buffer per
    /// thread and kernel, also in a helper that a kernel calls or inlines more than
    /// once: every call of the helper returns the same buffer. An extent that
    /// becomes a constant only after inlining yields one buffer per inlined call.
    /// If one extent in a kernel is not a constant yet when the allocations are
    /// lowered, the compiler inlines every inlinable helper of the whole kernel,
    /// also at the optimization level O0, not only the calls on the path to that
    /// allocation. An extent of zero or below is reported with its value.
    /// </remarks>
    [GroupIntrinsic]
    public static ArrayView<T> GetLocalMemoryPerThread<T>(int extent)
        where T : unmanaged =>
        throw new InvalidKernelOperationException();

    /// <summary>
    /// Allocates a 2D sequence of elements in local memory per thread.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TStride">The stride type.</typeparam>
    /// <param name="extent">The extent (number of elements to allocate).</param>
    /// <returns>
    /// An allocated region of local memory for each thread in the group.
    /// </returns>
    /// <remarks>
    /// Each inlined call of this method yields its own buffer per thread; a helper
    /// that a kernel calls without inlining it returns the same buffer from every
    /// call. The extent has to be a compile-time constant once this method is
    /// inlined.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ArrayView2D<T, TStride> GetLocalMemoryPerThread2D<T, TStride>(
        Index2D extent)
        where T : unmanaged
        where TStride : struct, IStride2D<TStride>
    {
        var stride = TStride.FromExtent(extent);
        int totalLength = stride.ComputeBufferLength(extent);
        var localPerThread = GetLocalMemoryPerThread<T>(totalLength);
        return localPerThread.AsDense().As2DView(extent, stride);
    }

    /// <summary>
    /// Allocates a 3D sequence of elements in local memory per thread.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TStride">The stride type.</typeparam>
    /// <param name="extent">The extent (number of elements to allocate).</param>
    /// <returns>
    /// An allocated region of local memory for each thread in the group.
    /// </returns>
    /// <remarks>
    /// Each inlined call of this method yields its own buffer per thread; a helper
    /// that a kernel calls without inlining it returns the same buffer from every
    /// call. The extent has to be a compile-time constant once this method is
    /// inlined.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ArrayView3D<T, TStride> GetLocalMemoryPerThread3D<T, TStride>(
        Index3D extent)
        where T : unmanaged
        where TStride : struct, IStride3D<TStride>
    {
        var stride = TStride.FromExtent(extent);
        int totalLength = stride.ComputeBufferLength(extent);
        var localPerThread = GetLocalMemoryPerThread<T>(totalLength);
        return localPerThread.AsDense().As3DView(extent, stride);
    }

    #endregion

    #region Memory Fence

    /// <summary>
    /// A memory fence at the group level.
    /// </summary>
    [GroupIntrinsic]
    public static void MemoryFence() => throw new InvalidKernelOperationException();

    #endregion

    #region Reduce

    /// <summary>
    /// Performs a group-wide reduction. Result valid in first thread only.
    /// All threads of the group must call this function, as with
    /// <see cref="Barrier"/>. Threads that have already returned from the
    /// kernel, such as the threads beyond the extent of an automatically
    /// grouped launch, do not take part, except on OpenCL, where every
    /// work-item of the work-group must reach the call.
    /// </summary>
    /// <typeparam name="T">The value type to reduce.</typeparam>
    /// <param name="value">The value from this thread.</param>
    /// <param name="identity">
    /// The initial value of the reduction, which the reduction applies exactly
    /// once, usually the neutral element of the operation: 0 for <c>+</c>,
    /// <c>|</c> and <c>^</c>, 1 for <c>*</c>, all bits set for <c>&amp;</c>, and the
    /// largest or smallest value of the type for a minimum or a maximum.
    /// </param>
    /// <param name="operation">
    /// The operation, which must return one operation of its two operands: one of
    /// <c>+</c>, <c>*</c>, <c>&amp;</c>, <c>|</c> and <c>^</c>, or <c>Math.Min</c> or
    /// <c>Math.Max</c>, as in
    /// <c>(a, b) =&gt; a + b</c>. A kernel with any other operation does not compile.
    /// </param>
    /// <returns>The reduced value (valid in thread 0).</returns>
    /// <remarks>
    /// The result is <c>identity op value[0] op ... op value[n - 1]</c>, where
    /// <c>value[j]</c> is the value of thread <c>j</c> of a group of <c>n</c>
    /// threads: the identity is applied exactly once, also if it is not the neutral
    /// element of the operation, as the initial value of a CUB block reduction or
    /// of <c>std::reduce</c>. With the neutral element, the result is the
    /// combination of the values alone. Floats may be combined in any order.
    /// In groups of more than one warp, the threads of the group synchronize in the
    /// collective with group barriers, which also order their shared memory
    /// accesses (except in the native work-group functions that ILGPU emits on
    /// OpenCL). In groups of at most one warp, explicitly grouped kernels of a
    /// warp size known at compile time (CUDA, ROCm, Metal, and the Intel and AMD
    /// OpenCL targets) run a single-warp variant, in which the collective is a
    /// warp collective without a barrier that orders no memory accesses. Call
    /// <see cref="Barrier"/> to order shared memory accesses in every group.
    /// </remarks>
    [GroupIntrinsic]
    public static T Reduce<T>(T value, T identity, Func<T, T, T> operation)
        where T : unmanaged =>
        throw new InvalidKernelOperationException();

    /// <summary>
    /// Performs a group-wide reduction. Result broadcast to all threads.
    /// All threads of the group must call this function, as with
    /// <see cref="Barrier"/>. Threads that have already returned from the
    /// kernel, such as the threads beyond the extent of an automatically
    /// grouped launch, do not take part, except on OpenCL, where every
    /// work-item of the work-group must reach the call.
    /// </summary>
    /// <typeparam name="T">The value type to reduce.</typeparam>
    /// <param name="value">The value from this thread.</param>
    /// <param name="identity">
    /// The initial value of the reduction, which the reduction applies exactly
    /// once, usually the neutral element of the operation: 0 for <c>+</c>,
    /// <c>|</c> and <c>^</c>, 1 for <c>*</c>, all bits set for <c>&amp;</c>, and the
    /// largest or smallest value of the type for a minimum or a maximum.
    /// </param>
    /// <param name="operation">
    /// The operation, which must return one operation of its two operands: one of
    /// <c>+</c>, <c>*</c>, <c>&amp;</c>, <c>|</c> and <c>^</c>, or <c>Math.Min</c> or
    /// <c>Math.Max</c>, as in
    /// <c>(a, b) =&gt; a + b</c>. A kernel with any other operation does not compile.
    /// </param>
    /// <returns>The reduced value (available on all threads).</returns>
    /// <remarks>
    /// The result is <c>identity op value[0] op ... op value[n - 1]</c>, where
    /// <c>value[j]</c> is the value of thread <c>j</c> of a group of <c>n</c>
    /// threads: the identity is applied exactly once, also if it is not the neutral
    /// element of the operation, as the initial value of a CUB block reduction or
    /// of <c>std::reduce</c>. With the neutral element, the result is the
    /// combination of the values alone. Floats may be combined in any order.
    /// In groups of more than one warp, the threads of the group synchronize in the
    /// collective with group barriers, which also order their shared memory
    /// accesses (except in the native work-group functions that ILGPU emits on
    /// OpenCL). In groups of at most one warp, explicitly grouped kernels of a
    /// warp size known at compile time (CUDA, ROCm, Metal, and the Intel and AMD
    /// OpenCL targets) run a single-warp variant, in which the collective is a
    /// warp collective without a barrier that orders no memory accesses. Call
    /// <see cref="Barrier"/> to order shared memory accesses in every group.
    /// </remarks>
    [GroupIntrinsic]
    public static T AllReduce<T>(T value, T identity, Func<T, T, T> operation)
        where T : unmanaged =>
        throw new InvalidKernelOperationException();

    #endregion

    #region Scan

    /// <summary>
    /// Performs a group-wide inclusive prefix scan.
    /// All threads of the group must call this function, as with
    /// <see cref="Barrier"/>. Threads that have already returned from the
    /// kernel, such as the threads beyond the extent of an automatically
    /// grouped launch, do not take part, except on OpenCL, where every
    /// work-item of the work-group must reach the call.
    /// </summary>
    /// <typeparam name="T">The value type to scan.</typeparam>
    /// <param name="value">The value from this thread.</param>
    /// <param name="identity">
    /// The initial value of the scan, which the scan applies exactly once, usually
    /// the neutral element of the operation: 0 for <c>+</c>, <c>|</c> and <c>^</c>,
    /// 1 for <c>*</c>, all bits set for <c>&amp;</c>, and the largest or smallest
    /// value of the type for a minimum or a maximum.
    /// </param>
    /// <param name="operation">
    /// The operation, which must return one operation of its two operands: one of
    /// <c>+</c>, <c>*</c>, <c>&amp;</c>, <c>|</c> and <c>^</c>, or <c>Math.Min</c> or
    /// <c>Math.Max</c>, as in
    /// <c>(a, b) =&gt; a + b</c>. A kernel with any other operation does not compile.
    /// </param>
    /// <returns>The scanned value for this thread.</returns>
    /// <remarks>
    /// Thread <c>i</c> of the group receives
    /// <c>identity op value[0] op ... op value[i]</c>, where <c>value[j]</c> is the
    /// value of thread <c>j</c>: the identity is applied exactly once, also if it is
    /// not the neutral element of the operation, as the initial value of a CUB
    /// block scan or of <c>std::inclusive_scan</c>. With the neutral element, a
    /// thread receives the combination of the values alone. Floats may be
    /// combined in any order.
    /// In groups of more than one warp, the threads of the group synchronize in the
    /// collective with group barriers, which also order their shared memory
    /// accesses (except in the native work-group functions that ILGPU emits on
    /// OpenCL). In groups of at most one warp, explicitly grouped kernels of a
    /// warp size known at compile time (CUDA, ROCm, Metal, and the Intel and AMD
    /// OpenCL targets) run a single-warp variant, in which the collective is a
    /// warp collective without a barrier that orders no memory accesses. Call
    /// <see cref="Barrier"/> to order shared memory accesses in every group.
    /// </remarks>
    [GroupIntrinsic]
    public static T InclusiveScan<T>(T value, T identity, Func<T, T, T> operation)
        where T : unmanaged =>
        throw new InvalidKernelOperationException();

    /// <summary>
    /// Performs a group-wide exclusive prefix scan.
    /// The first thread receives the identity value.
    /// All threads of the group must call this function, as with
    /// <see cref="Barrier"/>. Threads that have already returned from the
    /// kernel, such as the threads beyond the extent of an automatically
    /// grouped launch, do not take part, except on OpenCL, where every
    /// work-item of the work-group must reach the call.
    /// </summary>
    /// <typeparam name="T">The value type to scan.</typeparam>
    /// <param name="value">The value from this thread.</param>
    /// <param name="identity">
    /// The initial value of the scan, which the scan applies exactly once, usually
    /// the neutral element of the operation: 0 for <c>+</c>, <c>|</c> and <c>^</c>,
    /// 1 for <c>*</c>, all bits set for <c>&amp;</c>, and the largest or smallest
    /// value of the type for a minimum or a maximum.
    /// </param>
    /// <param name="operation">
    /// The operation, which must return one operation of its two operands: one of
    /// <c>+</c>, <c>*</c>, <c>&amp;</c>, <c>|</c> and <c>^</c>, or <c>Math.Min</c> or
    /// <c>Math.Max</c>, as in
    /// <c>(a, b) =&gt; a + b</c>. A kernel with any other operation does not compile.
    /// </param>
    /// <returns>The scanned value for this thread.</returns>
    /// <remarks>
    /// The first thread of the group receives the identity, and thread <c>i</c> &gt;
    /// 0 receives <c>identity op value[0] op ... op value[i - 1]</c>, where
    /// <c>value[j]</c> is the value of thread <c>j</c>: the identity is applied
    /// exactly once, also if it is not the neutral element of the operation, as
    /// the initial value of a CUB block scan or of <c>std::exclusive_scan</c>.
    /// With the neutral element, a thread receives the combination of the values
    /// alone. Floats may be combined in any order.
    /// In groups of more than one warp, the threads of the group synchronize in the
    /// collective with group barriers, which also order their shared memory
    /// accesses (except in the native work-group functions that ILGPU emits on
    /// OpenCL). In groups of at most one warp, explicitly grouped kernels of a
    /// warp size known at compile time (CUDA, ROCm, Metal, and the Intel and AMD
    /// OpenCL targets) run a single-warp variant, in which the collective is a
    /// warp collective without a barrier that orders no memory accesses. Call
    /// <see cref="Barrier"/> to order shared memory accesses in every group.
    /// </remarks>
    [GroupIntrinsic]
    public static T ExclusiveScan<T>(T value, T identity, Func<T, T, T> operation)
        where T : unmanaged =>
        throw new InvalidKernelOperationException();

    #endregion

    #region RadixSort

    /// <summary>
    /// Performs a group-wide radix sort pass.
    /// All threads of the group must call this function, as with
    /// <see cref="Barrier"/>. Threads that have already returned from the
    /// kernel, such as the threads beyond the extent of an automatically
    /// grouped launch, do not take part, except on OpenCL, where every
    /// work-item of the work-group must reach the call.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TRadixSortOperation">The radix sort operation.</typeparam>
    /// <param name="value">The original value in the current lane.</param>
    /// <returns>The sorted value in the current lane.</returns>
    [GroupIntrinsic]
    public static T RadixSort<T, TRadixSortOperation>(T value)
        where T : unmanaged
        where TRadixSortOperation : struct, IRadixSortOperation<T> =>
        throw new InvalidKernelOperationException();

    #endregion
}
