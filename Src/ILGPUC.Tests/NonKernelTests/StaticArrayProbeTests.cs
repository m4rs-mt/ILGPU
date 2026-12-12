// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StaticArrayProbeTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Cuda;
using ILGPUC;
using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.Tests.Framework;
using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Compiles the probe kernels of the reviews of the table analysis of static arrays
/// (<c>LowerStaticTables</c>) on all five backends. Every kernel that stores to a
/// table, directly or through structures, tuples, closures, helpers, references,
/// pointers and atomics, fails with ILGPU1200 at the store. Every kernel that takes the
/// address of a table out of the analysis (converts it to an integer or another
/// bit pattern, passes it to inline assembly or reads it as a non-pointer) fails with
/// ILGPU1200 at that use, as does every kernel that reads a stored address through
/// a reinterpreted address (a cast to a type with other kinds of fields, pointer
/// arithmetic on a field) or stores it to memory that the analysis cannot follow.
/// Every other kernel compiles, also if a structure, tuple or closure holds a table
/// and the output view of the kernel, and also if helpers merge the references of
/// different fields of such a structure, since the analysis follows the fields of
/// structures.
/// </summary>
public sealed class StaticArrayProbeTests
{
    public struct ArrayBox
    {
        public int[] A;
    }
    public struct GenBox<T>
    {
        public T[] A;
    }
    public struct Inner
    {
        public int[] A;
    }
    public struct Outer
    {
        public Inner In;
        public int X;
    }
    public struct LBox
    {
        public long A;
        public int B;
    }
    public struct Pt
    {
        public int X;
        public int Y;
    }
    public struct TwoArr
    {
        public int[] T;
        public int[] L;
    }
    public struct Ctx
    {
        public int[] Lut;
        public ArrayView1D<int, Stride1D.Dense> Out;
    }
    public struct Cursor
    {
        public int[] Src;
        public ArrayView1D<int, Stride1D.Dense> Dst;
        public int Pos;
    }
    public struct LutS
    {
        public int[] Data;
        public int Shift;
    }
    public struct TargetS
    {
        public ArrayView1D<int, Stride1D.Dense> Out;
        public int Shift;
    }
    public interface IArrWriter
    {
        void Write(int[] a, int i);
    }
    public struct Writer : IArrWriter
    {
        public void Write(int[] a, int i) => a[0] = i;
    }

    public unsafe struct SrcAPT
    {
        public int[] A;
        public int* P;
        public int* T;
    }

    public unsafe struct DstMQR
    {
        public int[,] M;
        public int* Q;
        public int* R;
    }

    public struct Inner2
    {
        public int[] A;
        public int X;
    }

    public struct Outer3
    {
        public Inner2 In;
        public int[] B;
    }

    public unsafe struct PIn2
    {
        public int* P;
        public long X;
    }

    public unsafe struct POut2
    {
        public PIn2 In;
        public int* Q;
    }

    public unsafe struct PP
    {
        public int* A;
        public int* B;
    }

    public struct VV
    {
        public ArrayView<int> V;
    }

    public unsafe struct PP3
    {
        public int* A;
        public int* B;
        public int* C;
    }

    public unsafe struct VP
    {
        public ArrayView<int> V;
        public int* Q;
    }

    public unsafe struct P4
    {
        public int* A;
        public int* B;
        public int* C;
        public int* D;
    }

    public unsafe struct PtrBox
    {
        public int* P;
    }

    public struct AV
    {
        public int[] T;
        public ArrayView<int> V;
    }

    public struct AVSwap
    {
        public ArrayView<int> V;
        public int[] T;
    }

    public static unsafe class StoreKernels
    {
        public static readonly int[] Writable = [1, 2, 3];
        public static readonly int[] Other = [4, 5, 6];
        public static readonly int[] Big5000 = Enumerable
            .Range(0, 5000)
            .Select(i => i * 7 + 1)
            .ToArray();
        public static readonly Pt[] Pts =
            [new Pt { X = 1, Y = 2 }, new Pt { X = 3, Y = 4 }];
        public static readonly int[,] Grid = { { 1, 2 }, { 3, 4 } };
        public static readonly ImmutableArray<int> Imm = ImmutableArray.Create(1, 2, 3);

