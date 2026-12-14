// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2019-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Scanner.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.CodeGeneration;
using ILGPU.CodeGeneration.Algorithms;
using ILGPU.Runtime;
using System;
using System.Runtime.CompilerServices;

namespace ILGPU.ScanReduce;

/// <summary>
/// Contains extension methods for scan operations.
/// </summary>
/// <remarks>
/// A scan splits its input into one tile per group and launches its kernels with
/// <see cref="KernelConfig.ForGroups(long)"/>, so each launch chooses a group size
/// that fits its loaded kernel. The multi-pass scan reduces the tiles, scans their
/// sums with one group and then scans each tile; on accelerators that support
/// single-pass scans (<see cref="SupportsSinglePassScan(Accelerator)"/>), one kernel
/// does all of it. Without configured temporary buffers, a scan allocates and frees
/// its own memory and completes synchronously; plan it with
/// <see cref="AddScanBuffer{T}(AllocationBuilder, long)"/> for asynchronous
/// pipelines.
/// </remarks>
public static partial class Scanner
{
    #region Memory Management

    /// <summary>
    /// Returns true if the accelerator has the capability to perform single pass scans.
    /// </summary>
    /// <param name="accelerator">The current accelerator.</param>
    /// <returns>True if the accelerator supports single pass scans.</returns>
    [NotInsideKernel]
    public static bool SupportsSinglePassScan(this Accelerator accelerator) =>
        accelerator.AcceleratorType switch
        {
            AcceleratorType.Cuda => true,
            _ => false
        };

    /// <summary>
    /// Returns true if the stream has the capability to perform single pass scans.
    /// </summary>
    /// <param name="stream">The current accelerator stream.</param>
    /// <returns>True if the accelerator supports single pass scans.</returns>
    [NotInsideKernel]
    public static bool SupportsSinglePassScan(this AcceleratorStream stream) =>
        stream.Accelerator?.SupportsSinglePassScan() ?? false;

    /// <summary>
    /// Adds the temporary buffers of a scan of at most the given number of elements:
    /// the larger of the buffers of the multi-pass scan (one element per tile) and of
    /// the single-pass scan (one element and two counters), computed from the length
    /// and the constants of the device.
    /// </summary>
    /// <remarks>
    /// The multi-pass part plans one element per group that a scan of the given
    /// length may launch. A scan of n elements has at most that many tiles for every
    /// n up to the given length (its number of tiles is not monotone in n, but never
    /// exceeds its group count, which is), so the plan serves every scan of at most
    /// the given length on the stream.
    /// </remarks>
    /// <param name="allocationBuilder">The current allocation builder.</param>
    /// <param name="elementSize">The size of a single element.</param>
    /// <param name="length">The maximum number of elements to scan.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="elementSize"/> is less than 1, or <paramref name="length"/> is
    /// less than 1 or greater than <see cref="int.MaxValue"/>.
    /// </exception>
    [NotInsideKernel]
    public static void AddScanBuffer(
        this AllocationBuilder allocationBuilder,
        int elementSize,
        long length)
    {
        if (elementSize < 1)
            throw new ArgumentOutOfRangeException(nameof(elementSize), elementSize, null);
        AlgorithmSupport.ThrowIfEmpty(length, nameof(length));
        AlgorithmSupport.ThrowIfLongerThan(
            length,
            int.MaxValue,
            "Scanner.AddScanBuffer",
            nameof(length));

        // At least the number of tiles of every scan of at most length elements
        int numTiles = AlgorithmSupport.GetDefaultNumGroups(
            allocationBuilder.Stream,
            length);

        // Each buffer takes one more element (AllocationBuilder.AddBuffer)
        long multiPassBytes = (numTiles + 1L) * elementSize;
        long singlePassBytes = 2L * elementSize + 3L * sizeof(int);
        if (multiPassBytes >= singlePassBytes)
        {
            allocationBuilder.AddBuffer(elementSize, numTiles);
        }
        else
        {
            allocationBuilder.AddBuffer(elementSize, 1);
            allocationBuilder.AddBuffer<int>(2);
        }
    }

    /// <summary>
    /// Adds the temporary buffers of a scan of at most the given number of elements
    /// of the given type (see <see cref="AddScanBuffer(AllocationBuilder, int, long)"/>).
    /// </summary>
    /// <typeparam name="T">The element type to scan.</typeparam>
    /// <param name="allocationBuilder">The current allocation builder.</param>
    /// <param name="length">The maximum number of elements to scan.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="length"/> is less than 1 or greater than
    /// <see cref="int.MaxValue"/>.
    /// </exception>
    [NotInsideKernel]
    public static void AddScanBuffer<T>(
        this AllocationBuilder allocationBuilder,
        long length) where T : unmanaged =>
        allocationBuilder.AddScanBuffer(Interop.SizeOf<T>(), length);

