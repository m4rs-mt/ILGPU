// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StaticTableCases.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using System;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// The lookup tables of static arrays that the tests of the read-only tables read
/// (see the static table IR, source and diagnostic tests). The class is not named
/// after the kernel classes of this directory, which every backend compiles with the
/// default compilation properties, as these kernels need
/// <see cref="ArrayMode.InlineMutableStaticArrays"/>.
/// </summary>
internal static class StaticTableCases
{
    public struct Entry
    {
        public int Scale;
        public byte Offset;
        public long Wide;
    }

    public static readonly ImmutableArray<int> Primes = [2, 3, 5, 7, 11, 13, 17, 19];

    public static readonly int[] Squares = Enumerable
        .Range(0, 100)
        .Select(i => i * i)
        .ToArray();

    public static readonly Entry[] Entries =
    [
        new() { Scale = 1, Offset = 10, Wide = 1L << 40 },
        new() { Scale = 2, Offset = 20, Wide = 2L << 40 },
        new() { Scale = 3, Offset = 30, Wide = 3L << 40 },
    ];

    public static readonly int[,] Grid = { { 1, 2, 3 }, { 4, 5, 6 } };

    public static readonly Half[] HalfTable = [(Half)1.5f, (Half)2.5f, (Half)3.5f];

    /// <summary>
    /// More than the 64 KiB of constant memory of CUDA, ROCm and OpenCL.
    /// </summary>
    public static readonly int[] Large = Enumerable
        .Range(0, 20000)
        .Select(i => i * 3 + 1)
        .ToArray();

    /// <summary>
    /// A second table that exceeds the constant memory, to merge with
    /// <see cref="Large"/>.
    /// </summary>
    public static readonly int[] LargeOther = Enumerable
        .Range(0, 20000)
        .Select(i => i * 5 + 1)
        .ToArray();

    /// <summary>
    /// Half values of 20,000 bytes, which only kernels index.
    /// </summary>
    public static readonly Half[] HalfLarge = Enumerable
        .Range(0, 10000)
        .Select(i => (Half)(i % 100))
        .ToArray();

    public struct HalfEntry
    {
        public Half Value;
        public int Scale;
    }

    /// <summary>
    /// Structures with half fields of more than 16 KiB.
    /// </summary>
    public static readonly HalfEntry[] HalfEntries = Enumerable
        .Range(0, 2500)
        .Select(i => new HalfEntry { Value = (Half)(i % 50), Scale = i })
        .ToArray();

    public static void IndexKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = Primes[index % Primes.Length] * 100 + Primes.Length;

