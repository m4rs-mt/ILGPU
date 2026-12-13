// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StaticArrayTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC;
using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.Tests.Framework;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests the errors for static arrays that kernels cannot use.
/// </summary>
public sealed class StaticArrayTests
{
    private struct Holder
    {
        public int[] Values;
    }

    private struct Cell
    {
        public int Value;
    }

    private struct Big
    {
        public long A;
        public long B;
        public long C;
        public long D;
        public long E;
        public long F;
        public long G;
        public long H;
    }

    private static class Kernels
    {
        public static readonly int[] Table = [1, 2, 3];
        public static readonly int[]? Missing = null;
        public static readonly ImmutableArray<int> DefaultTable = default;
        public static readonly int[] Huge = Enumerable.Range(0, 2000).ToArray();
        public static readonly Holder Nested = new() { Values = [1, 2] };
        public static readonly int[][] Jagged = [[1, 2], [3]];
        public static readonly ImmutableArray<int[]> JaggedTable = [[1, 2], [3]];
        public static readonly int[] Writable = [1, 2, 3];
        public static readonly int[] Other = [4, 5, 6];
        public static readonly int[] Large = Enumerable.Range(0, 5000).ToArray();
        public static readonly Cell[] Cells = [new Cell { Value = 1 }];
        public static readonly Big[] BigTable = Enumerable
            .Range(0, 512)
            .Select(i => new Big
            {
                A = i, B = i, C = i, D = i, E = i, F = i, G = i, H = i,
            })
            .ToArray();
        public static readonly ImmutableArray<Func<int, int>> DelegateTable =
            [x => x + 1];
        public static readonly Func<int, int>[] DelegateArray = [x => x + 1];