    #endregion

    #region Lambda-Based Entry Points

    /// <summary>
    /// Performs an inclusive scan operation: element i of the target is
    /// <c>identity op source[0] op ... op source[i]</c>.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="source">The source view to read from.</param>
    /// <param name="target">
    /// The target view to write to (may be the source view). It may be shorter than
    /// the source view, which scans the first elements of the source.
    /// </param>
    /// <param name="identity">
    /// The neutral element of the operation, such as 0 for an addition. The scan
    /// combines it with the elements several times, so any other value gives
    /// unspecified results.
    /// </param>
    /// <param name="operation">
    /// One operation of the two operands: +, *, &amp;, |, ^, Math.Min or Math.Max, as
    /// in <c>(a, b) =&gt; a + b</c>. The algorithm combines values with group and warp
    /// collectives, which support no other operation; ILGPUC reports other
    /// operations, including operations on structures, as error ILGPU1223.
    /// </param>
    /// <remarks>
    /// Without configured temporary buffers, the scan allocates and frees its own
    /// memory and completes synchronously.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A view is empty, the target is longer than the source, or the source has more
    /// than <see cref="int.MaxValue"/> elements.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, CompiledAtCallSite]
    public static void InclusiveScan<T>(
        this AcceleratorStream stream,
        ArrayView<T> source,
        ArrayView<T> target,
        T identity,
        Func<T, T, T> operation)
        where T : unmanaged
    {
        AlgorithmSupport.ThrowNotCompiled("Scanner.InclusiveScan");
        GenericScan<T, Stride1D.Dense, Stride1D.Dense, ScanPredicates.InclusiveScan>(
            stream,
            source.AsDense(),
            target.AsDense(),
            identity,
            operation,
            "Scanner.InclusiveScan");
    }

    /// <summary>
    /// Performs an inclusive scan operation: element i of the target is
    /// <c>identity op source[0] op ... op source[i]</c>.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TSourceStride">The source view stride.</typeparam>
    /// <typeparam name="TTargetStride">The target view stride.</typeparam>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="source">The source view to read from.</param>
    /// <param name="target">
    /// The target view to write to (may be the source view). It may be shorter than
    /// the source view, which scans the first elements of the source.
    /// </param>
    /// <param name="identity">
    /// The neutral element of the operation, such as 0 for an addition. The scan
    /// combines it with the elements several times, so any other value gives
    /// unspecified results.
    /// </param>
    /// <param name="operation">
    /// One operation of the two operands: +, *, &amp;, |, ^, Math.Min or Math.Max, as
    /// in <c>(a, b) =&gt; a + b</c>. The algorithm combines values with group and warp
    /// collectives, which support no other operation; ILGPUC reports other
    /// operations, including operations on structures, as error ILGPU1223.
    /// </param>
    /// <remarks>
    /// Without configured temporary buffers, the scan allocates and frees its own
    /// memory and completes synchronously.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A view is empty, the target is longer than the source, or the source has more
    /// than <see cref="int.MaxValue"/> elements.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, CompiledAtCallSite]
    public static void InclusiveScan<T, TSourceStride, TTargetStride>(
        this AcceleratorStream stream,
        ArrayView1D<T, TSourceStride> source,
        ArrayView1D<T, TTargetStride> target,
        T identity,
        Func<T, T, T> operation)
        where T : unmanaged
        where TSourceStride : struct, IStride1D
        where TTargetStride : struct, IStride1D
    {
        AlgorithmSupport.ThrowNotCompiled("Scanner.InclusiveScan");
        GenericScan<T, TSourceStride, TTargetStride, ScanPredicates.InclusiveScan>(
            stream,
            source,
            target,
            identity,
            operation,
            "Scanner.InclusiveScan");
    }