    public static void TwoLoadSitesKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int sum = 0;
        for (int i = 0; i < Squares.Length; i += 7)
            sum += Squares[i];
        data[index] = sum + Squares[index] + Squares.Length;
    }

    public static void StructKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> data)
    {
        var entry = Entries[index % Entries.Length];
        data[index] = entry.Scale + entry.Offset + entry.Wide;
    }

    public static void GridKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = Grid[index % 2, index % 3] + Grid.GetLength(1) * 10 + Grid.Length;

    public static void HalfKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data) =>
        data[index] = (float)HalfTable[index % HalfTable.Length];

    public static void LargeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = Large[index * 97 % Large.Length] + Large.Length;

    /// <summary>
    /// Exactly the 16 KiB that Metal and OpenCL accept as a copy per thread.
    /// </summary>
    public static readonly int[] CopyLimit = Enumerable
        .Range(0, 4096)
        .Select(i => i * 5 + 2)
        .ToArray();

    /// <summary>
    /// One element more than the 16 KiB that Metal and OpenCL accept as a copy per
    /// thread.
    /// </summary>
    public static readonly int[] OverCopyLimit = Enumerable
        .Range(0, 4097)
        .Select(i => i * 7 + 3)
        .ToArray();

    public static readonly int[] Cubes = Enumerable
        .Range(0, 50)
        .Select(i => i * i * i)
        .ToArray();

    /// <summary>
    /// Passes the table to a method that is not inlined and only reads it.
    /// </summary>
    public static void ReadingHelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = Sum(Squares, index);

    /// <summary>
    /// Passes the table that exceeds the constant memory to a method that is not
    /// inlined and only reads it.
    /// </summary>
    public static void LargeReadingHelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = Sum(Large, index % 100);

    /// <summary>
    /// Passes a table of exactly 16 KiB to a method that is not inlined.
    /// </summary>
    public static void CopyLimitHelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = Sum(CopyLimit, index % 100);

    /// <summary>
    /// Passes a table of 16 KiB and 4 bytes to a method that is not inlined.
    /// </summary>
    public static void OverCopyLimitHelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = Sum(OverCopyLimit, index % 100);

    /// <summary>
    /// Passes the table through two methods that are not inlined to one that reads it.
    /// </summary>
    public static void TransitiveReadingHelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = SumTwice(Squares, index);

    /// <summary>
    /// Passes the table to a method that is not inlined, calls itself and reads it.
    /// </summary>
    public static void RecursiveReadingHelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = SumRecursive(Squares, index % 10);

    /// <summary>
    /// Passes the address of an element to a method that is not inlined.
    /// </summary>
    public static void ElementReadingHelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = Read(ref Squares[index % 10]);

    /// <summary>
    /// Passes the address of a field of a structure of a table to a method that is not
    /// inlined.
    /// </summary>
    public static void StructFieldHelperKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> data) =>
        data[index] = ReadLong(ref Entries[index % Entries.Length].Wide);

    /// <summary>
    /// Passes the address of an element of a two-dimensional table to a method that is
    /// not inlined.
    /// </summary>
    public static void GridElementHelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = Read(ref Grid[index % 2, index % 3]);

    /// <summary>
    /// Passes the address of an element of the table that exceeds the constant memory
    /// to a method that is not inlined.
    /// </summary>
    public static void LargeElementHelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = Read(ref Large[index % 100]);

    /// <summary>
    /// Passes the address of an element of the table that exceeds the constant memory
    /// to a method that is not inlined as an in parameter.
    /// </summary>
    public static void LargeInElementHelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = ReadIn(in Large[index % 100]);

    /// <summary>
    /// Passes the address of an element that the method stores to.
    /// </summary>
    public static void StoringElementHelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        Write(ref Squares[index % 10], index);
        data[index] = Squares[0];
    }

    /// <summary>
    /// Merges a table of exactly 16 KiB with another table in a conditional.
    /// </summary>
    public static void MergedCopyLimitKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        var table = index % 2 == 0 ? CopyLimit : Cubes;
        data[index] = table[index % 40];
    }

    /// <summary>
    /// Merges a table of 16 KiB and 4 bytes with another table in a conditional.
    /// </summary>
    public static void MergedOverCopyLimitKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        var table = index % 2 == 0 ? OverCopyLimit : Cubes;
        data[index] = table[index % 40];
    }

    /// <summary>
    /// Merges two tables that exceed the constant memory in a conditional.
    /// </summary>
    public static void LargeMergingKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        var table = index % 2 == 0 ? Large : LargeOther;
        data[index] = table[index % 100];
    }

    /// <summary>
    /// Indexes a table of half values of 20,000 bytes.
    /// </summary>
    public static void HalfLargeKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data) =>
        data[index] = (float)HalfLarge[index % HalfLarge.Length];

    /// <summary>
    /// Passes a table of half values to a method that is not inlined and reads it.
    /// </summary>
    public static void HalfReadingHelperKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data) =>
        data[index] = SumHalves(HalfTable, index % 3) + (float)HalfTable[index % 3];

    /// <summary>
    /// Passes the address of an element of a table of half values to a method that is
    /// not inlined.
    /// </summary>
    public static void HalfElementHelperKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data) =>
        data[index] = ReadHalf(in HalfTable[index % 3]);

    /// <summary>
    /// Indexes the half fields of a table of structures of more than 16 KiB.
    /// </summary>
    public static void HalfEntryLargeKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data)
    {
        var entry = HalfEntries[index % HalfEntries.Length];
        data[index] = (float)entry.Value + entry.Scale;
    }

    /// <summary>
    /// Indexes a table and passes the same table to a method that is not inlined.
    /// </summary>
    public static void IndexAndPassKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        var table = Squares;
        data[index] = table[index % 100] + Sum(table, index % 10);
    }

    /// <summary>
    /// Passes the table to a method that is not inlined, which returns it, and stores
    /// to the result.
    /// </summary>
    public static void StoreThroughReturnedArrayKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        Identity(Squares)[0] = index;
        data[index] = Squares[0];
    }

    /// <summary>
    /// Passes the table to a method that is not inlined, which returns the address of
    /// an element, and stores to the result.
    /// </summary>
    public static void StoreThroughReturnedRefKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        FirstElement(Squares) = index;
        data[index] = Squares[0];
    }

    /// <summary>
    /// Passes the table to a method that is not inlined, which returns it, and reads
    /// the result.
    /// </summary>
    public static void ReadThroughReturnedArrayKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = Identity(Squares)[index % 100] + FirstElement(Squares);

    /// <summary>
    /// Passes the table and a local array to the same method that is not inlined.
    /// </summary>
    public static void SharedHelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        var local = new int[8];
        for (int i = 0; i < local.Length; ++i)
            local[i] = i * index;
        data[index] = Sum(Squares, index % 50) + Sum(local, 8);
    }

    /// <summary>
    /// Merges two tables in a conditional, which the types of read-only tables cannot
    /// express.
    /// </summary>
    public static void MergingKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        var table = index % 2 == 0 ? Squares : Cubes;
        data[index] = table[index % 40];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Sum(int[] values, int count)
    {
        int sum = 0;
        for (int i = 0; i < count; ++i)
            sum += values[i];
        return sum;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int SumTwice(int[] values, int count) =>
        Sum(values, count) + Sum(values, count / 2);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int SumRecursive(int[] values, int count) =>
        count < 1 ? values[0] : values[count] + SumRecursive(values, count - 1);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Read(ref int element) => element + 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int ReadIn(in int element) => element + 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long ReadLong(ref long element) => element + 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float SumHalves(Half[] values, int count)
    {
        float sum = 0;
        for (int i = 0; i <= count; ++i)
            sum += (float)values[i];
        return sum;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float ReadHalf(in Half element) => (float)element * 2.0f;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Write(ref int element, int value) => element = value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int[] Identity(int[] values) => values;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ref int FirstElement(int[] values) => ref values[0];
}