        // ===== S: stores into table data (expected: ILGPU1200 at the store) =====
        public static void S01_GenericStructReturn(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            GBox(Writable).A[0] = index;
            data[index] = Writable[0];
        }
        public static void S02_GenericRefReturn(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            GAt(Writable, 1) = index;
            data[index] = Writable[1];
        }
        public static void S03_OwnStructGetter(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            OwnBox().A[0] = index;
            data[index] = Writable[0];
        }
        public static void S04_NestedStructByRef(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var o = new Outer { In = new Inner { A = Writable }, X = 1 };
            TouchOuter(ref o);
            o.In.A[0] = index;
            data[index] = Writable[0];
        }
        public static void S05_NestedStructHelperStore(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            StoreOuter(new Outer { In = new Inner { A = Writable } }, index);
            data[index] = Writable[1];
        }
        public static void S06_ArrayOfStructs(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var hs = new ArrayBox[2];
            hs[0].A = Writable;
            hs[1].A = Writable;
            hs[index % 2].A[0] = index;
            data[index] = Writable[0];
        }
        public static void S07_LocalArrayHoldsAddress(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
            {
                var ps = new long[1];
                ps[0] = (long)p;
                *(int*)ps[0] = index;
            }
            data[index] = Writable[0];
        }
        public static void S08_PointerArith(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
            {
                int* q = p + 1;
                *q = index;
            }
            data[index] = Writable[1];
        }
        public static void S09_NullBaseIndex(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
            {
                long a = (long)p;
                int* z = (int*)0;
                z[a / 4] = index;
            }
            data[index] = Writable[0];
        }
        public static void S11_PointerDifference(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int v = 0;
            fixed (int* p = Writable)
            {
                int* q = &v;
                long d = p - q;
                q[d] = index;
            }
            data[index] = Writable[0] + v;
        }
        public static void S12_UnsafeAsArrayRef(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int[] t = Writable;
            Unsafe.As<int[], uint[]>(ref t)[0] = (uint)index;
            data[index] = Writable[0];
        }
        public static void S19_UnsafeWritePtr(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
                Unsafe.Write(p, index);
            data[index] = Writable[0];
        }
        public static void S20_WiderWrite(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Unsafe.As<int, long>(ref Writable[0]) = index;
            data[index] = Writable[0];
        }
        public static void S21_AddressInIntStructHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
            {
                var b = new LBox { A = (long)p, B = 1 };
                *(int*)UnboxL(b) = index;
            }
            data[index] = Writable[0];
        }
        public static void S21b_AddressInIntStructInline(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
            {
                var b = new LBox { A = (long)p, B = 1 };
                *(int*)b.A = index;
            }
            data[index] = Writable[0];
        }
        public static void S22_DoubleRoundTrip(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
            {
                double d = (long)p;
                *(int*)(long)d = index;
            }
            data[index] = Writable[0];
        }
        public static void S23_BitCastRoundTrip(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
            {
                double d = BitConverter.Int64BitsToDouble((long)p);
                *(int*)BitConverter.DoubleToInt64Bits(d) = index;
            }
            data[index] = Writable[0];
        }
        public static void S24_ImplicitFlow(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
            {
                long a = (long)p;
                long b = 0;
                for (int k = 0; k < 64; ++k)
                {
                    if (((a >> k) & 1) != 0)
                        b |= 1L << k;
                }
                *(int*)b = index;
            }
            data[index] = Writable[0];
        }
        public static void S25_SharedVariableHoldsAddress(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
            {
                ref long s = ref Group.GetSharedMemory<long>();
                s = (long)p;
                Group.Barrier();
                *(int*)s = index;
            }
            data[index] = Writable[0];
        }
        public static void S26_SharedViewHoldsAddress(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
            {
                var sv = Group.GetSharedMemory<long>(4);
                sv[0] = (long)p;
                Group.Barrier();
                *(int*)sv[0] = index;
            }
            data[index] = Writable[0];
        }
        public static void S27_SharedTwoAllocsAlias(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
            {
                var a = Group.GetSharedMemoryPerThread<long>();
                var b = Group.GetSharedMemoryPerThread<long>();
                a[Group.Index] = (long)p;
                Group.Barrier();
                *(int*)b[Group.Index] = index;
            }
            data[index] = Writable[0];
        }
        public static void S28_AtomicAdd(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Atomic.Add(ref Writable[0], index);
            data[index] = Writable[0];
        }
        public static void S29_InterlockedIncrement(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Interlocked.Increment(ref Writable[0]);
            data[index] = Writable[0];
        }
        public static void S30_InterlockedExchange(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Interlocked.Exchange(ref Writable[1], index);
            data[index] = Writable[1];
        }
        public static void S31_AtomicCompareExchange(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Atomic.CompareExchange(ref Writable[2], 3, index);
            data[index] = Writable[2];
        }
        public static void S32_AtomicInHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            MaxHelper(ref Writable[0], index);
            data[index] = Writable[0];
        }
        public static void S33_AtomicOnStructField(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Atomic.Add(ref Pts[0].Y, index);
            data[index] = Pts[0].Y;
        }
        public static void S40_SpanFromPointer(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
                new Span<int>(p, 3)[1] = index;
            data[index] = Writable[1];
        }
        public static void S41_ShuffleAddress(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
            {
                long b = Warp.Shuffle((long)p, 0);
                *(int*)b = index;
            }
            data[index] = Writable[0];
        }
        public static void S42_ShuffleStructAddress(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
            {
                var lb = new LBox { A = (long)p, B = 2 };
                var r = Warp.Shuffle(lb, 0);
                *(int*)r.A = index;
            }
            data[index] = Writable[0];
        }
        public static void S43_GroupBroadcastAddress(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
            {
                long b = Group.Broadcast((long)p, 0);
                *(int*)b = index;
            }
            data[index] = Writable[0];
        }
        public static void S44_DelegateLambda(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Action<int[], int> w = static (a, i) => a[0] = i;
            w(Writable, index);
            data[index] = Writable[0];
        }
        public static void S45_DelegateToHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            ApplyD(Writable, index, static (a, i) => a[1] = i);
            data[index] = Writable[1];
        }
        public static void S46_StaticLocalFunctionNoInline(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            static void Loc(int[] a, int i) => a[0] = i;
            Loc(Writable, index);
            data[index] = Writable[0];
        }
        public static void S47_InterfaceConstrainedCall(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            DoW(new Writer(), Writable, index);
            data[index] = Writable[0];
        }
        public static void S48_Recursion3WithPhis(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Q1(Writable, Other, index % 5)[1];
        public static void S49_Recursion3OutWithPhis(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            O1(Writable, index % 5, out var r);
            data[index] = r[1];
        }
        public static void S50_MultiDimHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            SetGrid(Grid, index);
            data[index] = Grid[0, 1];
        }
        public static void S51_MultiDimRefLocal(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            ref int r = ref Grid[1, 0];
            r = index;
            data[index] = Grid[1, 0];
        }
        public static void S52_ImmutableAsArray(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            ImmutableCollectionsMarshal.AsArray(Imm)![0] = index;
            data[index] = Imm[0];
        }
        public static void S54_StructElementHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Bump(ref Pts[0]);
            data[index] = Pts[0].X;
        }
        public static void S56_InStructHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            WriteBoxIn(new ArrayBox { A = Writable }, index);
            data[index] = Writable[0];
        }
        public static void S57_RefOfRefLocal(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int[] t = Writable;
            ref int[] rt = ref t;
            Poke2(ref rt, index);
            data[index] = Writable[2];
        }
        public static void S60_AddressThroughOutLong(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            AddrOut(Writable, out long a);
            *(int*)a = index;
            data[index] = Writable[0];
        }
        public static void S62_SelectPointer(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int v = 0;
            fixed (int* p = Writable)
            {
                int* r = index % 2 == 0 ? p : &v;
                *r = index;
            }
            data[index] = Writable[0] + v;
        }
        public static void S63_AddressInIntStructThroughMemory(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
            {
                var bs = new LBox[1];
                bs[0].A = (long)p;
                *(int*)bs[0].A = index;
            }
            data[index] = Writable[0];
        }
        public static void S64_AddressInIntStructReturned(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            *(int*)BoxAddr(Writable).A = index;
            data[index] = Writable[0];
        }
        public static void S65_PointerChainOfHelpers(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            H1(Writable, index);
            data[index] = Writable[0];
        }
        public static void S66_LargeTableNoInlineStoreConstant(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            WriteArr(Big5000, index);
            data[index] = Big5000[index % 5000];
        }

        // ===== V: valid kernels (expected: compile) =====
        public static void V01_HelperReadsTableAndLocal(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var loc = new int[3];
            loc[0] = index;
            data[index] = Sum3(Writable) + Sum3(loc);
        }
        public static void V02_HelperReadsRefOfTableAndBuffer(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = ReadRef(in Writable[0]) + ReadRef(in data[index]);
        }
        public static void V03_CtxByValueNoInline(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            RunCtx(new Ctx { Lut = Writable, Out = data }, index);
        }
        public static void V04_CtxByRefNoInline(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var c = new Ctx { Lut = Writable, Out = data };
            RunCtxRef(ref c, index);
        }
        public static void V05_CursorLoopCarried(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var c = new Cursor { Src = Writable, Dst = data, Pos = 0 };
            for (int k = 0; k < (index % 3); ++k)
            {
                c.Dst[index] = c.Src[c.Pos];
                c.Pos++;
            }
        }
        public static void V06_CtxSelect(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var c = index % 2 == 0
                ? new Ctx { Lut = Writable, Out = data }
                : new Ctx { Lut = Other, Out = data };
            c.Out[index] = c.Lut[1];
        }
        public static void V08_IntFieldOfTableStruct(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var t = new TargetS { Out = data };
            Apply(ref t, new LutS { Data = Writable, Shift = 1 }, index);
        }
        public static void V09_OutIntFromTableHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            ReadOut(Writable, out var v);
            data[index] = v;
        }
        public static void V10_ArrayOfStructsTableAndLocal(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var hs = new ArrayBox[2];
            hs[0].A = Writable;
            hs[1].A = new int[3];
            hs[1].A[0] = index;
            data[index] = hs[0].A[1] + hs[1].A[0];
        }
        public static void V11_StructTableAndLocalField(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var s = new TwoArr { T = Writable, L = new int[3] };
            Touch2(ref s);
            s.L[0] = index;
            data[index] = s.T[1] + s.L[0];
        }
        public static void V12_HelperReadsTableWritesBuffer(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            CopyRow(Writable, data, index);
        }
        public static void V13_GenericReadHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var loc = new int[3];
            loc[1] = index;
            data[index] = GGet(Writable, 1) + GGet(loc, 1);
        }
        public static void V14_LargeTableNullCheck(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var t = Big5000;
            if (t != null)
                data[index] = t[index % 5000];
        }
        public static void V15_OwnBoxRead(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = OwnBox().A[1];
        public static void V16_CtxInlinedNoPhi(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var c = new Ctx { Lut = Writable, Out = data };
            c.Out[index] = c.Lut[index % 3];
        }
        public static void V17_CtxInlinedHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            RunCtxInline(new Ctx { Lut = Writable, Out = data }, index);
        }
        public static void V18_TableAndBufferSameRefHelperReads(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var loc = new int[3];
            ref int a = ref Pick2(Writable, 0);
            ref int b = ref Pick2(loc, 0);
            b = index;
            data[index] = a + b;
        }
        public static void V19_WritesBufferThroughOutOfTableStruct(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var ctx = MakeCtx(data);
            ctx.Out[index] = ctx.Lut[index % 3];
        }

        // ===== P: placement consistency (D38b/D38c), inspect source =====
        public static void P01_PassedAndMerged(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Sum3(Writable) + (index % 2 == 0 ? Writable : Other)[1];
        public static void P02_TwoTablesOneHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var m = index % 2 == 0 ? Other : new int[3];
            data[index] = Sum3(Writable) + Sum3(Other) + m[0];
        }
        public static void P03_ElementRefAndArray(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = ReadRef(in Writable[1]) + Sum3(Writable);

        // ---- helpers ----
        [MethodImpl(MethodImplOptions.NoInlining)]
        static GenBox<T> GBox<T>(T[] a) => new GenBox<T> { A = a };
        [MethodImpl(MethodImplOptions.NoInlining)]
        static ref T GAt<T>(T[] a, int i) => ref a[i];
        [MethodImpl(MethodImplOptions.NoInlining)]
        static ArrayBox OwnBox() => new ArrayBox { A = Writable };
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void TouchOuter(ref Outer o) => o.X++;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void StoreOuter(Outer o, int i) => o.In.A[1] = i;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void WriteIn(in int x, int v) => Unsafe.AsRef(in x) = v;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static long UnboxL(LBox b) => b.A;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void MaxHelper(ref int x, int v) => Atomic.Max(ref x, v);
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ApplyD(int[] a, int i, Action<int[], int> f) => f(a, i);
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void DoW<T>(T w, int[] a, int i)
            where T : struct, IArrWriter => w.Write(a, i);
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] Q1(int[] a, int[] b, int n)
        {
            var x = a;
            for (int k = 0; k < n; ++k)
                x = k % 2 == 0 ? Q2(x, b, n - 1) : b;
            return x;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] Q2(int[] a, int[] b, int n)
        {
            var y = b;
            if (n > 0)
                y = Q3(a, b, n);
            return y;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] Q3(int[] a, int[] b, int n)
        {
            var r = Q1(b, a, n - 1);
            int[] w = n % 3 == 0 ? r : a;
            w[2] = n;
            return r;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void O1(int[] a, int n, out int[] r)
        {
            r = a;
            if (n > 0)
                O2(a, n - 1, out r);
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void O2(int[] a, int n, out int[] r)
        {
            var t = new int[3];
            r = n % 2 == 0 ? a : t;
            if (n > 0)
                O3(r, n - 1, out r);
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void O3(int[] a, int n, out int[] r)
        {
            O1(a, n, out var s);
            s[0] = n;
            r = s;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void SetGrid(int[,] g, int i) => g[0, 1] = i;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Bump(ref Pt p) => p.X++;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void WriteBoxIn(in ArrayBox b, int i) => b.A[0] = i;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Poke2(ref int[] a, int i) => a[2] = i;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void AddrOut(int[] a, out long addr)
        {
            fixed (int* p = a)
                addr = (long)p;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static LBox BoxAddr(int[] a)
        {
            fixed (int* p = a)
                return new LBox { A = (long)p, B = 0 };
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void H1(int[] a, int i) => H2(a, i + 1);
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void H2(int[] a, int i) => H3(a, i + 1);
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void H3(int[] a, int i) => H4(a, i + 1);
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void H4(int[] a, int i) => H5(a, i + 1);
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void H5(int[] a, int i) => H6(ref a[0], i + 1);
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void H6(ref int e, int i) => e = i;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void WriteArr(int[] a, int i) => a[i % a.Length] = i;

        [MethodImpl(MethodImplOptions.NoInlining)]
        static int Sum3(int[] a) => a[0] + a[1] + a[2];
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int ReadRef(in int x) => x;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void RunCtx(Ctx c, int i) => c.Out[i] = c.Lut[i % 3];
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void RunCtxRef(ref Ctx c, int i) => c.Out[i] = c.Lut[i % 3];
        static void RunCtxInline(Ctx c, int i) => c.Out[i] = c.Lut[i % 3];
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Apply(ref TargetS t, LutS l, int i)
        {
            t.Shift = l.Shift;
            t.Out[i] = l.Data[i % 3] >> t.Shift;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ReadOut(int[] a, out int v) => v = a[0];
        [MethodImpl(MethodImplOptions.NoInlining)]
#pragma warning disable CS1717
        static void Touch2(ref TwoArr s) => s.T = s.T;
#pragma warning restore CS1717
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void CopyRow(
            int[] src,
            ArrayView1D<int, Stride1D.Dense> dst,
            int i) => dst[i] = src[i % 3];
        [MethodImpl(MethodImplOptions.NoInlining)]
        static T GGet<T>(T[] a, int i) => a[i];
        [MethodImpl(MethodImplOptions.NoInlining)]
        static ref int Pick2(int[] a, int i) => ref a[i];
        [MethodImpl(MethodImplOptions.NoInlining)]
        static Ctx MakeCtx(ArrayView1D<int, Stride1D.Dense> d) =>
            new Ctx { Lut = Writable, Out = d };

        // Structures, tuples and closures that hold a table and other fields: a store
        // through the field of the table is rejected, the rest of the structure is not
        public static void F01_LocalCtxStore(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var c = new Ctx { Lut = Writable, Out = data };
            c.Lut[0] = index;
            c.Out[index] = 1;
        }
        public static void F02_CtxByValueHelperStore(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
            => StoreByValue(new Ctx { Lut = Writable, Out = data }, index);
        public static void F03_CtxByRefHelperStore(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var c = new Ctx { Lut = Writable, Out = data };
            StoreByRef(ref c, index);
        }
        public static void F05_ClosureStore(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var lut = Writable;
            Repeat(3, k => lut[k] = k + index);
            data[index] = 3;
        }
        public static void F06_SelectStore(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var p = index % 2 == 0
                ? new Ctx { Lut = Writable, Out = data }
                : new Ctx { Lut = Other, Out = data };
            p.Lut[1] = index;
            p.Out[index] = 4;
        }
        public static void F07_CursorLoopStore(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var cur = new Cursor { Src = Writable, Dst = data, Pos = 0 };
            for (int i = 0; i < 3; ++i)
            {
                cur.Src[cur.Pos] = index;
                cur.Dst[index] = cur.Src[cur.Pos];
                cur.Pos++;
            }
        }
        public static void F08_FactoryStore(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var ctx = MakeCtx(data);
            ctx.Lut[0] = index;
            ctx.Out[index] = 5;
        }
        public static void F09_StructArrayElementStore(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var cs = new Ctx[2];
            cs[1].Lut = Writable;
            cs[1].Out = data;
            cs[1].Lut[0] = index;
            cs[1].Out[index] = 6;
        }
        public static void F10_TwoFieldsOneTable(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var s = new TwoArr { T = Writable, L = new int[3] };
            Mix(ref s);
            s.T[0] = index;
            data[index] = s.L[0];
        }
        public static void F11_ReinterpretReferenceAsLong(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var a = Writable;
            long bits = Unsafe.As<int[], long>(ref a);
            *(int*)bits = index;
            data[index] = 7;
        }
        public static void F12_ReinterpretCtxAsLBox(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var c = new Ctx { Lut = Writable, Out = data };
            ref var b = ref Unsafe.As<Ctx, LBox>(ref c);
            long bits = b.A;
            *(int*)bits = index;
            c.Out[index] = 8;
        }
        public static void F13_ReadOnlyReinterpretControl(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var c = new Ctx { Lut = Writable, Out = data };
            ref var b = ref Unsafe.As<Ctx, LBox>(ref c);
            data[index] = c.Lut[1] + (int)b.B * 0;
        }
        public static void F14_ViewFieldStoreAfterCopyThroughHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var c = new Ctx { Lut = Writable, Out = data };
            var d = CopyCtx(c);
            d.Out[index] = d.Lut[0];
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static Ctx CopyCtx(Ctx c) => c;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void StoreByValue(Ctx c, int i) => c.Lut[0] = i;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void StoreByRef(ref Ctx c, int i) => c.Lut[1] = i;
        [MethodImpl(MethodImplOptions.NoInlining)]
#pragma warning disable CS1717
        static void Mix(ref TwoArr s) => s.T = s.T;
#pragma warning restore CS1717
        static void Repeat(int n, Action<int> body)
        {
            for (int i = 0; i < n; ++i)
                body(i);
        }

        // ===== Methods without implementation (expected: ILGPU1200 at the call) =====

        // An external method writes an element of a table through its out argument
        public static void E09_ExternalOutIntoTable(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            float m = CudaLibDevice.Frexp(1.5f, out Writable[1]);
            data[index] = Writable[1] + (int)m;
        }

        // ===== Reinterpreted addresses: the field indices of the IR are not the
        // fields of the memory (expected: ILGPU1200 at the store or the read) =====

        // Unsafe.Add on the address of a structure that is a field of another
        // structure reaches the field B, the table
        public static void G01c_NestedTwoFieldStructUnsafeAdd(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var o = new Outer3();
            o.In.A = new int[3];
            o.B = Writable;
            ref Inner2 r = ref Unsafe.Add(ref o.In, 1);
            r.A[0] = index;
            data[index] = Writable[0];
        }

        // The same with pointers: pi[1].P lies on o.Q, the table
        public static void G02c_NestedTwoFieldStructPointerArithmetic(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
            {
                var o = new POut2 { Q = p };
                PIn2* pi = &o.In;
                pi[1].P[0] = index;
            }
            data[index] = Writable[0];
        }

        // A view has two fields once it is lowered, so its length reads the bits of B
        public static void G03_SameKindCastViewLengthBits(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
            {
                var pp = new PP { A = p, B = p };
                ref VV vv = ref Unsafe.As<PP, VV>(ref pp);
                long bits = vv.V.Length;
                *(int*)bits = index;
            }
            data[index] = Writable[0];
        }

        // Q lies on C, not on the second field of the IR
        public static void G04_SameKindCastPointerField(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
            {
                var s = new PP3 { C = p };
                ref VP v = ref Unsafe.As<PP3, VP>(ref s);
                *v.Q = index;
            }
            data[index] = Writable[0];
        }

        // An array field and a view field swapped
        public static void G05_SameKindCastArrayAndView(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var s = new AV { T = Writable };
            ref AVSwap w = ref Unsafe.As<AV, AVSwap>(ref s);
            w.T[0] = index;
            data[index] = Writable[0];
        }

        // Two arrays as four pointers: C lies on the second array, the table
        public static void G30_SameKindCastArraysAsPointers(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var s = new TwoArr { T = new int[3], L = Writable };
            ref P4 q = ref Unsafe.As<TwoArr, P4>(ref s);
            *q.C = index;
            data[index] = Writable[0];
        }

        // An int[] and an int[,] have different layouts once they are lowered (a
        // view, and a view and the lengths), so Q lies on the table T
        public static void E01_ArrayRankCastStore(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
            {
                int local = 0;
                var s = new SrcAPT { A = new int[2], P = &local, T = p };
                ref DstMQR d = ref Unsafe.As<SrcAPT, DstMQR>(ref s);
                *d.Q = 300 + index;
            }
            data[index] = Writable[0];
        }

        // The address stored to the memory of one view parameter and read as a
        // long through another one: the host may pass views of one buffer
        public static void G26_ParameterAliasing(
            Index1D index,
            ArrayView1D<PtrBox, Stride1D.Dense> a,
            ArrayView1D<long, Stride1D.Dense> b)
        {
            fixed (int* p = Writable)
            {
                a[index] = new PtrBox { P = p };
                long bits = b[index];
                *(int*)bits = index;
            }
            b[index] = Writable[0];
        }
    }

    public struct Decoder
    {
        public ImmutableArray<int> Lut;
        public ArrayView1D<int, Stride1D.Dense> Dst;
        public int Pos;

        public void Emit(int v)
        {
            Dst[Pos] = v;
            Pos++;
        }
    }

    public struct Reader
    {
        public ImmutableArray<int> Lut;
        public int Pos;
        public int Next() => Lut[Pos++ % 3];
    }

    public struct Pair
    {
        public ImmutableArray<int> Lut;
        public ArrayView1D<int, Stride1D.Dense> Dst;
    }

    public struct Counted
    {
        public ImmutableArray<int> Lut;
        public int Count;
        public int Other;
    }

    public static class StructureKernels
    {
        public static readonly ImmutableArray<int> Codes = ImmutableArray.Create(1, 2, 3);
        public static readonly ImmutableArray<int> Codes2 =
            ImmutableArray.Create(4, 5, 6);

        // A decoder that holds a lookup table and its output buffer, in a loop
        public static void D1_DecoderLoop(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var d = new Decoder { Lut = Codes, Dst = data, Pos = index * 3 };
            for (int k = 0; k < 3; ++k)
                d.Emit(d.Lut[k]);
        }

        // The same with the output buffer outside the structure (control)
        public static void D2_ReaderLoopOutputOutside(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var r = new Reader { Lut = Codes, Pos = index };
            int s = 0;
            for (int k = 0; k < 3; ++k)
                s += r.Next();
            data[index] = s;
        }

        // A pair of table and output buffer chosen by a condition
        public static void D3_PairSelect(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var p = index % 2 == 0
                ? new Pair { Lut = Codes, Dst = data }
                : new Pair { Lut = Codes2, Dst = data };
            p.Dst[index] = p.Lut[1];
        }

        // A tuple of table and output buffer in a loop
        public static void D4_TupleLoop(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var t = (Lut: Codes, Dst: data, Pos: index);
            for (int k = 0; k < 2; ++k)
            {
                t.Dst[t.Pos] = t.Lut[k];
                t.Pos = (t.Pos + 1) % (int)data.Length;
            }
        }

        // A lambda that captures a local copy of the table reference and the output
        // buffer
        public static void D6_ClosureCapturesTableAndOutput(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var lut = Codes;
            Repeat(3, k => data[index] = lut[k]);
        }

        // The same lambda reading the static field directly (control)
        public static void D7_ClosureReadsStaticDirectly(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Repeat(3, k => data[index] = Codes[k]);
        }

        static void Repeat(int n, Action<int> body)
        {
            for (int k = 0; k < n; ++k)
                body(k);
        }

        // No table at all (control)
        public static void D5_DecoderNoTable(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var d = new Decoder { Dst = data, Pos = index * 3 };
            for (int k = 0; k < 3; ++k)
                d.Emit(k);
        }

        // ===== Merged addresses of different fields never reach the table =====

        // A helper that takes int references of a field and of a local
        public static void FRX1_RefIntHelperFieldAndLocal(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var c = new Counted { Lut = Codes, Count = index };
            int local = 1;
            Inc(ref c.Count);
            Inc(ref local);
            data[index] = c.Count + local + c.Lut[index % 3];
        }

        // A helper that takes int references of two fields
        public static void FRX2_RefIntHelperTwoFields(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var c = new Counted { Lut = Codes, Count = index, Other = 2 };
            Inc(ref c.Count);
            Inc(ref c.Other);
            data[index] = c.Count + c.Other + c.Lut[index % 3];
        }

        // A conditional reference to one of two int fields
        public static void FRX3_ConditionalRefField(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var c = new Counted { Lut = Codes, Count = index, Other = 2 };
            ref int r = ref (index % 2 == 0 ? ref c.Count : ref c.Other);
            r += 5;
            data[index] = c.Count + c.Other + c.Lut[index % 3];
        }

        // A read-only in helper over a field and a local
        public static void FRX4_InIntHelperFieldAndLocal(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var c = new Counted { Lut = Codes, Count = index };
            int local = 3;
            data[index] = ReadIn(in c.Count) + ReadIn(in local) + c.Lut[1];
        }

        // A decoder whose position a helper advances, also used for a local
        public static void FRX5_DecoderPositionHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var d = new Decoder { Lut = Codes, Dst = data, Pos = index };
            int k = 0;
            Inc(ref k);
            Inc(ref d.Pos);
            d.Dst[index] = d.Lut[(d.Pos + k) % 3];
        }

#pragma warning disable CS8500 // The pointer to a structure holding a table
        // A structure with a pointer to a local structure that holds the table, and
        // the output view: the local counts as memory of the parameters (a known
        // false rejection, see FalseRejectionProbes)
        public static unsafe void V04_EnvPointerToLocalAndView(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var b = new LutBox { Lut = Codes, N = 2 };
            var env = new LutEnv { B = &b, Out = data };
            RunEnv(env, index);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static unsafe void RunEnv(LutEnv env, int i) =>
            env.Out[i] = env.B->Lut[i % 3] + env.B->N;

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Inc(ref int x) => x++;

        [MethodImpl(MethodImplOptions.NoInlining)]
        static int ReadIn(in int x) => x;
    }

    public struct LutBox
    {
        public ImmutableArray<int> Lut;
        public int N;
    }

    public unsafe struct LutEnv
    {
        public LutBox* B;
        public ArrayView1D<int, Stride1D.Dense> Out;
    }
#pragma warning restore CS8500

    public ref struct RefBox
    {
        public ref int R;
    }

    public static class ReferenceKernels
    {
        public static readonly int[] Writable = [1, 2, 3];

        public static void R1_RefFieldStore(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var rb = new RefBox { R = ref Writable[0] };
            rb.R = index;
            data[index] = Writable[0];
        }
        public static void R2_RefFieldFromHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var rb = MakeRefBox(index % 3);
            rb.R = index;
            data[index] = Writable[0];
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static RefBox MakeRefBox(int i) => new RefBox { R = ref Writable[i] };
    }

    private static readonly CompilationProperties Inline =
        new(ArrayMode: ArrayMode.InlineMutableStaticArrays);

    private static readonly BackendType[] AllBackends =
    [
        BackendType.CPU,
        BackendType.Cuda,
        BackendType.ROCm,
        BackendType.Metal,
        BackendType.OpenCL,
    ];

    /// <summary>
    /// The kernels and their outcome on the CPU, Cuda, ROCm, Metal and OpenCL: O
    /// compiles, S fails with the store error, E fails with the address escape error and
    /// - is not tested (the kernel is not supported by the frontend on that backend).
    /// The last column is the source of the line that the error points to.
    /// </summary>
    private static readonly string[][] Probes =
    [
        [
            "StoreKernels",
            "S01_GenericStructReturn",
            "SSSSS",
            "GBox(Writable).A[0] = index;"
        ],
        ["StoreKernels", "S02_GenericRefReturn", "SSSSS", "GAt(Writable, 1) = index;"],
        [
            "StoreKernels",
            "E09_ExternalOutIntoTable",
            "EEEEE",
            "float m = CudaLibDevice.Frexp(1.5f, out Writable[1]);"
        ],
        ["StoreKernels", "S03_OwnStructGetter", "SSSSS", "OwnBox().A[0] = index;"],
        ["StoreKernels", "S04_NestedStructByRef", "SSSSS", "o.In.A[0] = index;"],
        [
            "StoreKernels",
            "S05_NestedStructHelperStore",
            "SSSSS",
            "static void StoreOuter(Outer o, int i) => o.I"
        ],
        ["StoreKernels", "S06_ArrayOfStructs", "SSSSS", "hs[index % 2].A[0] = index;"],
        ["StoreKernels", "S07_LocalArrayHoldsAddress", "EEEEE", "ps[0] = (long)p;"],
        ["StoreKernels", "S08_PointerArith", "SSSSS", "*q = index;"],
        ["StoreKernels", "S09_NullBaseIndex", "EEEEE", "long a = (long)p;"],
        ["StoreKernels", "S11_PointerDifference", "EEEEE", "long d = p - q;"],
        [
            "StoreKernels",
            "S12_UnsafeAsArrayRef",
            "SSSSS",
            "Unsafe.As<int[], uint[]>(ref t)[0] = (uint)in"
        ],
        ["StoreKernels", "S19_UnsafeWritePtr", "SSSSS", ""],
        [
            "StoreKernels",
            "S20_WiderWrite",
            "SSSSS",
            "Unsafe.As<int, long>(ref Writable[0]) = index"
        ],
        [
            "StoreKernels",
            "S21_AddressInIntStructHelper",
            "EEEEE",
            "var b = new LBox { A = (long)p, B = 1 };"
        ],
        ["StoreKernels", "S21b_AddressInIntStructInline", "SSSSS", "*(int*)b.A = index;"],
        ["StoreKernels", "S22_DoubleRoundTrip", "EEEEE", "double d = (long)p;"],
        [
            "StoreKernels",
            "S23_BitCastRoundTrip",
            "EEEEE",
            "double d = BitConverter.Int64BitsToDouble((lo"
        ],
        ["StoreKernels", "S24_ImplicitFlow", "EEEEE", "long a = (long)p;"],
        ["StoreKernels", "S25_SharedVariableHoldsAddress", "EEEEE", "s = (long)p;"],
        ["StoreKernels", "S26_SharedViewHoldsAddress", "EEEEE", "sv[0] = (long)p;"],
        [
            "StoreKernels",
            "S27_SharedTwoAllocsAlias",
            "EEEEE",
            "a[Group.Index] = (long)p;"
        ],
        ["StoreKernels", "S28_AtomicAdd", "SSSSS", "Atomic.Add(ref Writable[0], index);"],
        ["StoreKernels", "S29_InterlockedIncrement", "SSSSS", ""],
        [
            "StoreKernels",
            "S30_InterlockedExchange",
            "SSSSS",
            "Interlocked.Exchange(ref Writable[1], index);"
        ],
        [
            "StoreKernels",
            "S31_AtomicCompareExchange",
            "SSSSS",
            "Atomic.CompareExchange(ref Writable[2], 3, in"
        ],
        [
            "StoreKernels",
            "S32_AtomicInHelper",
            "SSSSS",
            "static void MaxHelper(ref int x, int v) => At"
        ],
        [
            "StoreKernels",
            "S33_AtomicOnStructField",
            "SSSSS",
            "Atomic.Add(ref Pts[0].Y, index);"
        ],
        [
            "StoreKernels",
            "S40_SpanFromPointer",
            "SSSSS",
            "new Span<int>(p, 3)[1] = index;"
        ],
        [
            "StoreKernels",
            "S41_ShuffleAddress",
            "EEEEE",
            "long b = Warp.Shuffle((long)p, 0);"
        ],
        [
            "StoreKernels",
            "S42_ShuffleStructAddress",
            "EEEEE",
            "var lb = new LBox { A = (long)p, B = 2 };"
        ],
        [
            "StoreKernels",
            "S43_GroupBroadcastAddress",
            "EEEEE",
            "long b = Group.Broadcast((long)p, 0);"
        ],
        [
            "StoreKernels",
            "S44_DelegateLambda",
            "SSSSS",
            "Action<int[], int> w = static (a, i) => a[0]"
        ],
        [
            "StoreKernels",
            "S45_DelegateToHelper",
            "SSSSS",
            "ApplyD(Writable, index, static (a, i) => a[1]"
        ],
        [
            "StoreKernels",
            "S46_StaticLocalFunctionNoInline",
            "SSSSS",
            "static void Loc(int[] a, int i) => a[0] = i;"
        ],
        [
            "StoreKernels",
            "S47_InterfaceConstrainedCall",
            "SSSSS",
            "public void Write(int[] a, int i) => a[0] = i;"
        ],
        ["StoreKernels", "S48_Recursion3WithPhis", "SSSSS", "w[2] = n;"],
        ["StoreKernels", "S49_Recursion3OutWithPhis", "SSSSS", "s[0] = n;"],
        [
            "StoreKernels",
            "S50_MultiDimHelper",
            "SSSSS",
            "static void SetGrid(int[,] g, int i) => g[0,"
        ],
        ["StoreKernels", "S51_MultiDimRefLocal", "SSSSS", "r = index;"],
        [
            "StoreKernels",
            "S52_ImmutableAsArray",
            "SSSSS",
            "ImmutableCollectionsMarshal.AsArray(Imm)![0]"
        ],
        [
            "StoreKernels",
            "S54_StructElementHelper",
            "SSSSS",
            "static void Bump(ref Pt p) => p.X++;"
        ],
        [
            "StoreKernels",
            "S56_InStructHelper",
            "SSSSS",
            "static void WriteBoxIn(in ArrayBox b, int i)"
        ],
        [
            "StoreKernels",
            "S57_RefOfRefLocal",
            "SSSSS",
            "static void Poke2(ref int[] a, int i) => a[2]"
        ],
        ["StoreKernels", "S60_AddressThroughOutLong", "EEEEE", "addr = (long)p;"],
        ["StoreKernels", "S62_SelectPointer", "SSSSS", "*r = index;"],
        [
            "StoreKernels",
            "S63_AddressInIntStructThroughMemory",
            "EEEEE",
            "bs[0].A = (long)p;"
        ],
        [
            "StoreKernels",
            "S64_AddressInIntStructReturned",
            "EEEEE",
            "return new LBox { A = (long)p, B = 0 };"
        ],
        [
            "StoreKernels",
            "S65_PointerChainOfHelpers",
            "SSSSS",
            "static void H6(ref int e, int i) => e = i;"
        ],
        [
            "StoreKernels",
            "S66_LargeTableNoInlineStoreConstant",
            "SSSSS",
            "static void WriteArr(int[] a, int i) => a[i %"
        ],
        ["StoreKernels", "V01_HelperReadsTableAndLocal", "OOOOO", ""],
        ["StoreKernels", "V02_HelperReadsRefOfTableAndBuffer", "OOO--", ""],
        ["StoreKernels", "V03_CtxByValueNoInline", "OOOOO", ""],
        ["StoreKernels", "V04_CtxByRefNoInline", "OOOOO", ""],
        ["StoreKernels", "V05_CursorLoopCarried", "OOOOO", ""],
        ["StoreKernels", "V06_CtxSelect", "OOOOO", ""],
        ["StoreKernels", "V08_IntFieldOfTableStruct", "OOOOO", ""],
        ["StoreKernels", "V09_OutIntFromTableHelper", "OOOOO", ""],
        ["StoreKernels", "V11_StructTableAndLocalField", "OOOOO", ""],
        ["StoreKernels", "V12_HelperReadsTableWritesBuffer", "OOOOO", ""],
        ["StoreKernels", "V13_GenericReadHelper", "OOOOO", ""],
        ["StoreKernels", "V14_LargeTableNullCheck", "OOOOO", ""],
        ["StoreKernels", "V15_OwnBoxRead", "OOOOO", ""],
        ["StoreKernels", "V16_CtxInlinedNoPhi", "OOOOO", ""],
        ["StoreKernels", "V17_CtxInlinedHelper", "OOOOO", ""],
        ["StoreKernels", "V19_WritesBufferThroughOutOfTableStruct", "OOOOO", ""],
        ["StoreKernels", "P01_PassedAndMerged", "OOOOO", ""],
        ["StoreKernels", "P02_TwoTablesOneHelper", "OOOOO", ""],
        ["StoreKernels", "P03_ElementRefAndArray", "OOO--", ""],
        ["StoreKernels", "F01_LocalCtxStore", "SSSSS", "c.Lut[0] = index;"],
        [
            "StoreKernels",
            "F02_CtxByValueHelperStore",
            "SSSSS",
            "static void StoreByValue(Ctx c, int i) => c.L"
        ],
        [
            "StoreKernels",
            "F03_CtxByRefHelperStore",
            "SSSSS",
            "static void StoreByRef(ref Ctx c, int i) => c"
        ],
        [
            "StoreKernels",
            "F05_ClosureStore",
            "SSSSS",
            "Repeat(3, k => lut[k] = k + index);"
        ],
        ["StoreKernels", "F06_SelectStore", "SSSSS", "p.Lut[1] = index;"],
        ["StoreKernels", "F07_CursorLoopStore", "SSSSS", "cur.Src[cur.Pos] = index;"],
        ["StoreKernels", "F08_FactoryStore", "SSSSS", "ctx.Lut[0] = index;"],
        ["StoreKernels", "F09_StructArrayElementStore", "SSSSS", "cs[1].Lut[0] = index;"],
        ["StoreKernels", "F10_TwoFieldsOneTable", "SSSSS", "s.T[0] = index;"],
        [
            "StoreKernels",
            "F11_ReinterpretReferenceAsLong",
            "EEEEE",
            "long bits = Unsafe.As<int[], long>(ref a);"
        ],
        ["StoreKernels", "F12_ReinterpretCtxAsLBox", "EEEEE", "long bits = b.A;"],
        ["StoreKernels", "F13_ReadOnlyReinterpretControl", "OOOOO", ""],
        ["StoreKernels", "F14_ViewFieldStoreAfterCopyThroughHelper", "OOOOO", ""],
        ["StructureKernels", "D1_DecoderLoop", "OOOOO", ""],
        ["StructureKernels", "D2_ReaderLoopOutputOutside", "OOOOO", ""],
        ["StructureKernels", "D3_PairSelect", "OOOOO", ""],
        ["StructureKernels", "D4_TupleLoop", "OOOOO", ""],
        ["StructureKernels", "D6_ClosureCapturesTableAndOutput", "OOOOO", ""],
        ["StructureKernels", "D7_ClosureReadsStaticDirectly", "OOOOO", ""],
        ["StructureKernels", "D5_DecoderNoTable", "OOOOO", ""],
        [
            "StoreKernels",
            "G01c_NestedTwoFieldStructUnsafeAdd",
            "EEEEE",
            "r.A[0] = index;"
        ],
        [
            "StoreKernels",
            "G02c_NestedTwoFieldStructPointerArithmetic",
            "SSS--",
            "pi[1].P[0] = index;"
        ],
        [
            "StoreKernels",
            "G03_SameKindCastViewLengthBits",
            "EEEEE",
            "long bits = vv.V.Length;"
        ],
        ["StoreKernels", "G04_SameKindCastPointerField", "SSSSS", "*v.Q = index;"],
        ["StoreKernels", "G05_SameKindCastArrayAndView", "EEEEE", "w.T[0] = index;"],
        ["StoreKernels", "G30_SameKindCastArraysAsPointers", "SSSSS", "*q.C = index;"],
        [
            "StoreKernels",
            "G26_ParameterAliasing",
            "EEEEE",
            "a[index] = new PtrBox { P = p };"
        ],
        [
            "StoreKernels",
            "E01_ArrayRankCastStore",
            "SSSSS",
            "*d.Q = 300 + index;"
        ],
        ["StructureKernels", "FRX1_RefIntHelperFieldAndLocal", "OOOOO", ""],
        ["StructureKernels", "FRX2_RefIntHelperTwoFields", "OOOOO", ""],
        ["StructureKernels", "FRX3_ConditionalRefField", "OOOOO", ""],
        ["StructureKernels", "FRX4_InIntHelperFieldAndLocal", "OOOOO", ""],
        ["StructureKernels", "FRX5_DecoderPositionHelper", "OOOOO", ""],
        ["ReferenceKernels", "R1_RefFieldStore", "SSSSS", "rb.R = index;"],
        ["ReferenceKernels", "R2_RefFieldFromHelper", "SSSSS", "rb.R = index;"],
    ];

    /// <summary>
    /// Kernels that never store to a table but that the analysis rejects (documented):
    /// the store goes to a local array, and the elements of an array of structures
    /// share one entry, as does a helper parameter that is called with a table and with
    /// a local array. A local structure that a structure holds together with the output
    /// view counts as memory of the parameters.
    /// </summary>
    private static readonly string[][] FalseRejectionProbes =
    [
        [
            "StoreKernels",
            "V10_ArrayOfStructsTableAndLocal",
            "SSSSS",
            "hs[1].A[0] = index;"
        ],
        ["StoreKernels", "V18_TableAndBufferSameRefHelperReads", "SSSSS", "b = index;"],
        [
            "StructureKernels",
            "V04_EnvPointerToLocalAndView",
            "EEEEE",
            "var b = new LutBox { Lut = Codes, N = 2 };"
        ],
    ];

    private static TheoryData<string, string, char, string, BackendType> Expand(
        string[][] probes)
    {
        var data = new TheoryData<string, string, char, string, BackendType>();
        foreach (var probe in probes)
        {
            for (int i = 0; i < AllBackends.Length; ++i)
            {
                if (probe[2][i] != '-')
                    data.Add(probe[0], probe[1], probe[2][i], probe[3], AllBackends[i]);
            }
        }
        return data;
    }

    public static TheoryData<string, string, char, string, BackendType> ProbeRows =>
        Expand(Probes);

    public static TheoryData<string, string, char, string, BackendType>
        FalseRejectionRows => Expand(FalseRejectionProbes);

    /// <summary>
    /// The reason that the message of an escape row names, for the rows whose reason
    /// is the point of the row (like StaticArrayInlineAsmTests does for its rows).
    /// </summary>
    private static readonly System.Collections.Generic.Dictionary<string, string>
        ExpectedReasons = new()
        {
            [
                "E09_ExternalOutIntoTable"
            ] = "an argument of a method without implementation, such as an out "
                + "parameter of CudaLibDevice",
            [
                "V04_EnvPointerToLocalAndView"
            ] = "this includes a local array or structure that one structure, tuple or "
                + "closure holds together with such a view",
        };

    private static void AssertProbe(
        string group,
        string kernelName,
        char outcome,
        string source,
        BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var kernel = typeof(StaticArrayProbeTests)
            .GetNestedType(group)!
            .GetMethod(kernelName)!;
        var properties = group == nameof(StructureKernels) ? new() : Inline;
        if (outcome == 'O')
        {
            // A valid kernel generates code here; whether the native compilers
            // accept it is checked by StaticTableNativeCompileTests
            var code = helper.GenerateBackendCode(kernel, backend, properties);
            Assert.False(string.IsNullOrWhiteSpace(code.SourceCode));
            return;
        }

        var exception = Assert.Throws<KernelCompilationException>(() =>
            helper.GenerateBackendCode(kernel, backend, properties));
        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Contains(
            outcome == 'S'
                ? "Cannot store to an element of the static array"
                : "Cannot use the address of an element of the static array",
            exception.Message,
            StringComparison.Ordinal);
        if (ExpectedReasons.TryGetValue(kernelName, out var reason))
        {
            Assert.Contains(reason, exception.Message, StringComparison.Ordinal);
        }
        if (source.Length < 1)
        {
            // The store is in the source of the library (Interlocked, Unsafe)
            return;
        }
        var location = Assert.IsAssignableFrom<FileLocation>(exception.Location);
        Assert.Equal(
            nameof(StaticArrayProbeTests) + ".cs",
            Path.GetFileName(location.FileName));
        var line = File.ReadAllLines(location.FileName)[location.StartLine - 1];
        Assert.Contains(source, line, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(ProbeRows))]
    public void Probe_GeneratesCodeOrIsRejectedAtTheUse(
        string group,
        string kernelName,
        char outcome,
        string source,
        BackendType backend) =>
        AssertProbe(group, kernelName, outcome, source, backend);

    // A variable, a helper parameter or an array of structures that ever holds a table
    // counts as the table (the analysis follows the fields of a structure, but not the
    // elements of arrays or the contexts of calls), so these kernels, whose stores go
    // to a local array, are rejected as well
    [Theory]
    [MemberData(nameof(FalseRejectionRows))]
    public void StoreToLocalThroughSharedStorage_IsRejected(
        string group,
        string kernelName,
        char outcome,
        string source,
        BackendType backend) =>
        AssertProbe(group, kernelName, outcome, source, backend);
}