    /// <summary>
    /// Performs an exclusive scan operation: element 0 of the target is the
    /// identity, and element i &gt; 0 is
    /// <c>identity op source[0] op ... op source[i - 1]</c>.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="source">The source view to read from.</param>
    /// <param name="target">
    /// The target view to write to (may be the source view). It may be shorter than
    /// the source view, which scans the first elements of the source.
    /// </param>
    /// <param name="identity">
    /// The neutral element of the operation, such as 0 for an addition. The scan
    /// combines it with the elements several times, so any other value gives
    /// unspecified results.
    /// </param>
    /// <param name="operation">
    /// One operation of the two operands: +, *, &amp;, |, ^, Math.Min or Math.Max, as
    /// in <c>(a, b) =&gt; a + b</c>. The algorithm combines values with group and warp
    /// collectives, which support no other operation; ILGPUC reports other
    /// operations, including operations on structures, as error ILGPU1223.
    /// </param>
    /// <remarks>
    /// Without configured temporary buffers, the scan allocates and frees its own
    /// memory and completes synchronously.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A view is empty, the target is longer than the source, or the source has more
    /// than <see cref="int.MaxValue"/> elements.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, CompiledAtCallSite]
    public static void ExclusiveScan<T>(
        this AcceleratorStream stream,
        ArrayView<T> source,
        ArrayView<T> target,
        T identity,
        Func<T, T, T> operation)
        where T : unmanaged
    {
        AlgorithmSupport.ThrowNotCompiled("Scanner.ExclusiveScan");
        GenericScan<T, Stride1D.Dense, Stride1D.Dense, ScanPredicates.ExclusiveScan>(
            stream,
            source.AsDense(),
            target.AsDense(),
            identity,
            operation,
            "Scanner.ExclusiveScan");
    }

    /// <summary>
    /// Performs an exclusive scan operation: element 0 of the target is the
    /// identity, and element i &gt; 0 is
    /// <c>identity op source[0] op ... op source[i - 1]</c>.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TSourceStride">The source view stride.</typeparam>
    /// <typeparam name="TTargetStride">The target view stride.</typeparam>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="source">The source view to read from.</param>
    /// <param name="target">
    /// The target view to write to (may be the source view). It may be shorter than
    /// the source view, which scans the first elements of the source.
    /// </param>
    /// <param name="identity">
    /// The neutral element of the operation, such as 0 for an addition. The scan
    /// combines it with the elements several times, so any other value gives
    /// unspecified results.
    /// </param>
    /// <param name="operation">
    /// One operation of the two operands: +, *, &amp;, |, ^, Math.Min or Math.Max, as
    /// in <c>(a, b) =&gt; a + b</c>. The algorithm combines values with group and warp
    /// collectives, which support no other operation; ILGPUC reports other
    /// operations, including operations on structures, as error ILGPU1223.
    /// </param>
    /// <remarks>
    /// Without configured temporary buffers, the scan allocates and frees its own
    /// memory and completes synchronously.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A view is empty, the target is longer than the source, or the source has more
    /// than <see cref="int.MaxValue"/> elements.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, CompiledAtCallSite]
    public static void ExclusiveScan<T, TSourceStride, TTargetStride>(
        this AcceleratorStream stream,
        ArrayView1D<T, TSourceStride> source,
        ArrayView1D<T, TTargetStride> target,
        T identity,
        Func<T, T, T> operation)
        where T : unmanaged
        where TSourceStride : struct, IStride1D
        where TTargetStride : struct, IStride1D
    {
        AlgorithmSupport.ThrowNotCompiled("Scanner.ExclusiveScan");
        GenericScan<T, TSourceStride, TTargetStride, ScanPredicates.ExclusiveScan>(
            stream,
            source,
            target,
            identity,
            operation,
            "Scanner.ExclusiveScan");
    }

    #endregion

    #region Core Implementation

    /// <summary>
    /// Checks the views and performs a scan with the single-pass scan if the
    /// accelerator supports it, and with the multi-pass scan otherwise.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TSourceStride">The source view stride.</typeparam>
    /// <typeparam name="TTargetStride">The target view stride.</typeparam>
    /// <typeparam name="TPredicate">The scan predicate type.</typeparam>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="source">The source view to read from.</param>
    /// <param name="target">The target view to write to.</param>
    /// <param name="identity">The identity element for the operation.</param>
    /// <param name="operation">The binary scan operation.</param>
    /// <param name="algorithm">The name of the public scan method.</param>
    [NotInsideKernel]
    private static void GenericScan<T, TSourceStride, TTargetStride, TPredicate>(
        AcceleratorStream stream,
        ArrayView1D<T, TSourceStride> source,
        ArrayView1D<T, TTargetStride> target,
        T identity,
        Func<T, T, T> operation,
        string algorithm)
        where T : unmanaged
        where TSourceStride : struct, IStride1D
        where TTargetStride : struct, IStride1D
        where TPredicate : struct, IScanPredicate
    {
        // Strided views span more elements of their buffers than they contain (their
        // Length), so the scan counts the elements of their extents
        long sourceLength = source.Extent.X;
        long targetLength = target.Extent.X;
        AlgorithmSupport.ThrowIfEmpty(sourceLength, nameof(source));
        AlgorithmSupport.ThrowIfLongerThan(
            sourceLength,
            int.MaxValue,
            algorithm,
            nameof(source));
        AlgorithmSupport.ThrowIfTargetLonger(sourceLength, targetLength, nameof(target));
        AlgorithmSupport.ThrowIfEmpty(targetLength, nameof(target));

        // The scan of the first targetLength elements of the source
        long numElements = targetLength;
        if (SupportsSinglePassScan(stream))
        {
            SinglePass<T, TSourceStride, TTargetStride, TPredicate>(
                stream,
                source,
                target,
                numElements,
                identity,
                operation);
        }
        else
        {
            MultiPass<T, TSourceStride, TTargetStride, TPredicate>(
                stream,
                source,
                target,
                numElements,
                identity,
                operation);
        }
    }