        public static void ReadsTable(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Table[index];

        public static void ReadsMissing(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Missing![index];

        public static void ReadsDefaultTable(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = DefaultTable[index];

        public static void ReadsHuge(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Huge[index];

        public static void ReadsNested(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Nested.Values[index];

        public static void ReadsJagged(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Jagged[index][0];

        public static void ReadsJaggedTable(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = JaggedTable[index][0];

        public static void ReadsBigTable(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = (int)BigTable[index].A;

        public static void StoresElement(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Writable[0] = 5;
            data[index] = Writable[0];
        }

        public static void IncrementsElement(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Writable[0]++;
            data[index] = Writable[0];
        }

        public static void StoresReferencedElement(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            ref int element = ref Writable[0];
            element = 5;
            data[index] = Writable[0];
        }

        public static void StoresStructField(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Cells[0].Value = 5;
            data[index] = Cells[0].Value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void Set(ref int target, int value) => target = value;

        public static void StoresThroughHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Set(ref Writable[0], index);
            data[index] = Writable[0];
        }

        public static void AddsAtomically(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Interlocked.Add(ref Writable[0], index);
            data[index] = Writable[0];
        }

        public static unsafe void StoresThroughPointer(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* pointer = &Writable[0])
                *pointer = index;
            data[index] = Writable[0];
        }

        public static void StoresAfterBranch(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            ref int element = ref (index > 1 ? ref Writable[0] : ref Writable[1]);
            element = index;
            data[index] = Writable[0];
        }

        public static void StoresThroughMergedArray(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var values = index % 2 == 0 ? Writable : new int[3];
            values[0] = index;
            data[index] = Writable[0];
        }

        public static void StoresThroughMergedTables(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var values = index % 2 == 0 ? Writable : Other;
            values[0] = index;
            data[index] = Writable[0];
        }

        public static unsafe void StoresThroughCastPointer(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* pointer = &Writable[0])
                *(byte*)pointer = (byte)(int)index;
            data[index] = Writable[0];
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int[] Identity(int[] values) => values;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ref int FirstElement(int[] values) => ref values[0];

        public static void StoresThroughReturnedArray(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Identity(Writable)[0] = index;
            data[index] = Writable[0];
        }

        public static void StoresThroughReturnedReference(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            FirstElement(Writable) = index;
            data[index] = Writable[0];
        }

        public static void ReadsThroughReturnedArray(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Identity(Writable)[1] + FirstElement(Writable);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int[] StoreInResult(int[] values, int count)
        {
            if (count > 0)
                StoreInResult(values, count - 1)[0] = count;
            return values;
        }

        public static void StoresThroughRecursiveResult(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = StoreInResult(Writable, index % 3)[1];

        public static void StoresThroughRecursiveResultOfLargeTable(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = StoreInResult(Large, index % 3)[index % 5000];

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int[] StoreInMergedResult(int[] values, int count)
        {
            if (count == 0)
                return values;
            var result = StoreInMergedResult(values, count - 1);
            result[0] = count;
            return result;
        }

        public static void StoresThroughMergedRecursiveResult(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = StoreInMergedResult(Writable, index % 3)[1];

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int[] MutualFirst(int[] values, int count) =>
            count > 0 ? MutualSecond(values, count) : values;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int[] MutualSecond(int[] values, int count)
        {
            MutualFirst(values, count - 1)[0] = count;
            return values;
        }

        public static void StoresThroughMutuallyRecursiveResult(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = MutualFirst(Writable, index % 3)[1];

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ref int StoreInReference(int[] values, int count)
        {
            if (count > 0)
                StoreInReference(values, count - 1) = count;
            return ref values[0];
        }

        public static void StoresThroughRecursiveReference(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = StoreInReference(Writable, index % 3) + Writable[2];

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Write(ref int target, int value) => target = value;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int[] WriteInResult(int[] values, int count)
        {
            if (count > 0)
                Write(ref WriteInResult(values, count - 1)[0], count);
            return values;
        }

        public static void StoresThroughRecursiveResultInHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = WriteInResult(Writable, index % 3)[1];

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void GetValues(int[] values, out int[] result) =>
            result = values;

        public static void StoresThroughOutParameter(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            GetValues(Writable, out var values);
            values[0] = index;
            data[index] = Writable[0];
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void GetValuesInHelper(int[] values, out int[] result) =>
            GetValues(values, out result);

        public static void StoresThroughNestedOutParameter(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            GetValuesInHelper(Writable, out var values);
            values[0] = index;
            data[index] = Writable[0];
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void GetElement(int[] values, out int result) =>
            result = values[1];

        public static void ReadsThroughOutParameter(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            GetValues(Writable, out var values);
            GetElement(Writable, out var element);
            data[index] = values[1] + element;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Fill(int[] values, int value) => values[1] = value;

        public static void StoresInHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Fill(Writable, index);
            data[index] = Writable[1];
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ForwardFill(int[] values, int value) =>
            FillDeeper(values, value + 1);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void FillDeeper(int[] values, int value) => values[2] = value;

        public static void StoresInHelperTransitively(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            ForwardFill(Writable, index);
            data[index] = Writable[2];
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Bump(ref int target, int value) => target += value;

        public static void StoresInHelperThroughReference(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Bump(ref Writable[0], index);
            data[index] = Writable[0];
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Reset(int[] values, int count)
        {
            if (count < 1)
                return;
            values[count] = 0;
            Reset(values, count - 1);
        }

        public static void StoresInRecursiveHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Reset(Writable, 2);
            data[index] = Writable[1];
        }

        public static void ReadsElements(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Writable[0] + Cells[0].Value;

        public static void ReadsDelegateTable(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = DelegateTable[0](data[index]);

        public static void ReadsDelegateArray(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = DelegateArray[0](data[index]);
    }

    /// <summary>
    /// Kernels that reach a static array through the results of methods, variables,
    /// parameters and structures (the cases of the whole-program analysis of
    /// <c>LowerStaticTables</c>).
    /// </summary>
    internal static class FlowKernels
    {
        public static readonly int[] Writable = [1, 2, 3];
        public static readonly int[] Other = [4, 5, 6];
        public static readonly int[] Big5000 = Enumerable
            .Range(0, 5000)
            .Select(i => i * 7 + 1)
            .ToArray();

        public struct ArrayBox
        {
            public int[] A;
        }

        // Recursion and call cycles
        public static void StoresThroughThreeMutuallyRecursiveMethods(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = MA(Writable, index % 4)[1];
        public static void StoresThroughRecursiveReferenceLocal(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            ref int r = ref RecAt(Writable, index % 3);
            r = index;
            data[index] = Writable[0];
        }
        public static void StoresThroughRecursiveReferenceLocalInHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = RecAtLocal(Writable, index % 3) + Writable[1];
        public static void StoresThroughRecursiveStructureResult(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = RecH(Writable, index % 3).A[1];
        public static void StoresThroughSelectOfTwoRecursiveResults(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var r = index % 2 == 0
                ? RecNoPhi(Writable, index % 3)
                : RecNoPhi(Other, index % 3);
            r[0] = index;
            data[index] = Writable[0] + Other[0];
        }
        public static void StoresThroughSelectOfRecursiveResultAndLocal(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var local = new int[3];
            var r = index % 2 == 0 ? RecNoPhi(Writable, index % 3) : local;
            r[0] = index;
            data[index] = Writable[0] + local[0];
        }
        public static void StoresThroughGenericRecursiveResult(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = GRec(Writable, index % 3)[1];
        public static void StoresThroughGenericIdentity(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            GId(Writable)[0] = index;
            data[index] = Writable[0];
        }
        public static void StoresInCalleeOfRecursiveResult(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = RecMid(Writable, index % 3)[1];
        public static void StoresThroughRecursiveOutParameter(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            RecOut(Writable, index % 3, out var r);
            data[index] = r[1];
        }
        public static void StoresThroughNestedRecursiveCalls(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = RR2(Writable, index % 3)[1];
        public static void StoresThroughRecursiveSwap(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var local = new int[3];
            RecSwap(local, Writable, index % 3)[0] = index;
            data[index] = Writable[0] + local[0];
        }
        public static void StoresThroughThreeMutuallyRecursiveReferences(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = RA(Writable, index % 4) + Writable[2];
        public static void ReadsThroughRecursiveResultOfLargeTable(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = RecNoPhi(Big5000, index % 3)[index % 5000];

        // Methods that load the table themselves and return it
        public static void StoresThroughOwnTableGetter(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            GetW()[0] = index;
            data[index] = Writable[0];
        }
        public static void StoresThroughOwnTableReference(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            FirstW() = index;
            data[index] = Writable[0];
        }
        public static void StoresThroughOwnTableViaIdentity(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            ViaId()[0] = index;
            data[index] = Writable[0];
        }
        public static void StoresThroughRecursiveOwnTable(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = RecDirect(index % 3)[1] + Writable[2];
        public static void ReadsThroughOwnTableGetter(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = GetW()[1] + index;
        public static void ReadsThroughOwnTableGetters(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = GetW()[1] + FirstW();
        public static void StoresInHelperThroughOwnTableGetter(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Poke(index);
            data[index] = Writable[0];
        }
        public static void StoresThroughOwnTableReferenceLocal(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            ref int r = ref FirstW();
            r = index;
            data[index] = Writable[0];
        }
        public static void StoresThroughOwnLargeTableGetter(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            GetBig()[index % 5000] = index;
            data[index] = Big5000[index % 5000];
        }
        public static void StoresInWriterThroughOwnTableGetter(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            WriteArr(GetW(), index);
            data[index] = Writable[0];
        }

        // Variables, helpers and parameters that hold a table and a local array
        public static void ReassignsOutVariableAfterTable(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            GetOut(Writable, out var a);
            int x = a[1];
            a = new int[3];
            a[0] = index;
            data[index] = x + a[0];
        }
        public static void StoresToLocalBufferThroughSharedOutHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            GetOut(Writable, out var a);
            var local = new int[3];
            GetOut(local, out var b);
            b[0] = index;
            data[index] = a[1] + b[0];
        }
        public static void ReassignsLocalAfterTable(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var a = Writable;
            int x = a[1];
            a = new int[3];
            a[0] = index;
            data[index] = x + a[0];
        }
        public static void StoresToLocalAfterSwap(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int[] x = Writable;
            int[] y = new int[3];
            Swap(ref x, ref y);
            x[0] = index;
            data[index] = x[0] + y[1];
        }
        public static void StoresToSwappedTable(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int[] x = Writable;
            int[] y = new int[3];
            Swap(ref x, ref y);
            y[0] = index;
            data[index] = x[0] + y[1];
        }
        public static void StoresToLocalThroughSharedIdentity(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var local = new int[3];
            Id(local)[0] = index;
            data[index] = Id(Writable)[1] + local[0];
        }
        public static void StoresToLocalBufferThroughOutHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var local = new int[3];
            GetOut(local, out var b);
            b[0] = index;
            data[index] = b[0] + Writable[1];
        }

        // Other ways to reach the table
        public static void StoresThroughReferenceParameterResult(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int[] a = Writable;
            Through(ref a)[0] = index;
            data[index] = Writable[0];
        }
        public static void StoresThroughReferenceToOutVariable(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            GetOut(Writable, out int[] a);
            ref int[] ra = ref a;
            ra[0] = index;
            data[index] = Writable[0];
        }
        public static void StoresThroughStructureField(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var h = new ArrayBox { A = Writable };
            Touch(ref h);
            h.A[0] = index;
            data[index] = Writable[0];
        }
        public static void StoresThroughUnsafeAs(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Unsafe.As<int, float>(ref Writable[0]) = 1.0f;
            data[index] = Writable[0];
        }
        public static void StoresThroughUnsafeAdd(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Unsafe.Add(ref Writable[0], 1) = index;
            data[index] = Writable[0];
        }
        public static void StoresThroughOutParameterReturnedByHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            LoadOut()[0] = index;
            data[index] = Writable[0];
        }
        public static void StoresInWriterThroughOutParameterElement(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            GetOut(Writable, out var a);
            Write(ref a[0], index);
            data[index] = Writable[0];
        }

        public static void StoresThroughRecursiveGetter(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Rec(index % 3)[1] + Writable[2];
        public static void StoresThroughMutuallyRecursiveGetters(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = MutA(index % 3)[1] + Writable[2];
        public static void StoresThroughInlinedGetter(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Get()[0] = index;
            data[index] = Writable[0];
        }
        public static void StoresThroughLargeGetter(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Large(index)[0] = index;
            data[index] = Writable[0];
        }
        public static void StoresThroughRecursiveReferenceGetter(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            RecRef(index % 3) = index;
            data[index] = Writable[0];
        }
        public static unsafe void StoresThroughIntegerAddress(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = &Writable[0])
            {
                long a = (long)p;
                *(int*)a = index;
            }
            data[index] = Writable[0];
        }
        public static void StoresThroughStructureByValue(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            StoreVia(new ArrayBox { A = Writable }, index);
            data[index] = Writable[0];
        }
        public static void StoresThroughStructureCopy(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var h = new ArrayBox { A = Writable };
            Touch(ref h);
            var copy = h;
            copy.A[0] = index;
            data[index] = Writable[0];
        }
        public static void StoresThroughMergedGetter(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Pick(index % 2 == 0)[0] = index;
            data[index] = Writable[0];
        }
        // Valid kernels: a shared identity helper that only reads, and a table and a
        // buffer in different variables
        public static void ReadsThroughSharedIdentity(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var local = new int[3];
            local[0] = index;
            data[index] = Id(local)[0] + Id(Writable)[1];
        }
        public static void ReadsTableAndWritesBufferInOtherVariable(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            GetOut(Writable, out var table);
            var buffer = new int[3];
            buffer[0] = index;
            data[index] = table[1] + buffer[0];
        }

        // Helpers
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] MA(int[] v, int n) => n > 0 ? MB(v, n) : v;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] MB(int[] v, int n) => MC(v, n);
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] MC(int[] v, int n)
        {
            MA(v, n - 1)[0] = n;
            return v;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static ref int RA(int[] v, int n)
        {
            if (n > 0)
                RB(v, n);
            return ref v[0];
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void RB(int[] v, int n) => RC(v, n);
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void RC(int[] v, int n)
        {
            ref int e = ref RA(v, n - 1);
            e = n;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static ref int RecAt(int[] v, int n)
        {
            if (n > 0)
                RecAt(v, n - 1);
            return ref v[0];
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int RecAtLocal(int[] v, int n)
        {
            if (n > 0)
            {
                ref int r = ref RecAtRef(v, n - 1);
                r = n;
            }
            return v[0];
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static ref int RecAtRef(int[] v, int n)
        {
            if (n > 0)
                RecAtLocal(v, n - 1);
            return ref v[1];
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static ArrayBox RecH(int[] v, int n)
        {
            if (n > 0)
                RecH(v, n - 1).A[0] = n;
            return new ArrayBox { A = v };
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] RecNoPhi(int[] v, int n)
        {
            if (n > 0)
                RecNoPhi(v, n - 1);
            return v;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static T[] GRec<T>(T[] v, int n)
        {
            if (n > 0)
                GRec(v, n - 1)[0] = default!;
            return v;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static T[] GId<T>(T[] v) => v;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] RecMid(int[] v, int n)
        {
            if (n > 0)
                Mid1(RecMid(v, n - 1), n);
            return v;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Mid1(int[] a, int x) => Mid2(a, x + 1);
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Mid2(int[] a, int x) => a[0] = x;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void RecOut(int[] v, int n, out int[] r)
        {
            if (n > 0)
            {
                RecOut(v, n - 1, out var t);
                t[0] = n;
            }
            r = v;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] RR2(int[] v, int n)
        {
            if (n > 0)
                RR2(RR2(v, n - 1), n - 1)[0] = n;
            return v;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] RecSwap(int[] a, int[] b, int n) =>
            n == 0 ? a : RecSwap(b, a, n - 1);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] GetW() => Writable;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] GetBig() => Big5000;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static ref int FirstW() => ref Writable[0];
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] Id(int[] v) => v;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] ViaId() => Id(Writable);
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] RecDirect(int n)
        {
            if (n > 0)
                RecDirect(n - 1)[0] = n;
            return Writable;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Poke(int i) => GetW()[0] = i;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void WriteArr(int[] a, int i) => a[0] = i;

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void GetOut(int[] v, out int[] r) => r = v;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Swap(ref int[] a, ref int[] b)
        {
            var t = a;
            a = b;
            b = t;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] Through(ref int[] r) => r;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Touch(ref ArrayBox h)
        {
            var array = h.A;
            h.A = array;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] LoadOut()
        {
            GetOut(Writable, out var a);
            return a;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Write(ref int e, int x) => e = x;
        static int[] Rec(int n)
        {
            if (n > 0)
                Rec(n - 1)[0] = n;
            return Writable;
        }
        static int[] MutA(int n) => n > 0 ? MutB(n) : Writable;
        static int[] MutB(int n)
        {
            MutA(n - 1)[0] = n;
            return Writable;
        }
        static int[] Get() => Writable;
        static int[] Large(int x)
        {
            int s = 0;
            for (int i = 0; i < 4; ++i)
                s += x * i + (x ^ i) + (x >> i) + (x << i);
            if (s == 123456)
                s += 7;
            s = s * 3 + 1;
            s = s ^ (s >> 3);
            return s == -77 ? null! : Writable;
        }
        static ref int RecRef(int n)
        {
            if (n > 0)
                return ref RecRef(n - 1);
            return ref Writable[0];
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void StoreVia(ArrayBox h, int i) => h.A[0] = i;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] Pick(bool c) => c ? Writable : Other;
    }

    private static readonly CompilationProperties Inline =
        new(ArrayMode: ArrayMode.InlineMutableStaticArrays);

    public static TheoryData<string, bool, string[]> Errors => new()
    {
        {
            nameof(Kernels.ReadsTable),
            false,
            ["Kernels.Table", "ImmutableArray", "InlineMutableStaticArrays"]
        },
        { nameof(Kernels.ReadsMissing), true, ["Kernels.Missing", "is null"] },
        {
            nameof(Kernels.ReadsDefaultTable),
            false,
            ["Kernels.DefaultTable", "is null"]
        },
        {
            nameof(Kernels.ReadsNested),
            true,
            ["Kernels.Nested", "Holder.Values", "inside a static value"]
        },
        {
            nameof(Kernels.ReadsJagged),
            true,
            ["Kernels.Jagged", "int[]", "holds elements of the reference type"]
        },
        {
            nameof(Kernels.ReadsJaggedTable),
            false,
            ["int[]", "holds elements of the reference type"]
        },
        { nameof(Kernels.StoresElement), true, ["Kernels.Writable", "store"] },
        { nameof(Kernels.IncrementsElement), true, ["Kernels.Writable", "store"] },
        {
            nameof(Kernels.StoresReferencedElement),
            true,
            ["Kernels.Writable", "store"]
        },
        { nameof(Kernels.StoresStructField), true, ["Kernels.Cells", "store"] },
        { nameof(Kernels.StoresThroughHelper), true, ["Kernels.Writable", "store"] },
        { nameof(Kernels.AddsAtomically), true, ["Kernels.Writable", "store"] },
        { nameof(Kernels.StoresInHelper), true, ["Kernels.Writable", "store", "Fill"] },
        {
            nameof(Kernels.StoresInHelperTransitively),
            true,
            ["Kernels.Writable", "store", "ForwardFill"]
        },
        {
            nameof(Kernels.StoresInHelperThroughReference),
            true,
            ["Kernels.Writable", "store", "Bump"]
        },
        { nameof(Kernels.StoresInRecursiveHelper), true, ["Kernels.Writable", "Reset"] },
        { nameof(Kernels.StoresThroughPointer), true, ["Kernels.Writable", "store"] },
        { nameof(Kernels.StoresAfterBranch), true, ["Kernels.Writable", "store"] },
        { nameof(Kernels.StoresThroughMergedArray), true, ["Kernels.Writable", "store"] },
        { nameof(Kernels.StoresThroughCastPointer), true, ["Kernels.Writable", "store"] },
        {
            nameof(Kernels.StoresThroughReturnedArray),
            true,
            ["Kernels.Writable", "store"]
        },
        {
            nameof(Kernels.StoresThroughReturnedReference),
            true,
            ["Kernels.Writable", "store"]
        },
        {
            nameof(Kernels.StoresThroughOutParameter),
            true,
            ["Kernels.Writable", "store"]
        },
        {
            nameof(Kernels.StoresThroughNestedOutParameter),
            true,
            ["Kernels.Writable", "store"]
        },
        {
            nameof(Kernels.ReadsDelegateTable),
            false,
            ["Kernels.DelegateTable", "holds a delegate"]
        },
        {
            nameof(Kernels.ReadsDelegateArray),
            true,
            ["Kernels.DelegateArray", "holds a delegate"]
        },
    };

    [Theory]
    [MemberData(nameof(Errors))]
    public void UnusableStaticArrays_AreNamedErrors(
        string kernelName,
        bool inline,
        string[] fragments)
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        var kernel = typeof(Kernels).GetMethod(kernelName)!;

        var exception = Assert.ThrowsAny<Exception>(() =>
            helper.GenerateBackendCode(
                kernel,
                BackendType.CPU,
                inline ? Inline : null));

        var messages = new List<string>();
        for (var current = exception;
             current is not null;
             current = current.InnerException)
        {
            messages.Add(current.Message);
        }
        var text = string.Join("\n", messages);
        foreach (var fragment in fragments)
            Assert.Contains(fragment, text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(nameof(Kernels.ReadsTable), false)]
    [InlineData(nameof(Kernels.ReadsMissing), true)]
    [InlineData(nameof(Kernels.ReadsJagged), true)]
    public void UnusableStaticArrays_ReportILGPU1200(string kernelName, bool inline)
    {
        // A load from a mutable array, a null array and a jagged array are reported
        // with the identifier of unsupported constructs
        using var helper = new CompilationHelper(BackendType.CPU);
        var kernel = typeof(Kernels).GetMethod(kernelName)!;

        var exception = Assert.Throws<KernelCompilationException>(() =>
            helper.GenerateBackendCode(
                kernel,
                BackendType.CPU,
                inline ? Inline : null));

        // A jagged array holds the addresses of its rows, which the diagnostic of
        // addresses loaded from static fields reports
        Assert.Equal(
            kernelName == nameof(Kernels.ReadsJagged) ? "ILGPU1214" : "ILGPU1200",
            exception.Id);
    }

    [Theory]
    [InlineData(nameof(Kernels.ReadsHuge), BackendType.CPU)]
    [InlineData(nameof(Kernels.ReadsHuge), BackendType.Metal)]
    [InlineData(nameof(Kernels.ReadsHuge), BackendType.Cuda)]
    [InlineData(nameof(Kernels.ReadsBigTable), BackendType.CPU)]
    [InlineData(nameof(Kernels.ReadsBigTable), BackendType.Metal)]
    [InlineData(nameof(Kernels.ReadsBigTable), BackendType.Cuda)]
    [InlineData(nameof(Kernels.ReadsBigTable), BackendType.OpenCL)]
    public void LargeStaticArrays_AreNotLimited(string kernelName, BackendType backend)
    {
        // Tables are emitted once, so neither their number of elements nor their
        // size in bytes is limited
        using var helper = new CompilationHelper(backend);
        var kernel = typeof(Kernels).GetMethod(kernelName)!;

        var source = helper.GenerateBackendCode(kernel, backend, Inline);

        Assert.False(string.IsNullOrWhiteSpace(source.SourceCode));
    }

    [Theory]
    [InlineData(nameof(Kernels.StoresElement), BackendType.CPU, "Writable[0] = 5")]
    [InlineData(nameof(Kernels.StoresThroughHelper), BackendType.Metal, "target = value")]
    [InlineData(nameof(Kernels.AddsAtomically), BackendType.Cuda, "Interlocked.Add")]
    [InlineData(nameof(Kernels.StoresAfterBranch), BackendType.OpenCL, "element = index")]
    [InlineData(nameof(Kernels.StoresInHelper), BackendType.Cuda, "values[1] = value")]
    [InlineData(
        nameof(Kernels.StoresInHelperTransitively),
        BackendType.Metal,
        "values[2] = value")]
    [InlineData(
        nameof(Kernels.StoresInHelperThroughReference),
        BackendType.ROCm,
        "target += value")]
    [InlineData(
        nameof(Kernels.StoresInRecursiveHelper),
        BackendType.CPU,
        "values[count] = 0")]
    public void StoreToTable_IsReportedAtItsSourceLocation(
        string kernelName,
        BackendType backend,
        string storeSource)
    {
        using var helper = new CompilationHelper(backend);
        var kernel = typeof(Kernels).GetMethod(kernelName)!;

        var exception = Assert.Throws<KernelCompilationException>(() =>
            helper.GenerateBackendCode(kernel, backend, Inline));

        // ILGPU1200 at the line of the store
        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Contains("Kernels.Writable", exception.Message, StringComparison.Ordinal);
        var location = Assert.IsAssignableFrom<FileLocation>(exception.Location);
        Assert.Equal(
            nameof(StaticArrayTests) + ".cs",
            Path.GetFileName(location.FileName));
        var line = File.ReadAllLines(location.FileName)[location.StartLine - 1];
        Assert.Contains(storeSource, line, StringComparison.Ordinal);
    }

    public static TheoryData<string, BackendType, string> ReturnedStores
    {
        get
        {
            var data = new TheoryData<string, BackendType, string>();
            foreach (var backend in new[]
            {
                BackendType.CPU,
                BackendType.Metal,
                BackendType.Cuda,
                BackendType.ROCm,
                BackendType.OpenCL,
            })
            {
                data.Add(
                    nameof(Kernels.StoresThroughReturnedArray),
                    backend,
                    "Identity(Writable)[0] = index");
                data.Add(
                    nameof(Kernels.StoresThroughReturnedReference),
                    backend,
                    "FirstElement(Writable) = index");
            }
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(ReturnedStores))]
    public void StoreThroughReturnedValue_IsReportedAtItsSourceLocation(
        string kernelName,
        BackendType backend,
        string storeSource)
    {
        using var helper = new CompilationHelper(backend);
        var kernel = typeof(Kernels).GetMethod(kernelName)!;

        var exception = Assert.Throws<KernelCompilationException>(() =>
            helper.GenerateBackendCode(kernel, backend, Inline));

        // A method that is not inlined returns the table or the address of an element:
        // ILGPU1200 at the store through the result, in the kernel
        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Contains("Kernels.Writable", exception.Message, StringComparison.Ordinal);
        var location = Assert.IsAssignableFrom<FileLocation>(exception.Location);
        Assert.Equal(
            nameof(StaticArrayTests) + ".cs",
            Path.GetFileName(location.FileName));
        var line = File.ReadAllLines(location.FileName)[location.StartLine - 1];
        Assert.Contains(storeSource, line, StringComparison.Ordinal);
    }

    public static TheoryData<string, BackendType, string> RecursiveStores
    {
        get
        {
            var data = new TheoryData<string, BackendType, string>();
            // Metal and OpenCL C do not support recursion at all
            foreach (var backend in new[]
            {
                BackendType.CPU,
                BackendType.Cuda,
                BackendType.ROCm,
            })
            {
                data.Add(
                    nameof(Kernels.StoresThroughRecursiveResult),
                    backend,
                    "StoreInResult(values, count - 1)[0] = count");
                data.Add(
                    nameof(Kernels.StoresThroughRecursiveResultOfLargeTable),
                    backend,
                    "StoreInResult(values, count - 1)[0] = count");
                data.Add(
                    nameof(Kernels.StoresThroughMergedRecursiveResult),
                    backend,
                    "result[0] = count");
                data.Add(
                    nameof(Kernels.StoresThroughMutuallyRecursiveResult),
                    backend,
                    "MutualFirst(values, count - 1)[0] = count");
                data.Add(
                    nameof(Kernels.StoresThroughRecursiveReference),
                    backend,
                    "StoreInReference(values, count - 1) = count");
                data.Add(
                    nameof(Kernels.StoresThroughRecursiveResultInHelper),
                    backend,
                    "target = value");
            }
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(RecursiveStores))]
    public void StoreThroughRecursiveResult_IsReportedAtItsSourceLocation(
        string kernelName,
        BackendType backend,
        string storeSource)
    {
        using var helper = new CompilationHelper(backend);
        var kernel = typeof(Kernels).GetMethod(kernelName)!;

        var exception = Assert.Throws<KernelCompilationException>(() =>
            helper.GenerateBackendCode(kernel, backend, Inline));

        // The result of a recursive call is the table, whichever call or return of the
        // recursive method the analysis reaches first: ILGPU1200 at the store
        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Contains("store", exception.Message, StringComparison.Ordinal);
        var location = Assert.IsAssignableFrom<FileLocation>(exception.Location);
        Assert.Equal(
            nameof(StaticArrayTests) + ".cs",
            Path.GetFileName(location.FileName));
        var line = File.ReadAllLines(location.FileName)[location.StartLine - 1];
        Assert.Contains(storeSource, line, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(nameof(Kernels.StoresThroughOutParameter), BackendType.CPU)]
    [InlineData(nameof(Kernels.StoresThroughOutParameter), BackendType.Metal)]
    [InlineData(nameof(Kernels.StoresThroughOutParameter), BackendType.Cuda)]
    [InlineData(nameof(Kernels.StoresThroughOutParameter), BackendType.ROCm)]
    [InlineData(nameof(Kernels.StoresThroughOutParameter), BackendType.OpenCL)]
    [InlineData(nameof(Kernels.StoresThroughNestedOutParameter), BackendType.CPU)]
    [InlineData(nameof(Kernels.StoresThroughNestedOutParameter), BackendType.Cuda)]
    public void StoreThroughOutParameter_IsReportedAtItsSourceLocation(
        string kernelName,
        BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var kernel = typeof(Kernels).GetMethod(kernelName)!;

        var exception = Assert.Throws<KernelCompilationException>(() =>
            helper.GenerateBackendCode(kernel, backend, Inline));

        // The array is stored to the variable of the caller by a method that is not
        // inlined: ILGPU1200 at the store through the loaded array
        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Contains("Kernels.Writable", exception.Message, StringComparison.Ordinal);
        var location = Assert.IsAssignableFrom<FileLocation>(exception.Location);
        Assert.Equal(
            nameof(StaticArrayTests) + ".cs",
            Path.GetFileName(location.FileName));
        var line = File.ReadAllLines(location.FileName)[location.StartLine - 1];
        Assert.Contains("values[0] = index", line, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    public void ReadThroughOutParameter_Compiles(BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var kernel = typeof(Kernels).GetMethod(
            nameof(Kernels.ReadsThroughOutParameter))!;

        var source = helper.GenerateBackendCode(kernel, backend, Inline);

        Assert.False(string.IsNullOrWhiteSpace(source.SourceCode));
    }

    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    public void ReadThroughReturnedValue_Compiles(BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var kernel = typeof(Kernels).GetMethod(
            nameof(Kernels.ReadsThroughReturnedArray))!;

        var source = helper.GenerateBackendCode(kernel, backend, Inline);

        Assert.False(string.IsNullOrWhiteSpace(source.SourceCode));
    }

    [Theory]
    [InlineData(nameof(Kernels.StoresThroughMergedArray), BackendType.CPU)]
    [InlineData(nameof(Kernels.StoresThroughMergedArray), BackendType.Metal)]
    [InlineData(nameof(Kernels.StoresThroughMergedArray), BackendType.Cuda)]
    [InlineData(nameof(Kernels.StoresThroughMergedTables), BackendType.CPU)]
    [InlineData(nameof(Kernels.StoresThroughMergedTables), BackendType.OpenCL)]
    [InlineData(nameof(Kernels.StoresThroughMergedTables), BackendType.ROCm)]
    [InlineData(nameof(Kernels.StoresThroughCastPointer), BackendType.Cuda)]
    public void StoreThroughMergedArray_IsReportedAtItsSourceLocation(
        string kernelName,
        BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var kernel = typeof(Kernels).GetMethod(kernelName)!;

        var exception = Assert.Throws<KernelCompilationException>(() =>
            helper.GenerateBackendCode(kernel, backend, Inline));

        // The store goes to a table in one of the merged cases: ILGPU1200 at the store,
        // which names a table that the merged array can hold
        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Matches(@"Kernels\.(Writable|Other)", exception.Message);
        var location = Assert.IsAssignableFrom<FileLocation>(exception.Location);
        Assert.Equal(
            nameof(StaticArrayTests) + ".cs",
            Path.GetFileName(location.FileName));
        var line = File.ReadAllLines(location.FileName)[location.StartLine - 1];
        Assert.Matches(@"values\[0\] = index|\*\(byte\*\)pointer = ", line);
    }

    [Theory]
    [InlineData(nameof(Kernels.StoresInHelper), "Fill", "Fill(Writable, index)")]
    [InlineData(
        nameof(Kernels.StoresInHelperTransitively),
        "ForwardFill",
        "ForwardFill(Writable, index)")]
    public void StoreInHelper_NamesTheCallSite(
        string kernelName,
        string callee,
        string callSource)
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        var kernel = typeof(Kernels).GetMethod(kernelName)!;

        var exception = Assert.Throws<KernelCompilationException>(() =>
            helper.GenerateBackendCode(kernel, BackendType.CPU, Inline));

        // The diagnostic points to the store in the helper and names the call of the
        // kernel that passes the table, with its source line
        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Contains($"call of '", exception.Message, StringComparison.Ordinal);
        Assert.Contains(callee, exception.Message, StringComparison.Ordinal);
        var match = System.Text.RegularExpressions.Regex.Match(
            exception.Message,
            @"at (?<file>.+)\((?<line>\d+), \d+, \d+, \d+\),");
        Assert.True(match.Success, exception.Message);
        var line = File.ReadAllLines(match.Groups["file"].Value)[
            int.Parse(match.Groups["line"].Value) - 1];
        Assert.Contains(callSource, line, StringComparison.Ordinal);
    }

    private static readonly TheoryData<string, string, bool> FlowStoreRows = new()
    {
        {
            nameof(FlowKernels.StoresThroughThreeMutuallyRecursiveMethods),
            "MA(v, n - 1)[0] = n",
            false
        },
        {
            nameof(FlowKernels.StoresThroughRecursiveSwap),
            "RecSwap(local, Writable, index % 3)[0] = index",
            false
        },
        {
            nameof(FlowKernels.StoresThroughThreeMutuallyRecursiveReferences),
            "e = n",
            false
        },
        { nameof(FlowKernels.StoresThroughRecursiveReferenceLocal), "r = index", false },
        {
            nameof(FlowKernels.StoresThroughRecursiveReferenceLocalInHelper),
            "r = n",
            false
        },
        {
            nameof(FlowKernels.StoresThroughRecursiveStructureResult),
            "RecH(v, n - 1).A[0] = n",
            false
        },
        {
            nameof(FlowKernels.StoresThroughSelectOfTwoRecursiveResults),
            "r[0] = index",
            false
        },
        {
            nameof(FlowKernels.StoresThroughSelectOfRecursiveResultAndLocal),
            "r[0] = index",
            false
        },
        {
            nameof(FlowKernels.StoresThroughGenericRecursiveResult),
            "GRec(v, n - 1)[0] = default!",
            false
        },
        {
            nameof(FlowKernels.StoresThroughGenericIdentity),
            "GId(Writable)[0] = index",
            false
        },
        { nameof(FlowKernels.StoresInCalleeOfRecursiveResult), "a[0] = x", false },
        { nameof(FlowKernels.StoresThroughRecursiveOutParameter), "t[0] = n", false },
        {
            nameof(FlowKernels.StoresThroughNestedRecursiveCalls),
            "RR2(RR2(v, n - 1), n - 1)[0] = n",
            false
        },
        { nameof(FlowKernels.StoresThroughOwnTableGetter), "GetW()[0] = index", false },
        { nameof(FlowKernels.StoresThroughOwnTableReference), "FirstW() = index", false },
        {
            nameof(FlowKernels.StoresThroughOwnTableViaIdentity),
            "ViaId()[0] = index",
            false
        },
        {
            nameof(FlowKernels.StoresThroughRecursiveOwnTable),
            "RecDirect(n - 1)[0] = n",
            false
        },
        {
            nameof(FlowKernels.StoresInHelperThroughOwnTableGetter),
            "GetW()[0] = i",
            false
        },
        { nameof(FlowKernels.StoresThroughOwnTableReferenceLocal), "r = index", false },
        {
            nameof(FlowKernels.StoresThroughOwnLargeTableGetter),
            "GetBig()[index % 5000] = index",
            false
        },
        { nameof(FlowKernels.StoresInWriterThroughOwnTableGetter), "a[0] = i", false },
        { nameof(FlowKernels.StoresToSwappedTable), "y[0] = index", false },
        {
            nameof(FlowKernels.StoresThroughReferenceParameterResult),
            "Through(ref a)[0] = index",
            false
        },
        {
            nameof(FlowKernels.StoresThroughReferenceToOutVariable),
            "ra[0] = index",
            false
        },
        { nameof(FlowKernels.StoresThroughStructureField), "h.A[0] = index", false },
        {
            nameof(FlowKernels.StoresThroughUnsafeAs),
            "Unsafe.As<int, float>(ref Writable[0]) = 1.0f",
            false
        },
        {
            nameof(FlowKernels.StoresThroughUnsafeAdd),
            "Unsafe.Add(ref Writable[0], 1) = index",
            false
        },
        {
            nameof(FlowKernels.StoresThroughOutParameterReturnedByHelper),
            "LoadOut()[0] = index",
            false
        },
        { nameof(FlowKernels.StoresInWriterThroughOutParameterElement), "e = x", false },
        { nameof(FlowKernels.StoresThroughRecursiveGetter), "Rec(n - 1)[0] = n", false },
        {
            nameof(FlowKernels.StoresThroughMutuallyRecursiveGetters),
            "MutA(n - 1)[0] = n",
            false
        },
        { nameof(FlowKernels.StoresThroughInlinedGetter), "Get()[0] = index", false },
        { nameof(FlowKernels.StoresThroughLargeGetter), "Large(index)[0] = index", true },
        {
            nameof(FlowKernels.StoresThroughRecursiveReferenceGetter),
            "RecRef(index % 3) = index",
            false
        },
        { nameof(FlowKernels.StoresThroughIntegerAddress), "*(int*)a = index", false },
        { nameof(FlowKernels.StoresThroughStructureByValue), "h.A[0] = i", false },
        { nameof(FlowKernels.StoresThroughStructureCopy), "copy.A[0] = index", false },
        {
            nameof(FlowKernels.StoresThroughMergedGetter),
            "Pick(index % 2 == 0)[0] = index",
            false
        },
    };

    private static readonly TheoryData<string, string, bool> FalseRejectionRows = new()
    {
        { nameof(FlowKernels.ReassignsOutVariableAfterTable), "a[0] = index", false },
        {
            nameof(FlowKernels.StoresToLocalBufferThroughSharedOutHelper),
            "b[0] = index",
            false
        },
        { nameof(FlowKernels.StoresToLocalAfterSwap), "x[0] = index", false },
        {
            nameof(FlowKernels.StoresToLocalThroughSharedIdentity),
            "Id(local)[0] = index",
            false
        },
    };

    private static readonly BackendType[] AllBackends =
    [
        BackendType.CPU,
        BackendType.Cuda,
        BackendType.ROCm,
        BackendType.Metal,
        BackendType.OpenCL,
    ];

    private static TheoryData<string, string, bool, BackendType> OnAllBackends(
        TheoryData<string, string, bool> rows)
    {
        var data = new TheoryData<string, string, bool, BackendType>();
        foreach (var row in rows)
        {
            foreach (var backend in AllBackends)
                data.Add((string)row[0], (string)row[1], (bool)row[2], backend);
        }
        return data;
    }

    public static TheoryData<string, string, bool, BackendType> FlowStores =>
        OnAllBackends(FlowStoreRows);

    public static TheoryData<string, string, bool, BackendType> FalseRejections =>
        OnAllBackends(FalseRejectionRows);

    private static void AssertStoreIsRejected(
        string kernelName,
        string storeSource,
        bool conservative,
        BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var kernel = typeof(FlowKernels).GetMethod(kernelName)!;
        var properties = conservative
            ? Inline with { InliningMode = InliningMode.Conservative }
            : Inline;

        var exception = Assert.Throws<KernelCompilationException>(() =>
            helper.GenerateBackendCode(kernel, backend, properties));

        // ILGPU1200 at the store, on every backend (the recursion errors of Metal
        // and OpenCL come later)
        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Contains(
            "Cannot store to an element of the static array",
            exception.Message,
            StringComparison.Ordinal);
        var location = Assert.IsAssignableFrom<FileLocation>(exception.Location);
        Assert.Equal(
            nameof(StaticArrayTests) + ".cs",
            Path.GetFileName(location.FileName));
        var line = File.ReadAllLines(location.FileName)[location.StartLine - 1];
        Assert.Contains(storeSource, line, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(FlowStores))]
    public void StoreThroughAnyFlow_IsReportedAtItsSourceLocation(
        string kernelName,
        string storeSource,
        bool conservative,
        BackendType backend) =>
        AssertStoreIsRejected(kernelName, storeSource, conservative, backend);

    // A variable or a helper parameter that ever holds a table counts as the table
    // everywhere (the analysis is flow-insensitive and context-insensitive, but it
    // follows the fields of structures), so these kernels, whose stores go to a
    // local array, are rejected as well
    [Theory]
    [MemberData(nameof(FalseRejections))]
    public void StoreToLocalThroughVariableOfTable_IsRejected(
        string kernelName,
        string storeSource,
        bool conservative,
        BackendType backend) =>
        AssertStoreIsRejected(kernelName, storeSource, conservative, backend);

    public static TheoryData<string, BackendType> ValidFlows
    {
        get
        {
            var data = new TheoryData<string, BackendType>();
            foreach (var kernel in new[]
            {
                nameof(FlowKernels.ReadsThroughOwnTableGetter),
                nameof(FlowKernels.ReassignsLocalAfterTable),
                nameof(FlowKernels.StoresToLocalBufferThroughOutHelper),
                nameof(FlowKernels.ReadsThroughSharedIdentity),
                nameof(FlowKernels.ReadsTableAndWritesBufferInOtherVariable),
            })
            {
                foreach (var backend in AllBackends)
                    data.Add(kernel, backend);
            }
            // The helper that returns a reference to an element is valid on the CPU
            // and on the targets that pass pointer views of the read-only data;
            // Metal and OpenCL reject it
            foreach (var backend in new[]
            {
                BackendType.CPU,
                BackendType.Cuda,
                BackendType.ROCm,
            })
            {
                data.Add(nameof(FlowKernels.ReadsThroughOwnTableGetters), backend);
            }
            // The 20,000 byte table is read only: the copy that Metal and OpenCL
            // make of it exceeds their limit
            foreach (var backend in new[]
            {
                BackendType.CPU,
                BackendType.Cuda,
                BackendType.ROCm,
            })
            {
                data.Add(
                    nameof(FlowKernels.ReadsThroughRecursiveResultOfLargeTable),
                    backend);
            }
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(ValidFlows))]
    public void ReadsThroughAnyFlow_GeneratesCode(string kernelName, BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var kernel = typeof(FlowKernels).GetMethod(kernelName)!;

        var source = helper.GenerateBackendCode(kernel, backend, Inline);

        Assert.False(string.IsNullOrWhiteSpace(source.SourceCode));
    }

    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    public void ReadsThroughOwnTableGetters_KeepTheTableInConstantMemory(
        BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var kernel = typeof(FlowKernels).GetMethod(
            nameof(FlowKernels.ReadsThroughOwnTableGetters))!;

        var source = helper.GenerateBackendCode(kernel, backend, Inline);

        // Getters that return the table do not make it escape
        Assert.Contains("__constant__", source.SourceCode, StringComparison.Ordinal);
    }

    public static TheoryData<bool, string, string, BackendType> ReturnedReferences
    {
        get
        {
            var data = new TheoryData<bool, string, string, BackendType>();
            foreach (var backend in new[] { BackendType.Metal, BackendType.OpenCL })
            {
                // A helper that loads the table itself, and one that takes the table
                data.Add(
                    true,
                    nameof(FlowKernels.ReadsThroughOwnTableGetters),
                    "ref Writable[0]",
                    backend);
                data.Add(
                    false,
                    nameof(Kernels.ReadsThroughReturnedArray),
                    "ref values[0]",
                    backend);
            }
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(ReturnedReferences))]
    public void ReturnedElementReference_IsRejectedOnMetalAndOpenCL(
        bool flowKernel,
        string kernelName,
        string returnedSource,
        BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var kernel = (flowKernel ? typeof(FlowKernels) : typeof(Kernels))
            .GetMethod(kernelName)!;

        var exception = Assert.Throws<KernelCompilationException>(() =>
            helper.GenerateBackendCode(kernel, backend, Inline));

        // These targets return tables as copies, which a reference to an element
        // of the table cannot be: the generated source does not compile natively.
        // ILGPU1200 at the reference that the helper returns
        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Contains(
            "the result of a method",
            exception.Message,
            StringComparison.Ordinal);
        var location = Assert.IsAssignableFrom<FileLocation>(exception.Location);
        Assert.Equal(
            nameof(StaticArrayTests) + ".cs",
            Path.GetFileName(location.FileName));
        var line = File.ReadAllLines(location.FileName)[location.StartLine - 1];
        Assert.Contains(returnedSource, line, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadingStaticArrayElements_IsNotAStore()
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        var kernel = typeof(Kernels).GetMethod(nameof(Kernels.ReadsElements))!;

        // Reading an element and a field of a structure element needs the
        // addresses of the elements, but does not store to them
        var source = helper.GenerateBackendCode(
            kernel,
            BackendType.CPU,
            Inline);
        Assert.False(string.IsNullOrWhiteSpace(source.SourceCode));
    }
}