    /// <summary>
    /// Performs a single-pass scan: one kernel whose groups can all be resident at
    /// once, each of which scans one tile after the tiles before it are reduced.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TSourceStride">The source view stride.</typeparam>
    /// <typeparam name="TTargetStride">The target view stride.</typeparam>
    /// <typeparam name="TPredicate">The scan predicate type.</typeparam>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="source">The source view to read from.</param>
    /// <param name="target">The target view to write to.</param>
    /// <param name="numElements">The number of elements to scan.</param>
    /// <param name="identity">The identity element for the operation.</param>
    /// <param name="operation">The binary scan operation.</param>
    [NotInsideKernel]
    private static void SinglePass<T, TSourceStride, TTargetStride, TPredicate>(
        AcceleratorStream stream,
        ArrayView1D<T, TSourceStride> source,
        ArrayView1D<T, TTargetStride> target,
        long numElements,
        T identity,
        Func<T, T, T> operation)
        where T : unmanaged
        where TSourceStride : struct, IStride1D
        where TTargetStride : struct, IStride1D
        where TPredicate : struct, IScanPredicate
    {
        long tileSize = ScanKernels.GetTileSize(
            numElements,
            AlgorithmSupport.GetCoResidentNumGroups(stream, numElements));
        int numTiles = ScanKernels.GetNumTiles(numElements, tileSize);

        using var carryScope = stream.AllocateTemporary<T>(1);
        using var countersScope = stream.AllocateTemporary<int>(2);
        var carry = carryScope.View;
        var counters = countersScope.View;
        counters.MemSetToZero(stream);

        stream.Launch(KernelConfig.ForGroups(numTiles), _ =>
            ScanKernels.SinglePassScan<T, TSourceStride, TTargetStride, TPredicate>(
                source,
                target,
                carry,
                counters,
                numElements,
                tileSize,
                identity,
                operation));
    }

    /// <summary>
    /// Performs a multi-pass scan: the groups reduce their tiles, one group scans
    /// the sums of the tiles, and the groups scan their tiles starting with the
    /// scanned sums. The three kernels share the tiles and the number of groups, and
    /// each launch chooses its own group size.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TSourceStride">The source view stride.</typeparam>
    /// <typeparam name="TTargetStride">The target view stride.</typeparam>
    /// <typeparam name="TPredicate">The scan predicate type.</typeparam>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="source">The source view to read from.</param>
    /// <param name="target">The target view to write to.</param>
    /// <param name="numElements">The number of elements to scan.</param>
    /// <param name="identity">The identity element for the operation.</param>
    /// <param name="operation">The binary scan operation.</param>
    [NotInsideKernel]
    private static void MultiPass<T, TSourceStride, TTargetStride, TPredicate>(
        AcceleratorStream stream,
        ArrayView1D<T, TSourceStride> source,
        ArrayView1D<T, TTargetStride> target,
        long numElements,
        T identity,
        Func<T, T, T> operation)
        where T : unmanaged
        where TSourceStride : struct, IStride1D
        where TTargetStride : struct, IStride1D
        where TPredicate : struct, IScanPredicate
    {
        long tileSize = ScanKernels.GetTileSize(
            numElements,
            AlgorithmSupport.GetDefaultNumGroups(stream, numElements));
        int numTiles = ScanKernels.GetNumTiles(numElements, tileSize);

        using var sumsScope = stream.AllocateTemporary<T>(numTiles);
        var sums = sumsScope.View;

        stream.Launch(KernelConfig.ForGroups(numTiles), _ =>
            ScanKernels.ReduceTiles(
                source,
                sums,
                numElements,
                tileSize,
                identity,
                operation));
        stream.Launch(KernelConfig.ForGroups(1), _ =>
            ScanKernels.ScanTileSums(sums, numTiles, identity, operation));
        stream.Launch(KernelConfig.ForGroups(numTiles), _ =>
            ScanKernels.ScanTiles<T, TSourceStride, TTargetStride, TPredicate>(
                source,
                target,
                sums,
                numElements,
                tileSize,
                identity,
                operation));
    }

    #endregion
}
