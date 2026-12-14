// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelDiagnosticTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Frontend;
using ILGPUC.IR;
using ILGPUC.Roslyn.Generation;
using ILGPUC.Tests.Framework;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Xunit;
using MetadataReference = Microsoft.CodeAnalysis.MetadataReference;
using RoslynLocation = Microsoft.CodeAnalysis.Location;
using RoslynOptimizationLevel = Microsoft.CodeAnalysis.OptimizationLevel;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests that errors in kernel code are reported as diagnostics (ILGPU12xx) with
/// the identifier, message and source location of the offending code.
/// </summary>
public sealed class KernelDiagnosticTests
{
    #region Kernels

    // Kernels defined here (not in Kernels/) to avoid auto-discovery by
    // KernelRegistry. Every rejected line is marked with a comment naming the
    // test, which the test looks up to check the reported location.
    internal unsafe struct Chunk2K
    {
        public fixed int Data[512];
    }

    private static class Kernels
    {
        private static int Apply(Func<int, int> f, int x) => f(x);

        private static Func<int, int> Make() => x => x * 2;

        // r1_returned: the delegate returned from Make was bound to the only
        // other lambda of the method, computing 303 304 305 306
        public static void ReturnedDelegateWithOtherLambdaKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int a = Apply(x => x + 3, 0);
            var f = Make();
            data[index] = f(data[index]) + 100 * a; // ReturnedDelegateWithOtherLambda
        }

        private static int ApplyIn(in Func<int, int> f, int x) => f(x);

        public static void DelegatePassedByReferenceKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Func<int, int> g = x => x + 1;
            data[index] = ApplyIn(in g, data[index]); // DelegatePassedByReference
        }

        private static void Touch(ref Func<int, int> f) { }

        // r4_addrtaken: computed 0 10 20 30 instead of 1 2 20 30 on CPU and
        // Metal, as the variable was bound to the last store in code order
        public static void AddressTakenDelegateLocalKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Func<int, int> f = x => x + 1;
            if (data[index] > 1)
                f = x => x * 10;
            Touch(ref f); // AddressTakenDelegateLocal
            data[index] = f(data[index]);
        }

        private static int ApplyReassigned(Func<int, int> f, int x)
        {
            if (x > 1)
                f = y => y * 10;
            Touch(ref f); // AddressTakenDelegateParameter
            return f(x);
        }

        public static void AddressTakenDelegateParameterKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = ApplyReassigned(x => x + 1, data[index]);
        }

        private static void Pick(int c, out Func<int, int> f) => f = x => x * c;

        public static void OutDelegateKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Pick(data[index], out var f); // OutDelegate
            data[index] = f(data[index]);
        }

        public static void NullConditionalInvokeKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Func<int, int> f = x => x + 1;
            data[index] = f?.Invoke(data[index]) ?? -1; // NullConditionalInvoke
        }

        private static int ApplyChecked(Func<int, int>? f, int x) =>
            f != null ? f(x) : -1; // NullCheckInHelper

        public static void NullCheckInHelperKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = ApplyChecked(x => x + 1, data[index]);
        }

        public static void DelegateEqualityKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Func<int, int> f = x => x + 1;
            Func<int, int> g = x => x * 2;
            data[index] = f == g ? 100 : 7; // DelegateEquality
        }

        public static void DelegateCombineKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Func<int, int> f = x => x + 1;
            f += x => x * 2; // DelegateCombine
            data[index] = f(data[index]);
        }

        public static void DynamicInvokeKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Func<int, int> f = x => x + 1;
            data[index] = (int)f.DynamicInvoke(data[index])!; // DynamicInvoke
        }

        public static void CastToDelegateKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Delegate d = (Func<int, int>)(x => x + 1);
            var f = (Func<int, int>)d; // CastToDelegate
            data[index] = f(data[index]);
        }

        // k26_capshared: crashed with an access violation on CPU and failed to
        // load the kernel on Metal
        public static void ClosureCapturesSharedMemoryKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var shared = Group.GetSharedMemory<int>(4); // ClosureCapturesSharedMemory
            shared[Group.Index] = Group.Index * 3;
            Group.Barrier();
            Func<int, int> read = j => shared[j];
            data[index] = read(3 - Group.Index);
        }

        // Captured parameters are copied into the closure on entry, which is
        // located at the first statement
        private static int ReadThroughClosure(ArrayView<int> view, int j)
        {
            Func<int, int> read = k => view[k]; // ClosureCapturesSharedMemoryParameter
            return read(j);
        }

        public static void ClosureCapturesSharedMemoryParameterKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var shared = Group.GetSharedMemory<int>(4);
            shared[Group.Index] = Group.Index * 3;
            Group.Barrier();
            data[index] = ReadThroughClosure(shared, 3 - Group.Index);
        }

        public static void LocalFunctionCapturesLocalMemoryKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var local = Group.GetLocalMemoryPerThread<int>(4); // LocalMemoryCapture
            for (int k = 0; k < 4; ++k)
                local[k] = k * 3;
            int Read(int j) => local[j];
            data[index] = Read(index.X);
        }

        // r3_capdelegate: a closure capturing a delegate
        // Closures allocated on entry are located at the first statement
        public static void ClosureCapturesDelegateKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Func<int, int> f = x => x + 1; // ClosureCapturesDelegate
            Func<int, int> g = y => f(y) * 2;
            data[index] = g(data[index]);
        }

        private struct Holder
        {
            public Func<int, int> F;
            public int B;
        }

        // r5_structret: a structure with a delegate field
        public static void StructWithDelegateFieldKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var holder = new Holder { F = x => x * 2, B = 1 }; // StructWithDelegateField
            data[index] = holder.F(data[index]) + holder.B;
        }

        // k24_tuple: a tuple with a delegate element
        public static void TupleWithDelegateKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            (Func<int, int> F, int B) t = (x => x + 1, 3); // TupleWithDelegate
            data[index] = t.F(data[index]) + t.B;
        }

        // k23_array: an array of delegates
        public static void DelegateArrayKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var array = new Func<int, int>[] { x => x + 1 }; // DelegateArray
            data[index] = array[0](data[index]);
        }

        // A multidimensional array of delegates
        public static void MultiDimDelegateArrayKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var array = new Func<int, int>[1, 1]; // MultiDimDelegateArray
            array[0, 0] = x => x + 1;
            data[index] = array[0, 0](data[index]);
        }

        // A member of System.Array that has no kernel implementation
        public static void ArrayRankKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var array = new int[2, 2];
            data[index] = array.Rank; // ArrayRank
        }

        // Another member of System.Array without kernel implementation
        public static void ArrayCloneKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var array = new int[2, 2];
            var clone = (int[,])array.Clone(); // ArrayClone
            data[index] = clone.GetLength(0);
        }

        // k36_nestedlambda: a capturing lambda creating another lambda
        public static void NestedLambdaKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int k = 3; // NestedLambda
            Func<int, int> outer = x =>
            {
                Func<int, int> inner = y => y * k;
                return inner(x) + 1;
            };
            data[index] = outer(data[index]);
        }

        private static readonly Func<int, int> StaticOperation = x => x * 3;

        // p06_staticfield: a static readonly delegate field
        public static void DelegateStaticFieldKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = StaticOperation(data[index]); // DelegateStaticField
        }

        private static readonly ArrayView<int> StaticView = default;

        // A static readonly view compiled to a load from a null pointer
        public static void StaticViewFieldKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = StaticView[index]; // StaticViewField
        }

        private struct Adder
        {
            public int K;
            public readonly int Add(int x) => x + K;
        }

        // k19_structmethodgroup: a delegate created from a struct method
        public static void StructMethodGroupKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var adder = new Adder { K = 5 };
            Func<int, int> f = adder.Add; // StructMethodGroup
            data[index] = f(data[index]);
        }

        // p15_loopcapture: a closure allocated in a loop
        public static void ClosureInLoopKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int sum = 0;
            for (int i = 0; i < 4; i++) // ClosureInLoop
            {
                int captured = i;
                Func<int> f = () => captured;
                sum += f();
            }
            data[index] = sum;
        }

        private static int SumOver(Func<int, int> f, int n) =>
            n <= 0 ? 0 : f(n) + SumOver(f, n - 1); // DelegateRecursion

        public static void DelegateRecursionKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = SumOver(x => x * 2, data[index]);
        }

        // k27_expression: an expression tree
        public static void ExpressionKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            System.Linq.Expressions.Expression<Func<int, int>> e = x => x + 1;
            data[index] = e.Parameters.Count;
        }

        // The address of a local variable converted to an integer and back
        public static unsafe void LocalAddressRoundTripKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int value = 0;
            long address = (long)&value;
            *(int*)address = data[index]; // LocalAddressRoundTrip
            data[index] = value;
        }

        // An integer holding a local address moved in a loop
        public static unsafe void LocalAddressLoopKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int value = 0;
            long address = (long)&value;
            for (int i = 0; i < data[index]; ++i)
                address += 4;
            *(int*)address = data[index]; // LocalAddressLoop
            data[index] = value;
        }

        // An array of the previous iteration used after the next allocation
        public static void ArrayReusedInLoopKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int[]? prev = null;
            for (int k = 0; k < 2; ++k)
            {
                var a = new int[1]; // ArrayReusedInLoop
                a[0] = k;
                if (prev != null)
                    data[index] = prev[0];
                prev = a;
            }
        }

        // One of two integers holding local addresses
        public static unsafe void LocalAddressSelectKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int first = 0;
            int second = 0;
            long address = data[index] > 0 ? (long)&first : (long)&second;
            *(int*)address = data[index]; // LocalAddressSelect
            data[index] = first + second;
        }

        // One of two integers holding shared addresses
        public static unsafe void SharedAddressSelectKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var shared = Group.GetSharedMemory<int>(2);
            long address = data[index] > 0
                ? (long)Unsafe.AsPointer(ref shared[0])
                : (long)Unsafe.AsPointer(ref shared[1]);
            *(int*)address = data[index]; // SharedAddressSelect
            Group.Barrier();
            data[index] = shared[0] + shared[1];
        }

        // A helper that converts the integer it is passed to a pointer
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static unsafe void WriteAt(long address, int value) =>
            *(int*)address = value; // LocalAddressHelper

        // An integer holding a local address passed to a helper
        public static unsafe void LocalAddressHelperKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int value = 0;
            WriteAt((long)&value, data[index]);
            data[index] = value;
        }

        // A helper that returns the integer it is passed
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static long Id(long address) => address;

        // An integer holding a local address returned from a helper
        public static unsafe void LocalAddressReturnKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int value = 0;
            *(int*)Id((long)&value) = data[index]; // LocalAddressReturn
            data[index] = value;
        }

        // The distance of two local addresses, which is never converted back to
        // an address, moved after a conditional
        public static unsafe void LocalOffsetSelectKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int first = 0;
            int second = 0;
            nint offset = (nint)(&second) - (nint)(&first);
            if (data[index] > 0)
                offset += 1;
            data[index] = (int)offset + first + second;
        }

        // The distance of two local addresses stored as a native integer
        public static unsafe void LocalOffsetStoreKernel(
            Index1D index,
            ArrayView1D<nint, Stride1D.Dense> data)
        {
            int first = 0;
            int second = 0;
            nint offset = (nint)(&second) - (nint)(&first);
            if (data[index] > 0)
                offset += 1;
            data[index] = offset + first + second;
        }

        // A helper that converts the native integer it is passed to an integer
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int ToInt(nint offset) => (int)offset;

        // The distance of two local addresses passed to a helper
        public static unsafe void LocalOffsetHelperKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int first = 0;
            int second = 0;
            data[index] = ToInt((nint)(&second) - (nint)(&first)) + first + second;
        }

        // A mask computed from the distance of two local addresses in a loop
        public static unsafe void LocalOffsetLoopKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int first = 0;
            int second = 0;
            int count = 0;
            nint mask = (nint)(&second) - (nint)(&first);
            for (int i = 0; i < data[index]; ++i)
            {
                mask += 1;
                if (mask != 0)
                    ++count;
                mask &= 7;
            }
            data[index] = (int)mask + count + first + second;
        }

        // Shared memory indexed by one of two distances of shared addresses
        public static unsafe void SharedOffsetIndexKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var shared = Group.GetSharedMemory<int>(4);
            nint start = (nint)Unsafe.AsPointer(ref shared[0]);
            nint distance = data[index] > 0
                ? (nint)Unsafe.AsPointer(ref shared[2]) - start
                : (nint)Unsafe.AsPointer(ref shared[1]) - start;
            shared[(int)(distance / 4)] = data[index];
            Group.Barrier();
            data[index] = shared[1] + shared[2];
        }

        // One of two native integers holding local addresses, aligned before it
        // is converted to a pointer
        public static unsafe void LocalAddressAlignedSelectKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int first = 0;
            int second = 0;
            nint address = data[index] > 0 ? (nint)(long)&first : (nint)(long)&second;
            *(int*)(address & ~(nint)3) = data[index]; // LocalAddressAlignedSelect
            data[index] = first + second;
        }

        // A helper that aligns the native integer it is passed
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static unsafe void WriteAligned(nint address, int value) =>
            *(int*)(address & ~(nint)3) = value; // SharedAddressAlignedHelper

        // A native integer holding a shared address passed to a helper
        public static unsafe void SharedAddressAlignedHelperKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var shared = Group.GetSharedMemory<int>(1);
            WriteAligned((nint)(long)Unsafe.AsPointer(ref shared[0]), data[index]);
            Group.Barrier();
            data[index] = shared[0];
        }

        // A helper that returns the native integer it is passed, calling itself
        // in tail position
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static nint Pass(nint value, int count) =>
            count <= 0 ? value : Pass(value, count - 1);

        public struct IntPair
        {
            public int A;
            public int B;
        }

        // A local address moved by a native integer offset computed in a loop
        public static unsafe void LocalAddressOffsetKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            IntPair pair = default;
            nint offset = 0;
            for (int i = 0; i < (data[index] & 1); ++i)
                offset += 4;
            *(int*)((nint)(long)&pair.A + offset) = data[index]; // LocalAddressOffset
            data[index] = pair.A + pair.B;
        }

        // A pointer loaded from memory, of unknown origin, moved by an integer
        // offset that holds the address of a local
        public static unsafe void LoadedPointerLocalOffsetKernel(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data)
        {
            int value = (int)data[index];
            byte* loaded = *(byte**)Unsafe.AsPointer(ref data[index]);
            *(int*)(loaded + (int)(long)&value) = 1; // LoadedPointerLocalOffset
            data[index] = value;
        }

        private struct NativeValue
        {
            public nint Value;
            public int Count;
        }

        // A helper that writes to the address in a field of a structure
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static unsafe void WriteTo(NativeValue target, int value) =>
            *(int*)target.Value = value + target.Count;

        // A native integer holding a local address in a field of a structure
        public static unsafe void LocalAddressFieldKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int value = 0;
            NativeValue target = default;
            target.Value = (nint)(long)&value; // LocalAddressField
            target.Count = data[index];
            WriteTo(target, data[index]);
            data[index] = value;
        }

        // The distance of two local addresses returned from a helper
        public static unsafe void LocalOffsetReturnKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int first = 0;
            int second = 0;
            nint distance = Pass((nint)(&second) - (nint)(&first), data[index]);
            data[index] = (int)distance + first + second;
        }

        // A helper that adds the fields of a structure
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int Sum(NativeValue value) => (int)value.Value + value.Count;

        // The distance of two local addresses in a field of a structure, moved
        // after a conditional and passed to a helper
        public static unsafe void LocalOffsetFieldKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int first = 0;
            int second = 0;
            NativeValue distance = default;
            distance.Value = (nint)(&second) - (nint)(&first);
            if (data[index] > 0)
                distance.Value += 1;
            distance.Count = data[index];
            data[index] = Sum(distance) + first + second;
        }

        private struct AddressAndDistance
        {
            public long Address;
            public long Distance;
        }

        private struct CountedTarget
        {
            public int Count;
            public AddressAndDistance Target;
        }

        // A helper that sets the distance in a structure
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static AddressAndDistance WithDistance(
            AddressAndDistance target,
            long distance)
        {
            target.Distance = distance;
            return target;
        }

        // A helper that writes the distance in a structure to its address
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static unsafe void WriteDistance(CountedTarget counted) =>
            *(int*)counted.Target.Address = (int)counted.Target.Distance + counted.Count;

        // One of two structures holding a view address and the distance of two
        // local addresses in their fields, passed to helpers in a structure
        public static unsafe void GlobalAddressFieldKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int first = 0;
            int second = 0;
            AddressAndDistance forward = default;
            forward.Address = (long)Unsafe.AsPointer(ref data[index]);
            forward.Distance = (long)&second - (long)&first;
            AddressAndDistance backward = default;
            backward.Address = forward.Address;
            backward.Distance = (long)&first - (long)&second;
            CountedTarget counted = default;
            counted.Count = first + second;
            counted.Target = WithDistance(
                data[index] > 0 ? forward : backward,
                (long)&second - (long)&first);
            WriteDistance(counted);
        }

        // The address of a field of a view element computed from the offset of
        // the field in a local structure
        public static unsafe void GlobalFieldAddressKernel(
            Index1D index,
            ArrayView1D<IntPair, Stride1D.Dense> data)
        {
            IntPair pair = default;
            long offset = (byte*)&pair.B - (byte*)&pair;
            long address = (long)((byte*)Unsafe.AsPointer(ref data[index]) + offset);
            *(int*)address = pair.A + 1;
        }

        // The byte address of a view element moved by the distance of two local
        // addresses computed as an integer
        public static unsafe void GlobalBytesPlusDistanceKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int first = 0;
            int second = 0;
            long distance = ((long)&second - (long)&first) *
                (data[index] == 12345 ? 1 : 0);
            byte* element = (byte*)Unsafe.AsPointer(ref data[index]);
            *(int*)(element + distance) = 3;
            data[index] += first + second;
        }

        // A pointer loaded from memory, of unknown origin, compared with the
        // address of a local
        public static unsafe void LoadedPointerCompareKernel(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data)
        {
            int value = (int)data[index];
            int* loaded = *(int**)Unsafe.AsPointer(ref data[index]);
            if (loaded == &value) // LoadedPointerCompare
                data[index] = 0;
        }

        // An integer holding the address of a local converted back to a
        // pointer that is only compared with the address of another local
        public static unsafe void LocalAddressOnlyCompareKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int value = data[index];
            int other = 0;
            int* pointer = (int*)(long)&value;
            if (pointer == &other)
                data[index] = 0;
        }

        // The address of a local compared with the address of a view element
        public static unsafe void MixedSpaceCompareKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int value = data[index];
            int* element = (int*)Unsafe.AsPointer(ref data[index]);
            if (&value == element) // MixedSpaceCompare
                data[index] = 0;
        }

        // 40 KB for the largest group of 1024 threads, which is too much for
        // Metal, but not for Cuda and ROCm
        public static void SharedPerThread40KBKernel(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data)
        {
            var shared = Group.GetSharedMemoryPerThread<long>(5); // PerThread40KB
            shared[Group.Index * 5] = index;
            Group.Barrier();
            data[index] = shared[Group.Index * 5];
        }

        // 64 KB for the largest group of 1024 threads, which is too much for
        // Metal and Cuda, but not for ROCm
        public static void SharedPerThread64KBKernel(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data)
        {
            var shared = Group.GetSharedMemoryPerThread<long>(8); // PerThread64KB
            shared[Group.Index * 8] = index;
            Group.Barrier();
            data[index] = shared[Group.Index * 8];
        }

        // 128 KB for the largest group, which is too much for every GPU
        public static void SharedPerThread128KBKernel(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data)
        {
            var shared = Group.GetSharedMemoryPerThread<long>(16); // PerThread128KB
            shared[Group.Index * 16] = index;
            Group.Barrier();
            data[index] = shared[Group.Index * 16];
        }

        // 32 KB for the largest group, which fits every GPU
        public static void SharedPerThread32KBKernel(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data)
        {
            var shared = Group.GetSharedMemoryPerThread<long>(4);
            shared[Group.Index * 4] = index;
            Group.Barrier();
            data[index] = shared[Group.Index * 4];
        }

        // Two allocations of 32 KB each for the largest group: each one fits Cuda,
        // but not the 48 KB of the kernel in total
        public static void SharedTwoPerThreadKernel(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data)
        {
            var first = Group.GetSharedMemoryPerThread<long>(4);
            var second = Group.GetSharedMemoryPerThread<long>(4); // TotalTwoPerThread
            first[Group.Index * 4] = index;
            second[Group.Index * 4] = index + 1;
            Group.Barrier();
            data[index] = first[Group.Index * 4] + second[Group.Index * 4];
        }

        // 24 KB per thread for the largest group and a fixed array of 32 KB: each
        // fits Cuda, but not the 48 KB in total
        public static void SharedPerThreadAndFixedKernel(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data)
        {
            var perThread = Group.GetSharedMemoryPerThread<long>(3);
            var fixedSize = Group.GetSharedMemory<long>(4096); // TotalFixed
            perThread[Group.Index * 3] = index;
            fixedSize[Group.Index] = index;
            Group.Barrier();
            data[index] = perThread[Group.Index * 3] + fixedSize[Group.Index];
        }

        // 2 KB per warp, which is 64 KB for the 32 warps of the largest group on
        // Metal and too much for its 32 KB
        public static unsafe void SharedPerWarpKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var shared = Group.GetSharedMemoryPerWarp<Chunk2K>(); // PerWarp64KB
            shared[Warp.Index].Data[0] = index;
            Group.Barrier();
            data[index] = shared[Warp.Index].Data[0];
        }

        // More than int.MaxValue elements for the largest group
        public static void SharedPerThreadOverflowKernel(
            Index1D index,
            ArrayView1D<byte, Stride1D.Dense> data)
        {
            var shared = Group.GetSharedMemoryPerThread<byte>(3_000_000); // Overflow
            shared[Group.Index] = (byte)(int)index;
            Group.Barrier();
            data[index] = shared[Group.Index];
        }

        public static void DelegateMemberKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Func<int, int> f = x => x + 1;
            data[index] = f.Equals(null) ? 1 : 0; // DelegateMember
        }

        private struct Pair
        {
            public int First;
            public int Second;
        }

        private static unsafe int* AddressOfLocal(int value)
        {
            int local = value;
            return &local; // ReturnedLocalAddress
        }

        private static unsafe int* AddressOfField(int value)
        {
            var pair = new Pair { First = value, Second = value + 1 };
            return &pair.Second; // ReturnedFieldAddress
        }

        private static unsafe byte* CastAddressOfLocal(int value)
        {
            int local = value;
            return (byte*)&local; // ReturnedCastAddress
        }

        private static unsafe ref int ReferenceToLocal(int value)
        {
            int local = value;
            return ref *&local; // ReturnedReferenceToLocal
        }

        private static unsafe int* AddressOfParameter(int value)
        {
            return &value; // ReturnedParameterAddress
        }

        private static unsafe int* AddressOfSelectedLocal(int value, bool flag)
        {
            int first = value;
            int second = value + 1;
            return flag ? &first : &second; // ReturnedSelectedAddress
        }

        private static unsafe int* AddressOfLoopLocal(int value)
        {
            int first = value;
            int second = value + 1;
            int* result = &first;
            for (int i = 0; i < value; ++i)
            {
                if (i == 3)
                    result = &second;
            }
            // The closing brace shares the line of the return, which release IL has
            // no sequence point for: the error is located there in both builds
            return result; } // ReturnedLoopAddress

        private static readonly Pair s_pair = new Pair { First = 5, Second = 6 };

        private static ref readonly Pair AddressOfStaticField() =>
            ref s_pair; // ReturnedStaticFieldAddress

        public static unsafe void ReturnedLocalAddressKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = *AddressOfLocal(data[index]);
        }

        public static unsafe void ReturnedFieldAddressKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = *AddressOfField(data[index]);
        }

        public static unsafe void ReturnedCastAddressKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = *CastAddressOfLocal(data[index]);
        }

        public static void ReturnedReferenceToLocalKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = ReferenceToLocal(data[index]);
        }

        public static unsafe void ReturnedSelectedAddressKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = *AddressOfSelectedLocal(data[index], index == 0);
        }

        public static unsafe void ReturnedLoopAddressKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = *AddressOfLoopLocal(data[index]);
        }

        public static void ReturnedStaticFieldAddressKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = AddressOfStaticField().First;
        }

        public static unsafe void ReturnedParameterAddressKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = *AddressOfParameter(data[index]);
        }

        private static int ExchangeInsteadOfCompareExchange(
            ref int target,
            int compare,
            int value) =>
            Atomic.Exchange(ref target, value);

        // The compare-exchange operations of Atomic.MakeAtomic below were consumed
        // and ignored: the atomic used its own compare-and-swap instead
        public static void MakeAtomicOtherMethodKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Atomic.MakeAtomic( // MakeAtomicOtherMethod
                ref data[0],
                2,
                (current, value) => current + value,
                ExchangeInsteadOfCompareExchange);
        }

        public static void MakeAtomicSwappedArgumentsKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Atomic.MakeAtomic( // MakeAtomicSwappedArguments
                ref data[0],
                2,
                (current, value) => current + value,
                (ref int target, int compare, int value) =>
                    Atomic.CompareExchange(ref target, value, compare));
        }

        public static void MakeAtomicSideEffectKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Atomic.MakeAtomic( // MakeAtomicSideEffect
                ref data[0],
                2,
                (current, value) => current + value,
                (ref int target, int compare, int value) =>
                {
                    Atomic.Add(ref target, 0);
                    return Atomic.CompareExchange(ref target, compare, value);
                });
        }

        public static void MakeAtomicCapturingCompareExchangeKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data,
            int k)
        {
            if (index >= 0)
            {
                int limit = int.MaxValue;
                Atomic.MakeAtomic( // MakeAtomicCapturingCompareExchange
                    ref data[0],
                    2,
                    (current, value) => current + value * k,
                    (ref int target, int compare, int value) =>
                        value <= limit
                            ? Atomic.CompareExchange(ref target, compare, value)
                            : compare);
            }
        }
    }

    /// <summary>
    /// Compiles the given kernel, which must be rejected with a diagnostic.
    /// </summary>
    private static KernelCompilationException Compile(string kernelName) =>
        Compile(kernelName, BackendType.CPU, new CompilationProperties());

    /// <summary>
    /// Compiles the given kernel for the given backend and optimization level, which
    /// must be rejected with a diagnostic.
    /// </summary>
    private static KernelCompilationException Compile(
        string kernelName,
        BackendType backend,
        CompilationProperties properties)
    {
        using var helper = new CompilationHelper(backend);
        var kernel = typeof(Kernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException(
                $"Kernel method '{kernelName}' not found.");
        return Assert.Throws<KernelCompilationException>(() =>
            helper.GetNormalizedIR(
                kernel,
                IRDumpPoint.AfterBackendTransforms,
                properties,
                backend));
    }

    /// <summary>
    /// Generates code for the given kernel on the given backend, which must
    /// reject it with a diagnostic.
    /// </summary>
    private static KernelCompilationException Generate(
        string kernelName,
        BackendType backend,
        OptimizationLevel level = OptimizationLevel.O1)
    {
        using var helper = new CompilationHelper(backend);
        return Assert.Throws<KernelCompilationException>(() =>
            helper.GenerateBackendCode(
                GetKernel(kernelName),
                backend,
                new CompilationProperties(OptimizationLevel: level)));
    }

    /// <summary>
    /// Returns the given kernel of <see cref="Kernels"/>.
    /// </summary>
    private static MethodInfo GetKernel(string kernelName) =>
        typeof(Kernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)
        ?? throw new InvalidOperationException(
            $"Kernel method '{kernelName}' not found.");

    /// <summary>
    /// Asserts that the given diagnostic has the given identifier and message
    /// and points at the line of this file marked with the given comment.
    /// </summary>
    private static void AssertDiagnostic(
        KernelCompilationException exception,
        string id,
        string message,
        string marker,
        [CallerFilePath] string sourcePath = "")
    {
        Assert.Equal(id, exception.Id);
        Assert.Contains(message, exception.Message, StringComparison.Ordinal);

        var location = Assert.IsAssignableFrom<FileLocation>(exception.Location);
        Assert.Equal(
            Path.GetFileName(sourcePath),
            Path.GetFileName(location.FileName));
        var lines = File.ReadAllLines(sourcePath);
        int line = Array.FindIndex(
            lines,
            l => l.EndsWith("// " + marker, StringComparison.Ordinal)) + 1;
        Assert.True(line > 0, $"Marker '{marker}' not found");
        Assert.Equal(line, location.StartLine);
    }

    /// <summary>
    /// Builds the given kernel class <c>K</c>, whose method <c>Kern</c> is
    /// launched on four elements, through the analysis and kernel compilation
    /// of ilgpuc builds, and asserts that the build fails with the given error
    /// at the line marked with <c>// error</c>.
    /// </summary>
    /// <returns>The diagnostic of the build.</returns>
    private static async Task<string> AssertBuildErrorAsync(
        string kernelClass,
        string id,
        string message,
        RoslynOptimizationLevel optimizationLevel = RoslynOptimizationLevel.Release,
        MetadataReference[]? additionalReferences = null,
        BackendType backend = BackendType.CPU,
        OptimizationLevel kernelOptimization = OptimizationLevel.O1)
    {
        var (source, compilation, analysis) = AnalyzeBuild(
            kernelClass,
            optimizationLevel,
            additionalReferences);
        var exception = await Assert.ThrowsAsync<KernelDiagnosticException>(() =>
            MainKernelProvider.CreateAsync(
                compilation,
                analysis,
                [CompilationHelper.CreateBackend(backend)],
                new KernelCompiler(new CompilationProperties(
                    OptimizationLevel: kernelOptimization))));
        int line = Array.FindIndex(
            source.Split('\n'),
            l => l.TrimEnd().EndsWith("// error", StringComparison.Ordinal)) + 1;
        Assert.True(line > 0, "Marker '// error' not found");
        var diagnostic = exception.Diagnostic.ToString();
        Assert.StartsWith($"source0.cs({line},", diagnostic, StringComparison.Ordinal);
        Assert.Contains($"): error {id}: ", diagnostic, StringComparison.Ordinal);
        Assert.Contains(message, diagnostic, StringComparison.Ordinal);
        return diagnostic;
    }

    /// <summary>
    /// Builds the given kernel class <c>K</c> like
    /// <see cref="AssertBuildErrorAsync"/> and asserts that the build succeeds.
    /// </summary>
    private static async Task AssertBuildSucceedsAsync(
        string kernelClass,
        RoslynOptimizationLevel optimizationLevel)
    {
        var (_, compilation, analysis) = AnalyzeBuild(kernelClass, optimizationLevel);
        await MainKernelProvider.CreateAsync(
            compilation,
            analysis,
            [CompilationHelper.CreateBackend(BackendType.CPU)],
            new KernelCompiler());
    }

    /// <summary>
    /// Creates and analyzes the program launching <c>K.Kern</c> on four
    /// elements.
    /// </summary>
    private static (
        string Source,
        CSharpCompilation Compilation,
        AnalysisResult Analysis) AnalyzeBuild(
        string kernelClass,
        RoslynOptimizationLevel optimizationLevel,
        MetadataReference[]? additionalReferences = null)
    {
        var source = $$"""
            using System;
            using ILGPU;
            using ILGPU.Runtime;

            {{kernelClass}}

            static class Program
            {
                static void Main()
                {
                    using var context = Context.Create(b => b.Default());
                    using var accelerator = context.GetPreferredDevice(preferCPU: true)
                        .CreateAccelerator(context);
                    var stream = accelerator.DefaultStream;
                    using var buffer = stream.Allocate1D<int>(4);
                    var view = buffer.View;
                    stream.Launch((Index1D)4, index => K.Kern(index, view));
                    stream.Synchronize();
                }
            }
            """;
        var compilation = RoslynCompiler.CreateCompilation(
            [source],
            "KernelDiagnosticTest",
            additionalReferences: additionalReferences,
            optimizationLevel: optimizationLevel);
        var analysis = CompilationRewriter.Analyze(compilation);
        Assert.Empty(analysis.Diagnostics);
        return (source, compilation, analysis);
    }

    /// <summary>
    /// Kernels bound to the delegate targets of a launching method are not
    /// instantiations found through generic code: a target that throws fails
    /// the build instead of skipping its kernel, which the dispatch stub of the
    /// launch would still refer to.
    /// </summary>
    [Fact]
    public async Task ThrowingDelegateTarget_FailsBuild()
    {
        var compilation = RoslynCompiler.CreateCompilation(
            ["""
            using System;
            using ILGPU;
            using ILGPU.Runtime;

            static class Host
            {
                internal static void UnaryOp(
                    AcceleratorStream stream, ArrayView<int> view, Func<int, int> op)
                {
                    stream.Launch(view.IntExtent, index => view[index] = op(view[index]));
                }
            }

            static class Program
            {
                static void Main()
                {
                    using var context = Context.Create(b => b.Default());
                    using var accelerator = context.GetPreferredDevice(preferCPU: true)
                        .CreateAccelerator(context);
                    var stream = accelerator.DefaultStream;
                    using var buffer = stream.Allocate1D<int>(4);
                    var view = buffer.View;
                    Host.UnaryOp(stream, view, v => -v);
                    Host.UnaryOp(stream, view, v => throw new ArgumentException());
                }
            }
            """],
            "KernelDiagnosticTest");
        var analysis = CompilationRewriter.Analyze(compilation);
        Assert.Empty(analysis.Diagnostics);
        Assert.Equal(2, Assert.Single(analysis.DelegateDispatchStubs).Bindings.Length);

        var exception = await Assert.ThrowsAsync<KernelDiagnosticException>(() =>
            MainKernelProvider.CreateAsync(
                compilation,
                analysis,
                [CompilationHelper.CreateBackend(BackendType.CPU)],
                new KernelCompiler()));
        Assert.True(ILGPUC.Frontend.ReachableThrowException.IsCausedBy(exception));
        Assert.Contains(
            "ArgumentException",
            exception.Diagnostic.Message,
            StringComparison.Ordinal);
    }

    #endregion

    #region Inline PTX on Other Backends (ILGPU1200)

    /// <summary>
    /// Inline PTX was dropped silently from the generated code of every backend.
    /// Backends other than Cuda cannot run it, so they reject it at the call.
    /// </summary>
    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.ROCm)]
    public Task InlinePTX_FailsBuildOnOtherBackends(BackendType backend) =>
        AssertBuildErrorAsync(
            """
            using ILGPU.Runtime.Cuda;

            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    int value = data[i];
                    CudaAsm.Emit("add.s32 %0, %1, %1;", out value, value); // error
                    data[i] = value;
                }
            }
            """,
            "ILGPU1200",
            "Inline PTX assembly 'add.s32 %0, %1, %1;' is only supported by the " +
            "Cuda backend; check CudaAsm.IsSupported before calling CudaAsm.Emit or " +
            "CudaAsm.EmitRef",
            backend: backend);

    /// <summary>
    /// The error names the special registers of the PTX code as written.
    /// </summary>
    [Fact]
    public Task InlinePTXSpecialRegister_FailsBuildOnCPU() =>
        AssertBuildErrorAsync(
            """
            using ILGPU.Runtime.Cuda;

            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    CudaAsm.Emit("mov.u32 %0, %%laneid;", out int lane); // error
                    data[i] = lane;
                }
            }
            """,
            "ILGPU1200",
            "Inline PTX assembly 'mov.u32 %0, %%laneid;' is only supported by the " +
            "Cuda backend");

    /// <summary>
    /// Outputs that fit no PTX register, such as native integers, are rejected
    /// on Cuda with their C# type instead of their IR type.
    /// </summary>
    [Fact]
    public Task InlinePTXNativeIntegerOutput_FailsBuildOnCuda() =>
        AssertBuildErrorAsync(
            """
            using ILGPU.Runtime.Cuda;

            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    CudaAsm.Emit("mov.u64 %0, 0;", out nint p); // error
                    data[i] = (int)p;
                }
            }
            """,
            "ILGPU1200",
            "Not supported inline PTX format argument type 'nint' in " +
            "'mov.u64 %0, 0;'",
            backend: BackendType.Cuda);

    #endregion

    #region Unresolved Delegates (ILGPU1202)

    // r1_returned: computed 303 304 305 306 instead of 300 302 304 306 on CPU
    // and Metal, as the returned delegate was bound to the other lambda
    [Fact]
    public Task ReturnedDelegateWithOtherLambda_FailsBuild() =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                static int Apply(Func<int, int> g, int x) => g(x);
                static Func<int, int> Make() => x => x * 2;
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    int a = Apply(x => x + 3, 0);
                    var f = Make();
                    data[i] = f(data[i]) + 100 * a; // error
                }
            }
            """,
            "ILGPU1202",
            "Cannot statically resolve the delegate invoked in method 'Kern': " +
            "it is returned from method 'Make'.");

    [Fact]
    public void ReturnedDelegateWithOtherLambda_ReportsUnresolved() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.ReturnedDelegateWithOtherLambdaKernel)),
            "ILGPU1202",
            "Cannot statically resolve the delegate invoked in method " +
            "'ReturnedDelegateWithOtherLambdaKernel': it is returned from " +
            "method 'Make'.",
            "ReturnedDelegateWithOtherLambda");

    #endregion

    #region Address-Taken Delegates (ILGPU1203)

    [Fact]
    public void DelegatePassedByReference_Reports1203() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.DelegatePassedByReferenceKernel)),
            "ILGPU1203",
            "The delegate variable 'g' in method 'DelegatePassedByReferenceKernel' " +
            "is passed by reference or used through a reference.",
            "DelegatePassedByReference");

    [Fact]
    public void AddressTakenDelegateLocal_Reports1203() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.AddressTakenDelegateLocalKernel)),
            "ILGPU1203",
            "The delegate variable 'f' in method 'AddressTakenDelegateLocalKernel'",
            "AddressTakenDelegateLocal");

    [Fact]
    public void AddressTakenDelegateParameter_Reports1203() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.AddressTakenDelegateParameterKernel)),
            "ILGPU1203",
            "The delegate variable 'f' in method 'ApplyReassigned'",
            "AddressTakenDelegateParameter");

    [Fact]
    public void OutDelegate_Reports1203() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.OutDelegateKernel)),
            "ILGPU1203",
            "The delegate variable 'f' in method 'OutDelegateKernel'",
            "OutDelegate");

    // r4_addrtaken: computed 0 10 20 30 instead of 1 2 20 30 on CPU and Metal
    [Fact]
    public Task AddressTakenDelegateLocal_FailsBuild() =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                static void Touch(ref Func<int, int> f) { }
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    Func<int, int> f = x => x + 1;
                    if (data[i] > 1) f = x => x * 10;
                    Touch(ref f); // error
                    data[i] = f(data[i]);
                }
            }
            """,
            "ILGPU1203",
            "The delegate variable 'f' in method 'Kern' is passed by reference " +
            "or used through a reference.");

    // f8_paramreassign: computed 0 10 20 30 instead of 1 2 20 30 on CPU and Metal
    [Fact]
    public Task AddressTakenDelegateParameter_FailsBuild() =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                static void Touch(ref Func<int, int> f) { }
                static int Apply(Func<int, int> f, int x)
                {
                    if (x > 1) f = y => y * 10;
                    Touch(ref f); // error
                    return f(x);
                }
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d) =>
                    d[i] = Apply(x => x + 1, d[i]);
            }
            """,
            "ILGPU1203",
            "The delegate variable 'f' in method 'Apply'");

    #endregion

    #region Delegate Identity (ILGPU1201)

    [Fact]
    public void NullConditionalInvoke_Reports1201() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.NullConditionalInvokeKernel)),
            "ILGPU1201",
            "Kernel code cannot compare delegates or test them for null " +
            "('null check' in method 'NullConditionalInvokeKernel').",
            "NullConditionalInvoke");

    [Fact]
    public void NullCheckInHelper_Reports1201() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.NullCheckInHelperKernel)),
            "ILGPU1201",
            "('null check' in method 'ApplyChecked')",
            "NullCheckInHelper");

    [Fact]
    public void DelegateEquality_Reports1201() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.DelegateEqualityKernel)),
            "ILGPU1201",
            "('==' in method 'DelegateEqualityKernel')",
            "DelegateEquality");

    [Fact]
    public void DelegateCombine_Reports1201() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.DelegateCombineKernel)),
            "ILGPU1201",
            "Kernel code cannot use the delegate operation 'Combine' in method " +
            "'DelegateCombineKernel'.",
            "DelegateCombine");

    // The object array of the arguments is rejected before the call
    [Fact]
    public void DynamicInvoke_ReportsUnsupportedConstruct()
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        var kernel = typeof(Kernels).GetMethod(
            nameof(Kernels.DynamicInvokeKernel),
            BindingFlags.Public | BindingFlags.Static)!;
        var exception = Assert.Throws<KernelCompilationException>(() =>
            helper.GetNormalizedIR(kernel, IRDumpPoint.AfterBackendTransforms));
        Assert.True(KernelCompilationErrors.TryCreateDiagnostic(
            exception,
            LaunchSite,
            out var diagnostic));
        Assert.Equal("ILGPU1200", diagnostic!.Id);
        Assert.Contains("'System.Object'", diagnostic.Message);
    }

    [Fact]
    public void CastToDelegate_Reports1201() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.CastToDelegateKernel)),
            "ILGPU1201",
            "'cast to Func<Int32, Int32>' in method 'CastToDelegateKernel'",
            "CastToDelegate");

    [Fact]
    public void DelegateMember_Reports1201() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.DelegateMemberKernel)),
            "ILGPU1201",
            "('Equals' in method 'DelegateMemberKernel')",
            "DelegateMember");

    // p12_nullcond: computed -1 -1 -1 -1 instead of 1 2 3 4 on CPU and Metal
    [Fact]
    public Task NullConditionalInvoke_FailsBuild() =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                {
                    Func<int, int> f = x => x + 1;
                    d[i] = f?.Invoke(d[i]) ?? -1; // error
                }
            }
            """,
            "ILGPU1201",
            "Kernel code cannot compare delegates or test them for null " +
            "('null check' in method 'Kern').");

    // p12b_nullcheck: computed -1 -1 -1 -1 instead of 1 2 3 4 on Metal and
    // failed to compile the generated C# code on CPU
    [Fact]
    public Task NullCheckInHelper_FailsBuild() =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                static int Apply(Func<int, int>? f, int x) =>
                    f != null ? f(x) : -1; // error
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                {
                    d[i] = Apply(x => x + 1, d[i]);
                }
            }
            """,
            "ILGPU1201",
            "Kernel code cannot compare delegates or test them for null " +
            "('null check' in method 'Apply').");

    // p12c_nullcap: failed to load the kernel at runtime on Metal
    [Fact]
    public Task NullCheckOfCapturingLambda_FailsBuild() =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                static void Inner(Index1D i, ArrayView1D<int, Stride1D.Dense> d, int k)
                {
                    Func<int, int> f = x => x + k;
                    d[i] = f == null ? -1 : f(d[i]); // error
                }
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d) =>
                    Inner(i, d, 10);
            }
            """,
            "ILGPU1201",
            "('null check' in method 'Inner')");

    // p13_equality: failed to load the kernel at runtime on Metal
    [Fact]
    public Task DelegateEquality_FailsBuild() =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                {
                    Func<int, int> f = x => x + 1;
                    Func<int, int> g = x => x * 2;
                    d[i] = f == g ? 100 : 7; // error
                }
            }
            """,
            "ILGPU1201",
            "('==' in method 'Kern')");

    #endregion

    #region Group and Local Memory Captures (ILGPU1204)

    [Fact]
    public void ClosureCapturesSharedMemory_Reports1204() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.ClosureCapturesSharedMemoryKernel)),
            "ILGPU1204",
            "A lambda or local function in method " +
            "'ClosureCapturesSharedMemoryKernel' captures 'shared', which points " +
            "to shared or local memory.",
            "ClosureCapturesSharedMemory");

    [Fact]
    public void ClosureCapturesSharedMemoryParameter_Reports1204() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.ClosureCapturesSharedMemoryParameterKernel)),
            "ILGPU1204",
            "in method 'ReadThroughClosure' captures 'view'",
            "ClosureCapturesSharedMemoryParameter");

    /// <summary>
    /// The copy of a captured parameter into the closure on entry of a method has
    /// no line of its own. It was reported at the opening brace of the method in
    /// debug builds and at its first statement in release builds, which have no
    /// sequence point for the opening brace.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task ClosureCapturesSharedMemoryParameter_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                static int ReadThroughClosure(ArrayView<int> view, int j)
                {
                    Func<int, int> read = k => view[k]; // error
                    return read(j);
                }

                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    var shared = Group.GetSharedMemory<int>(4);
                    shared[Group.Index] = Group.Index * 3;
                    Group.Barrier();
                    data[i] = ReadThroughClosure(shared, 3 - Group.Index);
                }
            }
            """,
            "ILGPU1204",
            "in method 'ReadThroughClosure' captures 'view'",
            optimizationLevel);

    /// <summary>
    /// The closure that a block allocates for the variable it declares is hidden
    /// code inside the method, which keeps the location of the statement before it:
    /// the error is located at the same line in debug and release IL.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task ClosureInBlockCapturesSharedMemory_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                static int ReadThroughClosure(ArrayView<int> view, int j)
                {
                    int sum = j;
                    for (int n = 0; n < 2; ++n)
                    {
                        var inner = view; // error
                        Func<int, int> read = k => inner[k] + n;
                        sum += read(j);
                    }
                    return sum;
                }

                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    var shared = Group.GetSharedMemory<int>(4);
                    shared[Group.Index] = Group.Index * 3;
                    Group.Barrier();
                    data[i] = ReadThroughClosure(shared, 3 - Group.Index);
                }
            }
            """,
            "ILGPU1204",
            "in method 'ReadThroughClosure' captures",
            optimizationLevel);

    [Fact]
    public void LocalFunctionCapturesLocalMemory_Reports1204() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.LocalFunctionCapturesLocalMemoryKernel)),
            "ILGPU1204",
            "in method 'LocalFunctionCapturesLocalMemoryKernel' captures 'local'",
            "LocalMemoryCapture");

    // k26_capshared: crashed with an access violation on CPU and failed to load
    // the kernel on Metal
    [Fact]
    public Task ClosureCapturesSharedMemory_FailsBuild() =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                {
                    var sh = Group.GetSharedMemory<int>(4); // error
                    sh[Group.Index] = Group.Index * 3;
                    Group.Barrier();
                    Func<int, int> rd = j => sh[j];
                    d[i] = rd(3 - Group.Index);
                }
            }
            """,
            "ILGPU1204",
            "A lambda or local function in method 'Kern' captures 'sh', which " +
            "points to shared or local memory.");

    #endregion

    #region Exception Handling (ILGPU1200)

    private const string ExceptionHandlingMessage =
        "Exception handling is not supported in kernels: 'K.Kern' contains a " +
        "try block that you wrote, or one that C# creates for using statements, " +
        "foreach loops over disposable enumerators and fixed statements left by " +
        "a jump";

    private const string ThrowMessage =
        "Exceptions are not supported in kernels: 'K.Kern' throws " +
        "'InvalidOperationException'";

    /// <summary>
    /// A try block is reported at its first statement: C# has no sequence
    /// point for the try keyword.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task TryCatchFinally_FailsBuild(RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    try
                    {
                        data[i] = data[i] + 1; // error
                    }
                    catch (InvalidOperationException)
                    {
                        data[i] = -1;
                    }
                    finally
                    {
                        data[i] = data[i] * 2;
                    }
                }
            }
            """,
            "ILGPU1200",
            ExceptionHandlingMessage,
            optimizationLevel);

    /// <summary>
    /// The variable of a catch clause has an unsupported class type, which
    /// was reported instead of the exception handling.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task CatchExceptionVariable_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    try
                    {
                        data[i] = data[i] + 1; // error
                    }
                    catch (Exception e)
                    {
                        data[i] = e.HResult;
                    }
                }
            }
            """,
            "ILGPU1200",
            ExceptionHandlingMessage,
            optimizationLevel);

    /// <summary>
    /// The filter of a catch clause ends in an endfilter instruction, which
    /// the disassembler rejected: the kernel was left without a body and the
    /// build failed with an InvalidOperationException without a location.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task ExceptionFilter_FailsBuild(RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    try
                    {
                        data[i] = data[i] + 1; // error
                    }
                    catch (Exception) when (data[i] > 0)
                    {
                        data[i] = -1;
                    }
                }
            }
            """,
            "ILGPU1200",
            ExceptionHandlingMessage,
            optimizationLevel);

    /// <summary>
    /// The variable of a catch clause with a filter is first used in the
    /// filter.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task CatchExceptionVariableWithFilter_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    try
                    {
                        data[i] = data[i] + 1; // error
                    }
                    catch (Exception e) when (e.HResult > 0)
                    {
                        data[i] = -1;
                    }
                }
            }
            """,
            "ILGPU1200",
            ExceptionHandlingMessage,
            optimizationLevel);

    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task UsingDisposableStruct_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            struct Doubler : IDisposable
            {
                public ArrayView1D<int, Stride1D.Dense> Data;
                public int Index;
                public void Dispose() => Data[Index] = Data[Index] * 2;
            }

            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    using (new Doubler { Data = data, Index = i }) // error
                    {
                        data[i] = data[i] + 1;
                    }
                }
            }
            """,
            "ILGPU1200",
            ExceptionHandlingMessage,
            optimizationLevel);

    /// <summary>
    /// The try block of a using declaration spans the rest of the method: it
    /// was reported at the closing brace of the method.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task UsingDeclaration_FailsBuild(RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            struct Doubler : IDisposable
            {
                public ArrayView1D<int, Stride1D.Dense> Data;
                public int Index;
                public void Dispose() => Data[Index] = Data[Index] * 2;
            }

            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    using var doubler = new Doubler { Data = data, Index = i }; // error
                    data[i] = data[i] + 1;
                }
            }
            """,
            "ILGPU1200",
            ExceptionHandlingMessage,
            optimizationLevel);

    /// <summary>
    /// A try block that ends in a throw is directly followed by its handler,
    /// which the frontend entered as if the throw fell through to it: with the
    /// exception missing from the stack, which failed the "Invalid stack
    /// counter" assertion. The throw is the error.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task ThrowAtEndOfTry_FailsBuild(RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    try
                    {
                        throw new InvalidOperationException(); // error
                    }
                    catch (InvalidOperationException)
                    {
                        data[i] = 2;
                    }
                }
            }
            """,
            "ILGPU1200",
            ThrowMessage,
            optimizationLevel);

    /// <summary>
    /// A try block that ends in a throw is directly followed by the filter of
    /// its catch clause, which the frontend must not enter either.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task ThrowAtEndOfTryWithFilter_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    try
                    {
                        throw new InvalidOperationException(); // error
                    }
                    catch (InvalidOperationException) when (data[i] > 0)
                    {
                        data[i] = 2;
                    }
                }
            }
            """,
            "ILGPU1200",
            ThrowMessage,
            optimizationLevel);

    /// <summary>
    /// A try block that ends in a throw is directly followed by its finally
    /// handler, whose endfinally was reported instead of the throw.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task ThrowAtEndOfTryWithFinally_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    try
                    {
                        throw new InvalidOperationException(); // error
                    }
                    finally
                    {
                        data[i] = 2;
                    }
                }
            }
            """,
            "ILGPU1200",
            ThrowMessage,
            optimizationLevel);

    /// <summary>
    /// The innermost try block that is left is reported, not the enclosing one.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task NestedTry_FailsBuild(RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    try
                    {
                        data[i] = 3;
                        try
                        {
                            data[i] = data[i] + 1; // error
                        }
                        catch (InvalidOperationException)
                        {
                            data[i] = -1;
                        }
                    }
                    finally
                    {
                        data[i] = data[i] * 2;
                    }
                }
            }
            """,
            "ILGPU1200",
            ExceptionHandlingMessage,
            optimizationLevel);

    /// <summary>
    /// A foreach loop over an enumerator that implements IDisposable disposes
    /// it in a finally handler.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task ForeachDisposableEnumerator_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            struct Counter
            {
                public int Count;
                public Enumerator GetEnumerator() => new Enumerator { Count = Count };

                public struct Enumerator : IDisposable
                {
                    public int Count;
                    public int Current { get; private set; }
                    public bool MoveNext() => ++Current <= Count;
                    public void Dispose() { }
                }
            }

            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    int sum = 0;
                    foreach (int value in new Counter { Count = data[i] }) // error
                        sum += value;
                    data[i] = sum;
                }
            }
            """,
            "ILGPU1200",
            ExceptionHandlingMessage,
            optimizationLevel);

    /// <summary>
    /// A fixed statement left by a jump releases its pinned variable in a
    /// finally handler.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task FixedLeftByJump_FailsBuild(RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static unsafe class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    var values = new int[4];
                    for (int j = 0; j < 4; ++j)
                    {
                        fixed (int* p = &values[0]) // error
                        {
                            if (data[i] > j)
                                break;
                            p[j] = j;
                        }
                    }
                    data[i] = values[1];
                }
            }
            """,
            "ILGPU1200",
            ExceptionHandlingMessage,
            optimizationLevel);

    /// <summary>
    /// A while loop that starts a try block jumps to its condition without a
    /// sequence point: the jump was reported at the statement before the try
    /// block in release builds and at its opening brace in debug builds.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task TryStartingWithWhile_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    data[i] = 7;
                    try
                    {
                        while (data[i] > 0) // error
                            data[i] = data[i] - 1;
                    }
                    catch (InvalidOperationException)
                    {
                        data[i] = -1;
                    }
                }
            }
            """,
            "ILGPU1200",
            ExceptionHandlingMessage,
            optimizationLevel);

    /// <summary>
    /// A finally handler that calls Dispose itself does not belong to a using
    /// statement: it was reported at the statement before the try block.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task DisposeInFinally_FailsBuild(RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            struct Doubler : IDisposable
            {
                public ArrayView1D<int, Stride1D.Dense> Data;
                public int Index;
                public void Dispose() => Data[Index] = Data[Index] * 2;
            }

            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    var doubler = new Doubler { Data = data, Index = i };
                    data[i] = 5;
                    try
                    {
                        data[i] = data[i] + 1; // error
                    }
                    finally
                    {
                        doubler.Dispose();
                    }
                }
            }
            """,
            "ILGPU1200",
            ExceptionHandlingMessage,
            optimizationLevel);

    /// <summary>
    /// A using statement in a finally handler disposes its resource in the
    /// handler: the try block was reported at the statement before it.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task UsingInFinally_FailsBuild(RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            struct Doubler : IDisposable
            {
                public ArrayView1D<int, Stride1D.Dense> Data;
                public int Index;
                public void Dispose() => Data[Index] = Data[Index] * 2;
            }

            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    data[i] = 1;
                    try
                    {
                        data[i] = data[i] + 1; // error
                    }
                    finally
                    {
                        using (new Doubler { Data = data, Index = i })
                            data[i] = 3;
                    }
                }
            }
            """,
            "ILGPU1200",
            ExceptionHandlingMessage,
            optimizationLevel);

    /// <summary>
    /// An exception variable outside of catch clauses in a method with catch
    /// clauses is not the variable of a catch clause: its class type is
    /// reported, as in methods without catch clauses, at the first statement of
    /// the method. It was reported as exception handling. Debug builds reported
    /// it at the opening brace of the method, which release builds have no
    /// sequence point for.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task ExceptionVariableOutsideCatch_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    if (data[i] > 10) // error
                    {
                        var exception = new InvalidOperationException();
                        data[i] = exception.HResult;
                        throw exception;
                    }
                    try
                    {
                        data[i] = data[i] + 1;
                    }
                    catch (InvalidOperationException)
                    {
                        data[i] = -1;
                    }
                }
            }
            """,
            "ILGPU1200",
            "Class type 'System.InvalidOperationException' is not supported",
            optimizationLevel);

    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task TryInHelper_FailsBuild(RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                static int Increment(int x)
                {
                    try
                    {
                        return x + 1;
                    }
                    catch
                    {
                        return 0;
                    }
                }

                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    data[i] = Increment(data[i]); // error
                }
            }
            """,
            "ILGPU1200",
            "Exception handling is not supported in kernels: 'K.Increment' " +
            "contains a try block",
            optimizationLevel);

    /// <summary>
    /// Interop.OffsetOf of a name that is not a field of the type gave the
    /// offset of its first field.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task OffsetOfMissingField_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            struct S
            {
                public int A;
                public long B;
            }

            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    data[i] = Interop.OffsetOf<S>("Missing"); // error
                }
            }
            """,
            "ILGPU1200",
            "Interop.OffsetOf: type 'S' has no field named 'Missing'",
            optimizationLevel);

    #endregion

    #region Lock Statements (ILGPU1200)

    private const string LockMessage =
        "Lock statements are not supported in kernels: 'K.Kern' uses lock through " +
        "'Monitor.Enter'";

    /// <summary>
    /// The variable of the lock object has an unsupported class type, which
    /// was reported instead of the lock.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task LockOnStaticObject_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                static readonly object Gate = new();
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    data[i] = 1;
                    lock (Gate) // error
                    {
                        data[i] = data[i] + 1;
                    }
                }
            }
            """,
            "ILGPU1200",
            LockMessage,
            optimizationLevel);

    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task LockOnCapturedObject_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                static readonly object Gate = new();
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    var gate = Gate;
                    lock (gate) // error
                        data[i] = Read();
                    int Read() => gate is null ? 0 : data[i] + 1;
                }
            }
            """,
            "ILGPU1200",
            LockMessage,
            optimizationLevel);

    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task LockInHelper_FailsBuild(RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                static readonly object Gate = new();
                static int Increment(int x)
                {
                    lock (Gate)
                        return x + 1;
                }

                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    data[i] = Increment(data[i]); // error
                }
            }
            """,
            "ILGPU1200",
            "Lock statements are not supported in kernels: 'K.Increment' uses lock",
            optimizationLevel);

    /// <summary>
    /// A helper with a lock fails like other helpers that cannot be compiled:
    /// only calls that remain after optimization are errors.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task LockInRemovedHelper_Compiles(RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildSucceedsAsync(
            """
            static class K
            {
                static readonly object Gate = new();
                static int Increment(int x)
                {
                    lock (Gate)
                        return x + 1;
                }
                static int Pick(int m, int x) => m == 0 ? x : Increment(x);
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d) =>
                    d[i] = Pick((((int a, int b))(0, i.X)).a, d[i]);
            }
            """,
            optimizationLevel);

    /// <summary>
    /// A static field of a reference type was reported as ILGPU1214 at its load.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task MonitorCalls_FailBuild(RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                static readonly object Gate = new();
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    data[i] = 1;
                    System.Threading.Monitor.Enter(Gate); // error
                    data[i] = data[i] + 1;
                    System.Threading.Monitor.Exit(Gate);
                }
            }
            """,
            "ILGPU1200",
            LockMessage,
            optimizationLevel);

    /// <summary>
    /// A lock statement is rejected also in a branch that no thread takes, as the
    /// calls of the lock are found before the variables of the method are set up.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task LockInUnreachedBranch_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                static readonly object Gate = new();
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    data[i] = 1;
                    if (i.X < 0)
                    {
                        System.Threading.Monitor.Enter(Gate); // error
                        System.Threading.Monitor.Exit(Gate);
                    }
                }
            }
            """,
            "ILGPU1200",
            LockMessage,
            optimizationLevel);

    /// <summary>
    /// A lock statement on a <see cref="System.Threading.Lock"/> calls
    /// EnterScope and disposes the scope it returns. C# has no sequence point
    /// for the lock statement, which is reported at its first statement.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task LockOnLockObject_FailsBuild(RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                static readonly System.Threading.Lock Gate = new();
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    data[i] = 1;
                    lock (Gate)
                    {
                        data[i] = data[i] + 1; // error
                    }
                }
            }
            """,
            "ILGPU1200",
            "Lock statements are not supported in kernels: 'K.Kern' uses lock " +
            "through 'Lock.EnterScope'",
            optimizationLevel);

    #endregion

    #region Delegate Storage and Other Frontend Diagnostics (ILGPU1205-1209, 1214, 1200)

    [Fact]
    public void ClosureCapturesDelegate_Reports1205() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.ClosureCapturesDelegateKernel)),
            "ILGPU1205",
            "Method 'ClosureCapturesDelegateKernel' uses a delegate stored in the " +
            "closure of a lambda or local function capturing 'f'.",
            "ClosureCapturesDelegate");

    [Fact]
    public void StructWithDelegateField_Reports1205() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.StructWithDelegateFieldKernel)),
            "ILGPU1205",
            "uses a delegate stored in the field 'F' of 'Holder'.",
            "StructWithDelegateField");

    [Fact]
    public void TupleWithDelegate_Reports1205() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.TupleWithDelegateKernel)),
            "ILGPU1205",
            "uses a delegate stored in the tuple " +
            "'ValueTuple<Func<Int32, Int32>, Int32>'.",
            "TupleWithDelegate");

    [Fact]
    public void DelegateArray_Reports1205() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.DelegateArrayKernel)),
            "ILGPU1205",
            "uses a delegate stored in an array of 'Func<Int32, Int32>'.",
            "DelegateArray");

    [Fact]
    public void MultiDimDelegateArray_Reports1205() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.MultiDimDelegateArrayKernel)),
            "ILGPU1205",
            "uses a delegate stored in an array of 'Func<Int32, Int32>'.",
            "MultiDimDelegateArray");

    [Fact]
    public void ArrayRank_Reports1200() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.ArrayRankKernel)),
            "ILGPU1200",
            "cannot call 'Array.get_Rank'",
            "ArrayRank");

    [Fact]
    public void ArrayClone_Reports1200() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.ArrayCloneKernel)),
            "ILGPU1200",
            "cannot call 'Array.Clone'",
            "ArrayClone");

    [Fact]
    public void NestedLambda_Reports1205() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.NestedLambdaKernel)),
            "ILGPU1205",
            "Method 'NestedLambdaKernel' creates a lambda inside a lambda or " +
            "local function that captures variables, which is not supported.",
            "NestedLambda");

    /// <summary>
    /// A closure allocated on entry of a method has no line of its own. It was
    /// reported at the opening brace of the method in debug builds and at its
    /// first statement in release builds, which have no sequence point for the
    /// opening brace.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task ClosureCapturesDelegate_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    Func<int, int> f = x => x + 1; // error
                    Func<int, int> g = y => f(y) * 2;
                    data[i] = g(data[i]);
                }
            }
            """,
            "ILGPU1205",
            "Method 'Kern' uses a delegate stored in the closure of a lambda or " +
            "local function capturing 'f'.",
            optimizationLevel);

    /// <summary>
    /// The closure holding the delegate cache of a nested lambda is allocated on
    /// entry of the method, which is located at its first statement in debug
    /// and release builds.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task NestedLambda_FailsBuild(RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    int k = 3; // error
                    Func<int, int> outer = x =>
                    {
                        Func<int, int> inner = y => y * k;
                        return inner(x) + 1;
                    };
                    data[i] = outer(data[i]);
                }
            }
            """,
            "ILGPU1205",
            "Method 'Kern' creates a lambda inside a lambda or local function " +
            "that captures variables, which is not supported.",
            optimizationLevel);

    [Fact]
    public void DelegateStaticField_Reports1206() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.DelegateStaticFieldKernel)),
            "ILGPU1206",
            "Static field 'Kernels.StaticOperation' holds a delegate, which " +
            "kernels cannot load.",
            "DelegateStaticField");

    [Fact]
    public void StructMethodGroup_Reports1207() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.StructMethodGroupKernel)),
            "ILGPU1207",
            "Delegate created from the instance method 'Adder.Add' of a struct " +
            "value is not supported.",
            "StructMethodGroup");

    [Fact]
    public void ClosureInLoop_Reports1208() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.ClosureInLoopKernel)),
            "ILGPU1208",
            "A lambda or local function in method 'ClosureInLoopKernel' allocates " +
            "its closure inside a loop, which is not supported.",
            "ClosureInLoop");

    [Fact]
    public void DelegateRecursion_Reports1209() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.DelegateRecursionKernel)),
            "ILGPU1209",
            "Method 'SumOver' calls itself while passing delegates",
            "DelegateRecursion");

    [Fact]
    public void StaticViewField_Reports1214() =>
        AssertDiagnostic(
            Compile(nameof(Kernels.StaticViewFieldKernel)),
            "ILGPU1214",
            "Static field 'Kernels.StaticView' of type 'ArrayView<int>' holds a " +
            "view or a pointer, which kernels cannot load",
            "StaticViewField");

    // A static readonly view compiled to a load from a null pointer
    [Fact]
    public Task StaticViewField_FailsBuild() =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                static readonly ArrayView1D<int, Stride1D.Dense> Table;
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d) =>
                    d[i] = Table[i]; // error
            }
            """,
            "ILGPU1214",
            "Static field 'K.Table' of type 'ArrayView1D<int, Dense>' holds a " +
            "view or a pointer, which kernels cannot load");

    // An internal compiler error while inlining the array in the structure
    [Fact]
    public Task StaticArrayHolder_FailsBuild() =>
        AssertBuildErrorAsync(
            """
            struct H { public int V; public int[] A; }
            static class K
            {
                static readonly H Holder = new() { V = 1, A = [1, 2] };
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d) =>
                    d[i] = Holder.V; // error
            }
            """,
            "ILGPU1214",
            "Static field 'K.Holder' of type 'H' contains the field 'H.A' of type " +
            "'int[]', which holds a reference that kernels cannot load, even if it " +
            "is null");

    // An unnamed error that the class type String is not supported
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task StaticString_FailsBuild(RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                static readonly string Name = "abc";
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d) =>
                    d[i] = Name.Length; // error
            }
            """,
            "ILGPU1214",
            "Static field 'K.Name' has the reference type 'string', which " +
            "kernels cannot load, even if the field is null",
            optimizationLevel);

    // A call to a getter that could not be compiled, since the class type C
    // is not supported. The error points at the call, as the location of the
    // generated getter is the declaration of the property.
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task StaticClassProperty_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            sealed class C { public int V = 2; }
            static class K
            {
                static C Box { get; } = new();
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d) =>
                    d[i] = Box.V; // error
            }
            """,
            "ILGPU1214",
            "Static field 'K.Box' has the reference type 'C', which kernels " +
            "cannot load, even if the field is null",
            optimizationLevel);

    // Failed with ILGPU1214 although optimization removes the calls to Fail and
    // Bad, as it removes calls to helpers failing with other errors. Only the IR
    // optimizer folds the tuple elements, not the constant evaluator of the
    // frontend, so the helpers are generated.
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task StaticStringInRemovedHelper_Compiles(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildSucceedsAsync(
            """
            sealed class C { public int V = 2; }
            static class K
            {
                static readonly string Name = "abc";
                static readonly C Box = new();
                static int Fail() => throw new InvalidOperationException(Name);
                static int CheckedArg(int m) => m >= 0 ? m : Fail();
                static int Bad() => Name.Length + Box.V;
                static int Pick(int m) => m == 0 ? 1 : Bad();
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d) =>
                    d[i] = CheckedArg((((int a, int b))(5, i.X)).a) +
                        Pick((((int a, int b))(0, i.X)).a);
            }
            """,
            optimizationLevel);

    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task StaticStringInSurvivingHelper_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                static readonly string Name = "abc";
                static int Bad() => Name.Length; // error
                static int Pick(int m) => m == 0 ? 1 : Bad();
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d) =>
                    d[i] = Pick(i);
            }
            """,
            "ILGPU1214",
            "Static field 'K.Name' has the reference type 'string', which " +
            "kernels cannot load, even if the field is null",
            optimizationLevel);

    [Fact]
    public void Expression_ReportsUnsupportedConstruct()
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        var kernel = typeof(Kernels).GetMethod(
            nameof(Kernels.ExpressionKernel),
            BindingFlags.Public | BindingFlags.Static)!;
        var exception = Assert.ThrowsAny<Exception>(() =>
            helper.GetNormalizedIR(kernel, IRDumpPoint.AfterBackendTransforms));
        Assert.True(KernelCompilationErrors.TryCreateDiagnostic(
            exception,
            LaunchSite,
            out var diagnostic));
        Assert.Equal("ILGPU1200", diagnostic!.Id);
        Assert.Contains("Expression`1", diagnostic.Message);
    }

    /// <summary>
    /// A local of a structure containing itself through a field of a class
    /// type, whose type information overflowed the stack of the compiler.
    /// </summary>
    [Fact]
    public Task RecursiveLocalType_FailsBuild() =>
        AssertBuildErrorAsync(
            """
            struct S
            {
                public int Value;
                public L? Link;
            }

            sealed class L
            {
                public S Node;
            }

            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    var node = new S { Value = i }; // error
                    data[i] = node.Value;
                }
            }
            """,
            "ILGPU1200",
            "Kernel code uses an unsupported construct: Recursive type 'S' is " +
            "not supported in GPU kernels: it refers to itself through " +
            "'S.Link.Node'.");

    #endregion

    #region Returned Local Addresses (ILGPU1200)

    /// <summary>
    /// A helper that returns the address of one of its locals, of a field of a local
    /// structure or of a parameter it receives by value, or a pointer or reference
    /// derived from it, is rejected at the returned address on every backend and at
    /// every optimization level, before inlining moves the local into its caller.
    /// </summary>
    [Theory]
    [InlineData(
        nameof(Kernels.ReturnedLocalAddressKernel),
        "AddressOfLocal",
        "ReturnedLocalAddress")]
    [InlineData(
        nameof(Kernels.ReturnedFieldAddressKernel),
        "AddressOfField",
        "ReturnedFieldAddress")]
    [InlineData(
        nameof(Kernels.ReturnedCastAddressKernel),
        "CastAddressOfLocal",
        "ReturnedCastAddress")]
    [InlineData(
        nameof(Kernels.ReturnedReferenceToLocalKernel),
        "ReferenceToLocal",
        "ReturnedReferenceToLocal")]
    [InlineData(
        nameof(Kernels.ReturnedParameterAddressKernel),
        "AddressOfParameter",
        "ReturnedParameterAddress")]
    [InlineData(
        nameof(Kernels.ReturnedSelectedAddressKernel),
        "AddressOfSelectedLocal",
        "ReturnedSelectedAddress")]
    [InlineData(
        nameof(Kernels.ReturnedLoopAddressKernel),
        "AddressOfLoopLocal",
        "ReturnedLoopAddress")]
    public void ReturnedLocalAddress_Reports1200(
        string kernelName,
        string methodName,
        string marker)
    {
        foreach (var backend in new[] { BackendType.CPU, BackendType.Metal })
        {
            foreach (var level in Enum.GetValues<OptimizationLevel>())
            {
                AssertDiagnostic(
                    Compile(
                        kernelName,
                        backend,
                        new CompilationProperties { OptimizationLevel = level }),
                    "ILGPU1200",
                    $"Method '{methodName}' returns the address of one of its " +
                    "local variables",
                    marker);
            }
        }
    }

    /// <summary>
    /// A helper that returns a reference to a static field is rejected with its own
    /// message, since kernels hold the value of a static field as a copy local to
    /// the method, not as a local variable of the helper.
    /// </summary>
    [Fact]
    public void ReturnedStaticFieldAddress_Reports1200()
    {
        foreach (var backend in new[] { BackendType.CPU, BackendType.Metal })
        {
            foreach (var level in Enum.GetValues<OptimizationLevel>())
            {
                AssertDiagnostic(
                    Compile(
                        nameof(Kernels.ReturnedStaticFieldAddressKernel),
                        backend,
                        new CompilationProperties { OptimizationLevel = level }),
                    "ILGPU1200",
                    "Method 'AddressOfStaticField' returns the address of a static " +
                    "field",
                    "ReturnedStaticFieldAddress");
            }
        }
    }

    /// <summary>
    /// A helper that is not inlined cannot return a boxed value, whose storage
    /// is local to the helper: boxed values are objects, and the helper that
    /// returns one is rejected because kernels support no class types, so the
    /// check for returned local addresses has no box storage to report.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task ReturnedBox_FailsBuild(RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            using System.Runtime.CompilerServices;
            static class K
            {
                [MethodImpl(MethodImplOptions.NoInlining)]
                static object BoxOf(int x) =>
                    x;
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                {
                    d[i] = (int)BoxOf(d[i]); // error
                }
            }
            """,
            "ILGPU1200",
            "Class type 'System.Object' is not supported",
            optimizationLevel);

    #endregion

    #region Arrays Shared Between Calls (ILGPU1200)

    /// <summary>
    /// A helper that is not inlined returns the same buffer from every call, so
    /// that the two arrays the kernel receives were the same array and the kernel
    /// computed 22 instead of 12. The helper is rejected at the allocation of the
    /// array, also on Metal, which supports no recursion.
    /// </summary>
    [Theory]
    [InlineData(BackendType.CPU, RoslynOptimizationLevel.Debug)]
    [InlineData(BackendType.CPU, RoslynOptimizationLevel.Release)]
    [InlineData(BackendType.Metal, RoslynOptimizationLevel.Debug)]
    [InlineData(BackendType.Metal, RoslynOptimizationLevel.Release)]
    public Task ArrayReturnedFromHelperCalledTwice_FailsBuild(
        BackendType backend,
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            using System.Runtime.CompilerServices;
            static class K
            {
                [MethodImpl(MethodImplOptions.NoInlining)]
                static int[] MakeArray() =>
                    new int[1]; // error
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                {
                    var a = MakeArray();
                    var b = MakeArray();
                    a[0] = 1;
                    b[0] = 2;
                    d[i] = a[0] * 10 + b[0];
                }
            }
            """,
            "ILGPU1200",
            "Method 'K.MakeArray' returns or stores an array that it allocates " +
            "and is called more than once per thread without being inlined",
            optimizationLevel,
            backend: backend);

    /// <summary>
    /// Arrays escape through out parameters, through structures and views, and
    /// through helpers that return them, and helpers count the calls of the
    /// helpers calling them: here, two calls of Wrap call MakeArray twice.
    /// </summary>
    [Theory]
    [InlineData(
        """
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Make(out int[] a) =>
            a = new int[2]; // error
        static int[] Get() { Make(out var a); return a; }
        """,
        "Make")]
    [InlineData(
        """
        struct Holder { public int[] Values; }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static Holder MakeHolder() =>
            new Holder { Values = new int[2] }; // error
        static int[] Get() => MakeHolder().Values;
        """,
        "MakeHolder")]
    [InlineData(
        """
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] Same(int[] a) => a;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] Get() =>
            Same(new int[2]); // error
        """,
        "Get")]
    [InlineData(
        """
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] MakeArray() =>
            new int[2]; // error
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] Get() => MakeArray();
        """,
        "MakeArray")]
    [InlineData(
        """
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int[] Get() =>
            new int[0]; // error
        """,
        "Get")]
    public Task ArrayEscapingHelperCalledTwice_FailsBuild(
        string helpers,
        string methodName) =>
        AssertBuildErrorAsync(
            $$"""
            using System.Runtime.CompilerServices;
            static class K
            {
            {{helpers}}
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                {
                    var a = Get();
                    var b = Get();
                    d[i] = a == b ? 1 : 0;
                }
            }
            """,
            "ILGPU1200",
            $"Method 'K.{methodName}' returns or stores an array that it " +
            "allocates");

    /// <summary>
    /// A method calling itself shares its array with the calls it makes: the
    /// inner calls cleared the element that the outer call reads after them.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task ArrayAccessedAfterRecursiveCall_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                static int Sum(int n, int x)
                {
                    var a = new int[4]; // error
                    a[n & 3] = x;
                    int r = n > 0 ? Sum(n - 1, x + 1) : 0;
                    return a[n & 3] + r;
                }
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d) =>
                    d[i] = Sum(i, 10);
            }
            """,
            "ILGPU1200",
            "Method 'K.Sum' calls itself, directly or through other methods, and " +
            "passes an array that it allocates to such a call or accesses the " +
            "array after such a call",
            optimizationLevel);

    /// <summary>
    /// An array passed to a call of the method that allocated it, directly or
    /// through another method of its call cycle, is the buffer of the callee's own
    /// array: the callee cleared the array it read and the kernel computed 3
    /// instead of 4.
    /// </summary>
    [Theory]
    [InlineData(
        """
        static int F(int n, int[] prev)
        {
            var a = new int[2]; // error
            a[0] = prev != null ? prev[0] + 1 : 0;
            return n > 0 ? F(n - 1, a) + 1 : a[0];
        }
        """,
        "F")]
    [InlineData(
        """
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int G(int n, int[] prev) =>
            n > 0 ? F(n - 1, prev) + 1 : prev[0];
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int F(int n, int[] prev)
        {
            var a = new int[2]; // error
            a[0] = prev != null ? prev[0] + 1 : 0;
            return n > 0 ? G(n - 1, a) + 1 : a[0];
        }
        """,
        "F")]
    public async Task ArrayPassedToRecursiveCall_FailsBuild(
        string helpers,
        string methodName)
    {
        foreach (var optimizationLevel in new[]
        {
            RoslynOptimizationLevel.Debug,
            RoslynOptimizationLevel.Release,
        })
        {
            await AssertBuildErrorAsync(
                $$"""
                using System.Runtime.CompilerServices;
                static class K
                {
                {{helpers}}
                    public static void Kern(
                        Index1D i,
                        ArrayView1D<int, Stride1D.Dense> d) =>
                        d[i] = F(2, null);
                }
                """,
                "ILGPU1200",
                $"Method 'K.{methodName}' calls itself, directly or through other " +
                "methods, and passes an array that it allocates to such a call or " +
                "accesses the array after such a call",
                optimizationLevel);
        }
    }

    /// <summary>
    /// A method calling itself that accesses its array after calling another
    /// recursive method, which never calls it back: the call of the other cycle
    /// does not use the buffer of the array.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task ArrayAccessedAfterUnrelatedRecursiveCall_Build(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildSucceedsAsync(
            """
            using System.Runtime.CompilerServices;
            static class K
            {
                [MethodImpl(MethodImplOptions.NoInlining)]
                static int Count(int n) => n > 0 ? Count(n - 1) + 1 : 0;
                [MethodImpl(MethodImplOptions.NoInlining)]
                static int Sum(int n, int x)
                {
                    if (n > 0)
                        return Sum(n - 1, x) + 1;
                    var a = new int[4];
                    a[x & 3] = x;
                    int r = Count(x);
                    return a[x & 3] + r;
                }
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d) =>
                    d[i] = Sum(i, 10);
            }
            """,
            optimizationLevel);

    /// <summary>
    /// Arrays that only live during a call are not rejected, and neither are the
    /// arrays of helpers called once per thread, also in a loop, arrays passed to
    /// a helper, Array.Empty and the arrays of a method calling itself that it
    /// only accesses before the calls.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task ArraysNotSharedBetweenCalls_Build(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildSucceedsAsync(
            """
            using System.Runtime.CompilerServices;
            static class K
            {
                [MethodImpl(MethodImplOptions.NoInlining)]
                static int Sum(int x)
                {
                    var a = new int[2];
                    a[x & 1] = x;
                    return a[0] + a[1];
                }
                [MethodImpl(MethodImplOptions.NoInlining)]
                static int Read(int[] a, int k) => a[k % a.Length];
                [MethodImpl(MethodImplOptions.NoInlining)]
                static int SumThroughRead(int x)
                {
                    var a = new int[3];
                    a[x % 3] = x;
                    return Read(a, x);
                }
                [MethodImpl(MethodImplOptions.NoInlining)]
                static int[] Once(int x) { var a = new int[2]; a[0] = x; return a; }
                [MethodImpl(MethodImplOptions.NoInlining)]
                static int[] InLoop() => new int[1];
                [MethodImpl(MethodImplOptions.NoInlining)]
                static int[] Same(int[] a) => a;
                [MethodImpl(MethodImplOptions.NoInlining)]
                static int[] Empty() => Array.Empty<int>();
                static int Before(int n, int x)
                {
                    var a = new int[4];
                    a[x & 3] = x;
                    int s = a[n & 3] + a[(n + 1) & 3];
                    return n > 0 ? s + Before(n - 1, x + 1) : s;
                }
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                {
                    var a = new int[2];
                    var b = new int[2];
                    int s = Sum(i) + Sum(i + 1) + SumThroughRead(i) + SumThroughRead(2);
                    for (int k = 0; k < i; ++k)
                        s += InLoop()[0]++;
                    s += Once(i)[0] + Before(i, 3);
                    s += (Same(a) == Same(b) ? 1 : 0) + (Empty() == Empty() ? 2 : 0);
                    d[i] = s;
                }
            }
            """,
            optimizationLevel);

    /// <summary>
    /// Kernels using the array of an iteration after its allocation has run
    /// again: kept in a variable, a structure or an outer array, compared with
    /// the next array, also an empty one, in a do loop, after the loop, two
    /// iterations later, from a helper that is not inlined, also through an out
    /// parameter whose value is kept, that is not always stored, that the helper
    /// reads before storing to it or returns, or in a helper calling itself in
    /// tail position, which becomes a loop.
    /// </summary>
    private static readonly Dictionary<string, string> ArraysReusedInLoops = new()
    {
        ["Phi"] = """
            int[] prev = null;
            for (int k = 0; k < 2; ++k)
            {
                var a = new int[1]; // error
                a[0] = k;
                if (prev != null)
                    d[i] = prev[0];
                prev = a;
            }
            """,
        ["Structure"] = """
            Holder h = default;
            for (int k = 0; k < 2; ++k)
            {
                var a = new int[1]; // error
                a[0] = k + 1;
                if (h.Values != null)
                    d[i] = h.Values[0];
                h.Values = a;
            }
            """,
        ["OuterArray"] = """
            var outer = new Holder[2];
            for (int k = 0; k < 2; ++k)
            {
                var a = new int[1]; // error
                a[0] = k + 1;
                outer[k].Values = a;
            }
            d[i] = outer[0].Values[0];
            """,
        ["Compare"] = """
            int[] prev = null;
            for (int k = 0; k < 2; ++k)
            {
                var a = new int[1]; // error
                d[i] += a == prev ? 1 : 0;
                prev = a;
            }
            """,
        ["EmptyCompare"] = """
            int[] prev = null;
            for (int k = 0; k < 2; ++k)
            {
                var a = new int[0]; // error
                d[i] += a == prev ? 1 : 0;
                prev = a;
            }
            """,
        ["DoWhile"] = """
            var prev = new int[1];
            int k = 0, s = 0;
            do
            {
                var a = new int[1]; // error
                a[0] = k;
                s += prev[0];
                prev = a;
            }
            while (++k < 3);
            d[i] = s;
            """,
        ["AfterLoop"] = """
            int[] prev = null;
            int[] last = null;
            int k = 0;
            do
            {
                prev = last;
                last = new int[1]; // error
                last[0] = k;
            }
            while (++k < 3);
            d[i] = prev[0];
            """,
        ["SecondLast"] = """
            int[] prev = null, second = null;
            for (int k = 0; k < 3; ++k)
            {
                if (second != null)
                    d[i] += second[0];
                var a = new int[1]; // error
                a[0] = k + 1;
                second = prev;
                prev = a;
            }
            """,
        ["Helper"] = """
            int[] prev = null;
            for (int k = 0; k < 2; ++k)
            {
                var a = MakeShared(k);
                if (prev != null)
                    d[i] = prev[0];
                prev = a;
            }
            """,
        ["OutKept"] = """
            int[] a = null;
            for (int k = 0; k < 2; ++k)
            {
                var prev = a;
                MakeOut(k, out a);
                if (prev != null)
                    d[i] = prev[0];
            }
            """,
        ["OutCopy"] = """
            MakeOther(out var prev);
            for (int k = 0; k < 2; ++k)
            {
                MakeOut(k, out var a);
                if (k > 0)
                    d[i] = prev[0];
                prev = a;
            }
            """,
        ["OutMaybe"] = """
            int[] a = null;
            for (int k = 0; k < 3; ++k)
            {
                MakeMaybe(k, ref a);
                if (a != null)
                    d[i] += a[0];
            }
            """,
        ["OutRead"] = """
            int[] a = null;
            for (int k = 0; k < 2; ++k)
                d[i] += MakeRead(k, ref a);
            """,
        ["OutReturned"] = """
            int[] prev = null;
            for (int k = 0; k < 2; ++k)
            {
                var r = MakeReturned(k, out var a);
                if (prev != null)
                    d[i] = prev[0];
                prev = r;
            }
            """,
        ["OutField"] = """
            Holder h = default;
            for (int k = 0; k < 2; ++k)
            {
                var prev = h.Values;
                MakeOut(k, out h.Values);
                if (prev != null)
                    d[i] = prev[0];
            }
            """,
        ["OutElement"] = """
            var outer = new Holder[1];
            for (int k = 0; k < 2; ++k)
            {
                var prev = outer[0].Values;
                MakeOut(k, out outer[0].Values);
                if (prev != null)
                    d[i] = prev[0];
            }
            """,
        ["OutTwice"] = """
            int[] a = null;
            for (int k = 0; k < 2; ++k)
            {
                var prev = a;
                MakeTwo(k, out a, out a);
                if (prev != null)
                    d[i] = prev[0];
            }
            """,
        ["OutAlsoRef"] = """
            int[] a = null;
            for (int k = 0; k < 2; ++k)
            {
                var prev = a;
                MakeOut(k, out a);
                Touch(ref a);
                if (prev != null)
                    d[i] = prev[0];
            }
            """,
        ["TailCall"] = """
            d[i] = Sum(0, 0, default);
            """,
    };

    /// <summary>
    /// The kernels of <see cref="ArraysReusedInLoops"/> on the CPU and Metal.
    /// </summary>
    public static TheoryData<string, BackendType, RoslynOptimizationLevel>
        ArraysReusedInLoopsData
    {
        get
        {
            var data = new TheoryData<string, BackendType, RoslynOptimizationLevel>();
            foreach (var name in ArraysReusedInLoops.Keys)
            {
                foreach (var backend in new[] { BackendType.CPU, BackendType.Metal })
                {
                    // Metal rejects the address of an array element passed to a
                    // helper before the loop check runs
                    if (name == "OutElement" && backend == BackendType.Metal)
                        continue;
                    data.Add(name, backend, RoslynOptimizationLevel.Debug);
                    data.Add(name, backend, RoslynOptimizationLevel.Release);
                }
            }
            return data;
        }
    }

    /// <summary>
    /// Returns true if the kernel of the given name rejects the allocation in
    /// the out helper.
    /// </summary>
    private static bool RejectsMakeOut(string name) =>
        name is "OutKept" or "OutCopy" or "OutField" or "OutElement" or
            "OutAlsoRef";

    /// <summary>
    /// Every iteration of a loop reuses the buffer of an array allocated in it,
    /// also through a helper: the first kernel read 1 instead of 0. Using the
    /// array of an iteration after the allocation of a later one is rejected at
    /// the allocation.
    /// </summary>
    [Theory]
    [MemberData(nameof(ArraysReusedInLoopsData))]
    public Task ArrayReusedInLoop_FailsBuild(
        string name,
        BackendType backend,
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            $$"""
            using System.Runtime.CompilerServices;
            struct Holder { public int[] Values; }
            static class K
            {
                [MethodImpl(MethodImplOptions.NoInlining)]
                static int[] MakeShared(int k)
                {
                    var a = new int[1];{{(name == "Helper" ? " // error" : "")}}
                    a[0] = k;
                    return a;
                }
                [MethodImpl(MethodImplOptions.NoInlining)]
                static void MakeOut(int k, out int[] a)
                {
                    a = new int[1];{{(RejectsMakeOut(name) ? " // error" : "")}}
                    a[0] = k;
                }
                [MethodImpl(MethodImplOptions.NoInlining)]
                static void MakeTwo(int k, out int[] a, out int[] b)
                {
                    a = new int[1];
                    a[0] = k;
                    b = new int[1];{{(name == "OutTwice" ? " // error" : "")}}
                    b[0] = k;
                }
                [MethodImpl(MethodImplOptions.NoInlining)]
                static void Touch(ref int[] a)
                {
                    if (a != null)
                        a[0] += 1;
                }
                [MethodImpl(MethodImplOptions.NoInlining)]
                static void MakeOther(out int[] a) => a = new int[1];
                [MethodImpl(MethodImplOptions.NoInlining)]
                static void MakeMaybe(int k, ref int[] a)
                {
                    var t = new int[1];{{(name == "OutMaybe" ? " // error" : "")}}
                    t[0] = k;
                    if (k == 1)
                        a = t;
                }
                [MethodImpl(MethodImplOptions.NoInlining)]
                static int MakeRead(int k, ref int[] a)
                {
                    var t = new int[1];{{(name == "OutRead" ? " // error" : "")}}
                    int old = a != null ? a[0] : 0;
                    t[0] = k + 1;
                    a = t;
                    return old;
                }
                [MethodImpl(MethodImplOptions.NoInlining)]
                static int[] MakeReturned(int k, out int[] a)
                {
                    a = new int[1];{{(name == "OutReturned" ? " // error" : "")}}
                    a[0] = k;
                    return a;
                }
                static int[] MakeArray(int k)
                {
                    var a = new int[1];{{(name == "TailCall" ? " // error" : "")}}
                    a[0] = k;
                    return a;
                }
                [MethodImpl(MethodImplOptions.NoInlining)]
                static int Sum(int k, int s, Holder prev)
                {
                    if (k == 2)
                        return s;
                    var a = MakeArray(k + 1);
                    if (prev.Values != null)
                        s += prev.Values[0];
                    return Sum(k + 1, s, new Holder { Values = a });
                }
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                {
            {{ArraysReusedInLoops[name]}}
                }
            }
            """,
            "ILGPU1200",
            $"Method 'K.{(name == "TailCall" ? "Sum" : "Kern")}' allocates an array " +
            "in a loop, directly or through a method it calls, and uses the array of " +
            "an iteration after the allocation runs again",
            optimizationLevel,
            backend: backend);

    /// <summary>
    /// Loops reuse the buffers of their arrays at every optimization level.
    /// </summary>
    [Theory]
    [InlineData(BackendType.CPU, OptimizationLevel.O0)]
    [InlineData(BackendType.CPU, OptimizationLevel.O1)]
    [InlineData(BackendType.CPU, OptimizationLevel.O2)]
    [InlineData(BackendType.Metal, OptimizationLevel.O0)]
    [InlineData(BackendType.Metal, OptimizationLevel.O1)]
    [InlineData(BackendType.Metal, OptimizationLevel.O2)]
    public void ArrayReusedInLoop_Reports1200(
        BackendType backend,
        OptimizationLevel level) =>
        AssertDiagnostic(
            Generate(nameof(Kernels.ArrayReusedInLoopKernel), backend, level),
            "ILGPU1200",
            "Method 'Kernels.ArrayReusedInLoopKernel' allocates an array in a loop",
            "ArrayReusedInLoop");

    /// <summary>
    /// Arrays allocated in a loop and used in their iteration, the array of the
    /// last iteration used after the loop, the array of the previous iteration
    /// used before the allocation, arrays allocated before a loop and swapped in
    /// it, the arrays of a helper used in their iteration, also those it stores
    /// to an out parameter, two locals filled by the same helper, and Array.Empty
    /// build.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task ArraysOfLoopIterations_Build(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildSucceedsAsync(
            """
            using System.Runtime.CompilerServices;
            static class K
            {
                [MethodImpl(MethodImplOptions.NoInlining)]
                static int[] MakeArray(int k) { var a = new int[2]; a[0] = k; return a; }
                [MethodImpl(MethodImplOptions.NoInlining)]
                static void MakeOut(int k, out int[] a) { a = new int[2]; a[0] = k; }
                [MethodImpl(MethodImplOptions.NoInlining)]
                static void MakeTwo(int k, out int[] a, out int[] b)
                {
                    a = new int[1]; a[0] = k;
                    b = new int[1]; b[0] = k + 1;
                }
                [MethodImpl(MethodImplOptions.NoInlining)]
                static void MakeIn(out int[] a) { a = new int[4]; }
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                {
                    int s = 0;
                    for (int k = 0; k < i; ++k)
                    {
                        MakeIn(out var a);
                        a[0] = k;
                        d[k] = a[0];
                    }
                    for (int k = 0; k < i; ++k)
                    {
                        MakeTwo(k, out var u, out var v);
                        s += u[0] + v[0];
                    }
                    int[] o = null;
                    for (int k = 0; k < i; ++k)
                    {
                        if (o != null)
                            s += o[0];
                        MakeOut(k, out o);
                        o[1] = k;
                        s += o[0] + o[1];
                    }
                    s += o != null ? o[1] : 0;
                    for (int k = 0; k < i; ++k)
                    {
                        var a = new int[2];
                        a[k & 1] = k;
                        s += a[0] + a[1];
                    }
                    int[] last = null;
                    for (int k = 0; k < i + 2; ++k)
                    {
                        var a = new int[2];
                        a[1] = k;
                        last = a;
                    }
                    int[] prev = null;
                    for (int k = 0; k < i; ++k)
                    {
                        if (prev != null)
                            s += prev[0];
                        var a = new int[1];
                        a[0] = k;
                        prev = a;
                    }
                    var x = new int[1];
                    var y = new int[1];
                    for (int k = 0; k < i; ++k)
                    {
                        x[0] = y[0] + k;
                        (x, y) = (y, x);
                    }
                    for (int k = 0; k < i; ++k)
                    {
                        var a = MakeArray(k);
                        s += a[0] + (Array.Empty<int>() == Array.Empty<int>() ? 1 : 0);
                    }
                    d[i] = s + last[1] + x[0] + y[0];
                }
            }
            """,
            optimizationLevel);

    /// <summary>
    /// Arrays that a kernel allocates before a loop and swaps in it through a
    /// select (double buffering) build if the kernel references each of them
    /// before the loop. Kernels do not clear arrays outside of loops, so the build
    /// takes the allocation of an array that no block dominating the loop
    /// references for an allocation in the loop (see the documentation).
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task ArraysDoubleBufferedInLoop_Build(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildSucceedsAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                {
                    var a = new int[2];
                    var b = new int[2];
                    a[0] = i;
                    b[0] = 0;
                    var current = a;
                    int s = 0;
                    for (int k = 0; k < i; ++k)
                    {
                        var next = k % 2 == 0 ? b : a;
                        next[0] = current[0] + k;
                        current = next;
                        s += current[0];
                    }
                    d[i] = s;
                }
            }
            """,
            optimizationLevel);

    /// <summary>
    /// A double buffer whose second array is referenced only in the loop is
    /// rejected like an array allocated in the loop, as the documentation says:
    /// no block that dominates the loop references the array.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task ArraysDoubleBufferedInLoopWithoutReference_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                {
                    var a = new int[2];
                    var b = new int[2]; // error
                    a[0] = i;
                    var current = a;
                    int s = 0;
                    for (int k = 0; k < i; ++k)
                    {
                        var next = k % 2 == 0 ? b : a;
                        next[0] = current[0] + k;
                        current = next;
                        s += current[0];
                    }
                    d[i] = s;
                }
            }
            """,
            "ILGPU1200",
            "Method 'K.Kern' allocates an array in a loop, directly or through a " +
            "method it calls, and uses the array of an iteration after the " +
            "allocation runs again",
            optimizationLevel);

    #endregion

    #region Unsupported IL Instructions (ILGPU1200)

    /// <summary>
    /// The disassembler rejected mkrefany: the kernel was left without a body
    /// and the build failed with an InvalidOperationException without a
    /// location.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task TypedReference_FailsBuild(RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    int value = data[i];
                    TypedReference reference = __makeref(value); // error
                    data[i] = __refvalue(reference, int) + 1;
                }
            }
            """,
            "ILGPU1200",
            "Typed references are not supported in kernels: 'K.Kern' uses " +
            "__makeref, __refvalue or __reftype",
            optimizationLevel);

    /// <summary>
    /// A helper that uses a typed reference is reported at its call.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task TypedReferenceInHelper_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                static int Read(int value)
                {
                    TypedReference reference = __makeref(value);
                    return __refvalue(reference, int);
                }

                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    data[i] = Read(data[i]); // error
                }
            }
            """,
            "ILGPU1200",
            "Typed references are not supported in kernels: 'K.Read' uses " +
            "__makeref, __refvalue or __reftype",
            optimizationLevel);

    /// <summary>
    /// The disassembler resolved the signature token of calli as a method,
    /// which failed: the kernel was left without a body and the build failed
    /// with an InvalidOperationException without a location. C# keeps a
    /// function pointer that is called with arguments in a variable, whose
    /// function pointer type is reported at its first use.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task FunctionPointer_FailsBuild(RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static unsafe class K
            {
                static int Inc(int value) => value + 1;

                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    delegate*<int, int> f = &Inc; // error
                    data[i] = f(data[i]);
                }
            }
            """,
            "ILGPU1200",
            "Function pointers are not supported in kernels: 'K.Kern' uses " +
            "delegate*",
            optimizationLevel);

    /// <summary>
    /// A function pointer that is called without arguments is not kept in a
    /// variable: calli itself is reported.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task FunctionPointerWithoutArguments_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static unsafe class K
            {
                static int Get() => 42;

                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    data[i] = ((delegate*<int>)&Get)(); // error
                }
            }
            """,
            "ILGPU1200",
            "Function pointers are not supported in kernels: 'K.Kern' uses " +
            "delegate*",
            optimizationLevel);

    /// <summary>
    /// A call to a helper that takes or returns a function pointer reported an
    /// unsupported class type for the function pointer type.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug, "Apply", "Apply(&Inc, data[i])")]
    [InlineData(RoslynOptimizationLevel.Release, "Apply", "Apply(&Inc, data[i])")]
    [InlineData(RoslynOptimizationLevel.Debug, "Get", "Get() == null ? 0 : 1")]
    [InlineData(RoslynOptimizationLevel.Release, "Get", "Get() == null ? 0 : 1")]
    public Task FunctionPointerParameter_FailsBuild(
        RoslynOptimizationLevel optimizationLevel,
        string helper,
        string value) =>
        AssertBuildErrorAsync(
            $$"""
            static unsafe class K
            {
                static int Inc(int value) => value + 1;

                static int Apply(delegate*<int, int> f, int value) => f(value);

                static delegate*<int, int> Get() => &Inc;

                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    data[i] = {{value}}; // error
                }
            }
            """,
            "ILGPU1200",
            $"Function pointers are not supported in kernels: 'K.{helper}' " +
            "uses delegate*",
            optimizationLevel);

    /// <summary>
    /// Fields of function pointer types, also in nested structures, static fields,
    /// pointers to function pointers and arrays of function pointers reported an
    /// unsupported class type for the function pointer type, a static field that
    /// is not read-only reported that instead, and a read-only static field was
    /// read as the address of the function on the host.
    /// </summary>
    [Theory]
    [InlineData(
        RoslynOptimizationLevel.Debug,
        "S s = default; data[i] = s.F == null ? 0 : 1;",
        "uses delegate* in 'S.F'")]
    [InlineData(
        RoslynOptimizationLevel.Release,
        "S s = default; data[i] = s.F == null ? 0 : 1;",
        "uses delegate* in 'S.F'")]
    [InlineData(
        RoslynOptimizationLevel.Debug,
        "O o = default; data[i] = o.Inner.F == null ? 0 : 1;",
        "uses delegate* in 'O.Inner.F'")]
    [InlineData(
        RoslynOptimizationLevel.Release,
        "O o = default; data[i] = o.Inner.F == null ? 0 : 1;",
        "uses delegate* in 'O.Inner.F'")]
    [InlineData(
        RoslynOptimizationLevel.Debug,
        "data[i] = G == null ? 0 : 1;",
        "uses delegate* in 'K.G'")]
    [InlineData(
        RoslynOptimizationLevel.Release,
        "data[i] = G == null ? 0 : 1;",
        "uses delegate* in 'K.G'")]
    [InlineData(
        RoslynOptimizationLevel.Debug,
        "data[i] = H == null ? 0 : 1;",
        "uses delegate* in 'K.H'")]
    [InlineData(
        RoslynOptimizationLevel.Release,
        "data[i] = H == null ? 0 : 1;",
        "uses delegate* in 'K.H'")]
    [InlineData(
        RoslynOptimizationLevel.Debug,
        "data[i] = UseStruct(default);",
        "uses delegate* in 'S.F'")]
    [InlineData(
        RoslynOptimizationLevel.Release,
        "data[i] = UseStruct(default);",
        "uses delegate* in 'S.F'")]
    [InlineData(
        RoslynOptimizationLevel.Debug,
        "data[i] = StaticS.F == null ? 0 : 1;",
        "uses delegate* in 'S.F'")]
    [InlineData(
        RoslynOptimizationLevel.Release,
        "data[i] = StaticS.F == null ? 0 : 1;",
        "uses delegate* in 'S.F'")]
    [InlineData(
        RoslynOptimizationLevel.Debug,
        "delegate*<int, int>* p = null; data[i] = p == null ? 0 : 1;",
        "uses delegate*")]
    [InlineData(
        RoslynOptimizationLevel.Release,
        "delegate*<int, int>* p = null; data[i] = p == null ? 0 : 1;",
        "uses delegate*")]
    [InlineData(
        RoslynOptimizationLevel.Debug,
        "var a = new delegate*<int, int>[4]; data[i] = a[0] == null ? 0 : 1;",
        "uses delegate*")]
    [InlineData(
        RoslynOptimizationLevel.Release,
        "var a = new delegate*<int, int>[4]; data[i] = a[0] == null ? 0 : 1;",
        "uses delegate*")]
    public Task FunctionPointerType_FailsBuild(
        RoslynOptimizationLevel optimizationLevel,
        string statement,
        string message) =>
        AssertBuildErrorAsync(
            $$"""
            unsafe struct S
            {
                public delegate*<int, int> F;
            }

            struct O
            {
                public S Inner;
            }

            static unsafe class K
            {
                static readonly delegate*<int, int> G;
                static delegate*<int, int> H;
                static readonly S StaticS;

                static int UseStruct(S s) => s.F == null ? 0 : 1;

                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    {{statement}} // error
                }
            }
            """,
            "ILGPU1200",
            "Function pointers are not supported in kernels: 'K.Kern' " + message,
            optimizationLevel);

    /// <summary>
    /// An auto-property of a function pointer type is reported at the call of its
    /// getter.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task FunctionPointerProperty_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static unsafe class K
            {
                static delegate*<int, int> P { get; }

                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    data[i] = P == null ? 0 : 1; // error
                }
            }
            """,
            "ILGPU1200",
            "Function pointers are not supported in kernels: 'K.get_P' uses " +
            "delegate*",
            optimizationLevel);

    /// <summary>
    /// The disassembler rejected the arglist instruction of a method with a
    /// variable argument list, which reported no error until the call failed
    /// with an unrelated message.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task ArgList_FailsBuild(RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                static int Count(__arglist) =>
                    new ArgIterator(__arglist).GetRemainingCount();

                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    data[i] = Count(__arglist(data[i], 2)); // error
                }
            }
            """,
            "ILGPU1200",
            "Variable argument lists are not supported in kernels: 'K.Count' " +
            "uses __arglist",
            optimizationLevel);

    /// <summary>
    /// A constructor with a variable argument list compiled without an error:
    /// the constructor took its arguments from the extra values at the top of
    /// the stack, so the object was built from the wrong values.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task ArgListConstructor_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            struct S
            {
                public int X;

                public S(int x, __arglist)
                {
                    X = x;
                }
            }

            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    int x = new S(1, __arglist(2)).X; // error
                    data[i] = x;
                }
            }
            """,
            "ILGPU1200",
            "Variable argument lists are not supported in kernels: 'S..ctor' " +
            "uses __arglist",
            optimizationLevel);

    /// <summary>
    /// Checked arithmetic operations and conversions, which C# emits as
    /// <c>add.ovf</c>, <c>sub.ovf</c>, <c>mul.ovf</c> and <c>conv.ovf</c> also in
    /// Release IL, wrapped in kernels without a diagnostic, while .NET throws an
    /// OverflowException. A kernel using them builds with one warning at its
    /// first checked operation, also if a helper it calls has more of them.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug, "data[i] = checked(data[i] + value);")]
    [InlineData(RoslynOptimizationLevel.Release, "data[i] = checked(data[i] + value);")]
    [InlineData(RoslynOptimizationLevel.Release, "data[i] = checked(data[i] - value);")]
    [InlineData(RoslynOptimizationLevel.Release, "data[i] = checked(data[i] * value);")]
    [InlineData(RoslynOptimizationLevel.Debug, "data[i] = (int)checked(u + 1u);")]
    [InlineData(RoslynOptimizationLevel.Release, "data[i] = (int)checked(u - 1u);")]
    [InlineData(RoslynOptimizationLevel.Release, "data[i] = (int)checked(u * 3u);")]
    [InlineData(RoslynOptimizationLevel.Debug, "data[i] = checked((short)value);")]
    [InlineData(RoslynOptimizationLevel.Release, "data[i] = checked((byte)u);")]
    [InlineData(RoslynOptimizationLevel.Release, "data[i] = checked((int)u);")]
    [InlineData(
        RoslynOptimizationLevel.Release,
        "data[i] = checked((int)(value * 0.5f));")]
    [InlineData(RoslynOptimizationLevel.Debug, "checked { data[i] = data[i] + value; }")]
    [InlineData(
        RoslynOptimizationLevel.Release,
        "checked { data[i] = data[i] + value; }")]
    public async Task CheckedOperations_WarnOnce(
        RoslynOptimizationLevel optimizationLevel,
        string statement)
    {
        var (source, diagnostics) = await BuildDiagnosticsAsync(
            $$"""
            static class K
            {
                static int Add(int a, int b) => checked(a + b);

                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    int value = data[i];
                    uint u = (uint)value;
                    {{statement}} // warning
                    data[i] = Add(data[i], value);
                }
            }
            """,
            optimizationLevel);
        int line = Array.FindIndex(
            source.Split('\n'),
            l => l.TrimEnd().EndsWith("// warning", StringComparison.Ordinal)) + 1;
        var diagnostic = Assert.Single(diagnostics);
        Assert.StartsWith($"source0.cs({line},", diagnostic, StringComparison.Ordinal);
        Assert.Contains(
            "): warning ILGPU1220: Method 'Kern' uses checked arithmetic or " +
            "conversions, which are not checked in kernels",
            diagnostic,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// C# checks the conversions of <c>long</c> and <c>ulong</c> array indices
    /// and lengths to native integers also in unchecked code, which warned
    /// about checked operations the source does not have. Checked conversions
    /// of the source still warn, also in an index.
    /// </summary>
    [Theory]
    [InlineData("t[j] = 5;", false)]
    [InlineData("t[uj] = 5;", false)]
    [InlineData("data[i] = t[j] + t[uj];", false)]
    [InlineData("t[j] += 2;", false)]
    [InlineData("t[uj] = data[i] > 0 ? 1 : 2;", false)]
    [InlineData("data[i] = (new int[Length])[j];", false)]
    [InlineData("data[j] = data[(long)uj];", false)]
    [InlineData("data[i] = t[checked((int)j)];", true)]
    [InlineData("data[i] = t[checked((nint)j + 1)];", true)]
    public async Task CompilerOverflowChecks_DoNotWarn(string statement, bool warns)
    {
        foreach (var optimizationLevel in new[]
        {
            RoslynOptimizationLevel.Debug,
            RoslynOptimizationLevel.Release,
        })
        {
            var (source, diagnostics) = await BuildDiagnosticsAsync(
                $$"""
                static class K
                {
                    const long Length = 4;

                    public static void Kern(
                        Index1D i,
                        ArrayView1D<int, Stride1D.Dense> data)
                    {
                        var t = new int[4];
                        long j = data[i] & 3;
                        ulong uj = (ulong)j;
                        {{statement}} // statement
                        data[i] = t[0];
                    }
                }
                """,
                optimizationLevel);
            if (!warns)
            {
                Assert.Empty(diagnostics);
                continue;
            }
            int line = Array.FindIndex(
                source.Split('\n'),
                l => l.TrimEnd().EndsWith("// statement", StringComparison.Ordinal)) + 1;
            var diagnostic = Assert.Single(diagnostics);
            Assert.StartsWith(
                $"source0.cs({line},",
                diagnostic,
                StringComparison.Ordinal);
            Assert.Contains(
                "): warning ILGPU1220: ",
                diagnostic,
                StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The conversion of a <c>long</c> index of a store precedes the whole stored
    /// value, so the instruction storing it can be arbitrarily far away. A
    /// long value expression still does not warn about the index conversion.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public async Task CompilerOverflowChecks_LongValueExpression_DoNotWarn(
        RoslynOptimizationLevel optimizationLevel)
    {
        string value = string.Join(" + ", System.Linq.Enumerable.Repeat("data[i]", 100));
        var (_, diagnostics) = await BuildDiagnosticsAsync(
            $$"""
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    var t = new int[4];
                    long j = data[i] & 3;
                    t[j] = {{value}};
                    data[i] = t[0];
                }
            }
            """,
            optimizationLevel);
        Assert.Empty(diagnostics);
    }

    /// <summary>
    /// Checked operations in methods of the base class library named a method
    /// that the source does not have, at the launch of the kernel. The warning
    /// names the method calling into the library, at the call.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public async Task CheckedLibraryOperations_WarnAtCall(
        RoslynOptimizationLevel optimizationLevel)
    {
        var (source, diagnostics) = await BuildDiagnosticsAsync(
            """
            static class K
            {
                static int Twice(int value) =>
                    int.CreateChecked((long)value * 2); // warning

                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    data[i] = Twice(data[i]);
                }
            }
            """,
            optimizationLevel);
        int line = Array.FindIndex(
            source.Split('\n'),
            l => l.TrimEnd().EndsWith("// warning", StringComparison.Ordinal)) + 1;
        var diagnostic = Assert.Single(diagnostics);
        Assert.StartsWith($"source0.cs({line},", diagnostic, StringComparison.Ordinal);
        Assert.Contains(
            "): warning ILGPU1220: Method 'Twice' calls 'CreateChecked', which uses " +
            "checked arithmetic or conversions",
            diagnostic,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// The warning about checked operations names the helper that uses them,
    /// and unchecked operations and the code of the ILGPU library give no
    /// warning.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public async Task CheckedOperations_WarnInHelpers(
        RoslynOptimizationLevel optimizationLevel)
    {
        const string Kernel = """
            static class K
            {
                static int Add(int a, int b) => {{operation}}; // warning

                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    var view = data.SubView(1, 2);
                    int value = view[i % 2] * 3 + (short)data[i] + (int)(uint)i.X;
                    data[i] = Add(value, (int)(value * 0.5f) + data.IntExtent.X);
                }
            }
            """;
        var (source, diagnostics) = await BuildDiagnosticsAsync(
            Kernel.Replace("{{operation}}", "checked(a + b)"),
            optimizationLevel);
        int line = Array.FindIndex(
            source.Split('\n'),
            l => l.TrimEnd().EndsWith("// warning", StringComparison.Ordinal)) + 1;
        var diagnostic = Assert.Single(diagnostics);
        Assert.StartsWith($"source0.cs({line},", diagnostic, StringComparison.Ordinal);
        Assert.Contains(
            "): warning ILGPU1220: Method 'Add' uses checked arithmetic",
            diagnostic,
            StringComparison.Ordinal);

        (_, diagnostics) = await BuildDiagnosticsAsync(
            Kernel.Replace("{{operation}}", "a + b"),
            optimizationLevel);
        Assert.Empty(diagnostics);
    }

    /// <summary>
    /// Builds the given kernel class <c>K</c> for the CPU and Metal backends and
    /// returns the diagnostics of the build.
    /// </summary>
    private static async Task<(string Source, string[] Diagnostics)>
        BuildDiagnosticsAsync(
        string kernelClass,
        RoslynOptimizationLevel optimizationLevel)
    {
        var (source, compilation, analysis) = AnalyzeBuild(
            kernelClass,
            optimizationLevel);
        var provider = await MainKernelProvider.CreateAsync(
            compilation,
            analysis,
            [
                CompilationHelper.CreateBackend(BackendType.CPU),
                CompilationHelper.CreateBackend(BackendType.Metal),
            ],
            new KernelCompiler(new CompilationProperties()));
        var diagnostics = new string[provider.Diagnostics.Count];
        for (int i = 0; i < diagnostics.Length; ++i)
            diagnostics[i] = provider.Diagnostics[i].ToString();
        return (source, diagnostics);
    }

    /// <summary>
    /// Creates a static method with the given IL code, which returns an int
    /// and takes a pointer to an int.
    /// </summary>
    private static MethodInfo CreateMethod(Action<ILGenerator> emit)
    {
        var type = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName("KernelDiagnosticInvalidIL"),
            AssemblyBuilderAccess.RunAndCollect)
            .DefineDynamicModule("KernelDiagnosticInvalidIL")
            .DefineType("Methods", TypeAttributes.Public);
        var method = type.DefineMethod(
            "Method",
            MethodAttributes.Public | MethodAttributes.Static,
            typeof(int),
            [typeof(int*)]);
        emit(method.GetILGenerator());
        return type.CreateType().GetMethod(method.Name)!;
    }

    /// <summary>
    /// Disassembles a static method with the given invalid IL code and returns
    /// the error.
    /// </summary>
    private static DisassemblerException DisassembleInvalidIL(
        Action<ILGenerator> emit)
    {
        var method = CreateMethod(emit);
        return Assert.Throws<DisassemblerException>(
            () => Disassembler.TryDisassemble(method));
    }

    /// <summary>
    /// Module.ResolveMethod rejects an invalid token with an ArgumentException,
    /// which reports IL code that cannot be disassembled at its instruction.
    /// </summary>
    [Fact]
    public void InvalidToken_ThrowsDisassemblerException()
    {
        var exception = DisassembleInvalidIL(il =>
        {
            il.Emit(OpCodes.Nop);
            // A member reference that the module does not define
            il.Emit(OpCodes.Call, 0x0A00FFFF);
            il.Emit(OpCodes.Ret);
        });
        Assert.Equal(1, exception.ILOffset);
        Assert.IsAssignableFrom<ArgumentException>(exception.InnerException);
    }

    /// <summary>
    /// IL code that ends within the operand of an instruction cannot be
    /// disassembled either.
    /// </summary>
    [Fact]
    public void TruncatedOperand_ThrowsDisassemblerException()
    {
        var exception = DisassembleInvalidIL(il =>
        {
            il.Emit(OpCodes.Nop);
            // ldc.i4 with one of its four operand bytes
            il.Emit(OpCodes.Ldc_I4, (byte)1);
        });
        Assert.Equal(1, exception.ILOffset);
        Assert.Equal("The IL code ends within an instruction", exception.Message);
    }

    /// <summary>
    /// A switch whose number of targets exceeds the remaining IL code ends
    /// within the instruction, which is reported before its targets are
    /// allocated. The number of targets uint.MaxValue failed with an
    /// IndexOutOfRangeException, which is an internal error.
    /// </summary>
    [Fact]
    public void TruncatedSwitch_ThrowsDisassemblerException()
    {
        var exception = DisassembleInvalidIL(il =>
        {
            il.Emit(OpCodes.Nop);
            // switch with uint.MaxValue targets, none of which follow
            il.Emit(OpCodes.Switch, -1);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);
        });
        Assert.Equal(1, exception.ILOffset);
        Assert.Equal("The IL code ends within an instruction", exception.Message);
    }

    /// <summary>
    /// Collects the offsets of an instruction and its prefixes.
    /// </summary>
    private readonly struct CollectOffsets(List<int> offsets)
        : IILInstructionOffsetOperation
    {
        public void Apply(ILInstruction instruction, int offset) =>
            offsets.Add(offset);
    }

    /// <summary>
    /// The prefixes no. and unaligned. take a one-byte operand, which was
    /// disassembled as the next instruction. The offsets of the instruction
    /// include the start of its prefixes, which branches may target.
    /// </summary>
    [Fact]
    public void PrefixOperands_AreSkipped()
    {
        var method = CreateMethod(il =>
        {
            il.Emit(OpCodes.Ldarg_0);
            // no. 1, which has no OpCodes field: its bytes are FE 19 01
            il.Emit(OpCodes.Prefix1);
            il.Emit(OpCodes.Ldc_I4_3);
            il.Emit(OpCodes.Break);
            il.Emit(OpCodes.Unaligned, (byte)1);
            il.Emit(OpCodes.Ldind_I4);
            il.Emit(OpCodes.Ret);
        });
        var disassembled = Disassembler.TryDisassemble(method);
        Assert.NotNull(disassembled);
        Assert.Equal(3, disassembled.Count);
        Assert.Equal(ILInstructionType.Ldarg, disassembled[0].InstructionType);
        Assert.Equal(ILInstructionType.Ldind, disassembled[1].InstructionType);
        Assert.True(disassembled[1].HasFlags(
            ILInstructionFlags.Unchecked | ILInstructionFlags.Unaligned));
        Assert.Equal(ILInstructionType.Ret, disassembled[2].InstructionType);

        var offsets = new List<int>();
        disassembled[1].ForEachOffset(new CollectOffsets(offsets));
        Assert.Equal([7, 4, 1], offsets);
    }

    private const string MissingLibraryName = "KernelDiagnosticMissingLibrary";

    /// <summary>
    /// Returns a reference to a library that the compilation is built against,
    /// but that cannot be loaded when its kernels are compiled.
    /// </summary>
    private static MetadataReference[] GetMissingLibraryReference() =>
        [
            RoslynCompiler.CreateCompilation(
                ["""
                public static class Library
                {
                    public static int Twice(int value) => 2 * value;
                }
                """],
                MissingLibraryName,
                Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary)
                .ToMetadataReference(),
        ];

    /// <summary>
    /// The kernel calls a method of a library that cannot be loaded, so that
    /// its IL code cannot be disassembled: this left the kernel without a body
    /// and the build failed with an InvalidOperationException without a
    /// location. The call is not the first statement, which tells its location
    /// apart from the start of the method.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task UnresolvableCall_FailsBuild(RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    int value = data[i] + 1;
                    data[i] = Library.Twice(value); // error
                }
            }
            """,
            "ILGPU1200",
            "The IL code of 'K.Kern' cannot be compiled: Could not load file or " +
            $"assembly '{MissingLibraryName}",
            optimizationLevel,
            GetMissingLibraryReference());

    /// <summary>
    /// A helper that calls a method of a library that cannot be loaded fails
    /// to disassemble, which is reported once a call to it survives. The
    /// reason is the error of the helper at its location, which was wrapped in
    /// "An internal compiler error has been detected".
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public async Task UnresolvableCallInHelper_FailsBuild(
        RoslynOptimizationLevel optimizationLevel)
    {
        var diagnostic = await AssertBuildErrorAsync(
            """
            static class K
            {
                static int Twice(int value) => Library.Twice(value);

                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    data[i] = Twice(data[i]); // error
                }
            }
            """,
            "ILGPU1200",
            "'K.Kern' calls 'K.Twice', which could not be compiled: The IL code " +
            "of 'K.Twice' cannot be compiled: Could not load file or assembly " +
            $"'{MissingLibraryName}",
            optimizationLevel,
            GetMissingLibraryReference());
        Assert.EndsWith(
            ". in file 'source0.cs', line 7 column 36 to 56",
            diagnostic,
            StringComparison.Ordinal);
    }

    #endregion

    #region Span Lookup Tables (ILGPU1200)

    /// <summary>
    /// Kernels reading lookup tables in spans over constant data, keyed by
    /// name. The C# compiler creates spans of ints with
    /// RuntimeHelpers.CreateSpan and spans of bytes from the address of the
    /// data.
    /// </summary>
    private static readonly Dictionary<string, string> SpanTables = new()
    {
        ["IntCollection"] = """
            ReadOnlySpan<int> table = [1, 2, 3, 4]; // error
            d[i] = table[i & 3];
            """,
        ["ByteArray"] = """
            ReadOnlySpan<byte> table = new byte[] { 1, 2, 3, 4 }; // error
            d[i] = table[i & 3];
            """,
        ["Utf8"] = """
            ReadOnlySpan<byte> table = "abcd"u8; // error
            d[i] = table[i & 3];
            """,
        ["IntProperty"] = """
            d[i] = Table[i & 3]; // error
            """,
    };

    /// <summary>
    /// The kernels of <see cref="SpanTables"/> on the CPU and Metal, from
    /// Debug and Release IL, at every optimization level.
    /// </summary>
    public static TheoryData<
        string,
        BackendType,
        RoslynOptimizationLevel,
        OptimizationLevel> SpanTablesData
    {
        get
        {
            var data = new TheoryData<
                string,
                BackendType,
                RoslynOptimizationLevel,
                OptimizationLevel>();
            foreach (var name in SpanTables.Keys)
            {
                foreach (var backend in new[] { BackendType.CPU, BackendType.Metal })
                {
                    foreach (var il in new[]
                    {
                        RoslynOptimizationLevel.Debug,
                        RoslynOptimizationLevel.Release,
                    })
                    {
                        data.Add(name, backend, il, OptimizationLevel.O0);
                        data.Add(name, backend, il, OptimizationLevel.O1);
                        data.Add(name, backend, il, OptimizationLevel.O2);
                    }
                }
            }
            return data;
        }
    }

    /// <summary>
    /// Lookup tables in spans over constant data failed with errors about type
    /// handles in RuntimeHelpers.CreateSpan for elements larger than a byte,
    /// and about exceptions in the indexer of the span, reported at the
    /// launch, for bytes. They are reported as unsupported at the span.
    /// </summary>
    [Theory]
    [MemberData(nameof(SpanTablesData))]
    public Task SpanTable_FailsBuild(
        string name,
        BackendType backend,
        RoslynOptimizationLevel optimizationLevel,
        OptimizationLevel kernelOptimization) =>
        AssertBuildErrorAsync(
            $$"""
            static class K
            {
                static ReadOnlySpan<int> Table => [1, 2, 3, 4];

                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                {
            {{SpanTables[name]}}
                }
            }
            """,
            "ILGPU1200",
            "Lookup tables in spans over constant data, such as " +
            "'ReadOnlySpan<int> table = [1, 2, 3];' or UTF-8 literals, are not " +
            "supported in kernels. Pass the table to the kernel in an ArrayView " +
            "instead.",
            optimizationLevel,
            backend: backend,
            kernelOptimization: kernelOptimization);

    #endregion

    #region System.Array Parameters (ILGPU1200)

    /// <summary>
    /// Calls of methods with System.Array parameters, keyed by name, with the
    /// method that the error names.
    /// </summary>
    private static readonly Dictionary<string, (string Call, string Method)>
        ArrayParameters = new()
    {
        ["Clear"] = ("Array.Clear(t);", "Array.Clear"),
        ["Copy"] = ("Array.Copy(t, u, 2);", "Array.Copy"),
        ["Helper"] = ("u[0] = LengthOf(t);", "K.LengthOf"),
        ["InlinedHelper"] = ("u[0] = InlinedLengthOf(t);", "K.InlinedLengthOf"),
    };

    /// <summary>
    /// The calls of <see cref="ArrayParameters"/> on the CPU and Metal, from
    /// Debug and Release IL, at every optimization level.
    /// </summary>
    public static TheoryData<
        string,
        BackendType,
        RoslynOptimizationLevel,
        OptimizationLevel> ArrayParameterData
    {
        get
        {
            var data = new TheoryData<
                string,
                BackendType,
                RoslynOptimizationLevel,
                OptimizationLevel>();
            foreach (var name in ArrayParameters.Keys)
            {
                foreach (var backend in new[] { BackendType.CPU, BackendType.Metal })
                {
                    foreach (var il in new[]
                    {
                        RoslynOptimizationLevel.Debug,
                        RoslynOptimizationLevel.Release,
                    })
                    {
                        data.Add(name, backend, il, OptimizationLevel.O0);
                        data.Add(name, backend, il, OptimizationLevel.O1);
                        data.Add(name, backend, il, OptimizationLevel.O2);
                    }
                }
            }
            return data;
        }
    }

    /// <summary>
    /// Methods with System.Array parameters, such as Array.Clear, Array.Copy
    /// and helpers reading the Length of the array, failed with internal
    /// compiler errors while converting the arrays. They are reported as
    /// unsupported at the call, whether the helper is inlined or not. Only
    /// intrinsics, such as RuntimeHelpers.InitializeArray, take the arrays.
    /// </summary>
    [Theory]
    [MemberData(nameof(ArrayParameterData))]
    public Task ArrayParameter_FailsBuild(
        string name,
        BackendType backend,
        RoslynOptimizationLevel optimizationLevel,
        OptimizationLevel kernelOptimization) =>
        AssertBuildErrorAsync(
            $$"""
            using System.Runtime.CompilerServices;
            static class K
            {
                [MethodImpl(MethodImplOptions.NoInlining)]
                static int LengthOf(Array a) => a.Length;

                static int InlinedLengthOf(Array a) => a.Length;

                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                {
                    int[] t = new int[4];
                    int[] u = new int[4];
                    t[1] = d[i];
                    {{ArrayParameters[name].Call}} // error
                    d[i] = t[1] + u[0] + u[1];
                }
            }
            """,
            "ILGPU1200",
            $"Cannot call '{ArrayParameters[name].Method}', which takes an array " +
            "as a System.Array parameter: kernels do not support System.Array " +
            "objects. Use a typed array, such as int[], or pass the data to the " +
            "kernel in an ArrayView instead.",
            optimizationLevel,
            backend: backend,
            kernelOptimization: kernelOptimization);

    /// <summary>
    /// The CPU and Metal, from Debug and Release IL, at every optimization level.
    /// </summary>
    public static TheoryData<
        BackendType,
        RoslynOptimizationLevel,
        OptimizationLevel> MultiDimensionalArrayInitializerData
    {
        get
        {
            var data = new TheoryData<
                BackendType,
                RoslynOptimizationLevel,
                OptimizationLevel>();
            foreach (var backend in new[] { BackendType.CPU, BackendType.Metal })
            {
                foreach (var il in new[]
                {
                    RoslynOptimizationLevel.Debug,
                    RoslynOptimizationLevel.Release,
                })
                {
                    data.Add(backend, il, OptimizationLevel.O0);
                    data.Add(backend, il, OptimizationLevel.O1);
                    data.Add(backend, il, OptimizationLevel.O2);
                }
            }
            return data;
        }
    }

    /// <summary>
    /// The initializer of a multi-dimensional array is copied from constant data
    /// like the one of a one-dimensional array, but is not supported. It is
    /// reported at the declaration instead of failing with an internal compiler
    /// error.
    /// </summary>
    [Theory]
    [MemberData(nameof(MultiDimensionalArrayInitializerData))]
    public Task MultiDimensionalArrayInitializer_FailsBuild(
        BackendType backend,
        RoslynOptimizationLevel optimizationLevel,
        OptimizationLevel kernelOptimization) =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                {
                    int[,] t = new int[2, 2] { { 1, 2 }, { 3, 4 } }; // error
                    d[i] = t[1, 0];
                }
            }
            """,
            "ILGPU1200",
            "Array initializers of multi-dimensional arrays and of arrays created " +
            "outside the initializing method are not supported in kernels. Use a " +
            "one-dimensional array with an initializer instead.",
            optimizationLevel,
            backend: backend,
            kernelOptimization: kernelOptimization);

    /// <summary>
    /// RuntimeHelpers.InitializeArray initializes only one-dimensional arrays
    /// created in the same method, as the C# compiler emits it. Other arrays,
    /// such as the null array, are reported as unsupported instead of failing
    /// with an internal compiler error.
    /// </summary>
    [Fact]
    public void InitializeArrayOfOtherArray_IsUnsupported()
    {
        var type = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName("KernelDiagnosticInitializeArray"),
            AssemblyBuilderAccess.RunAndCollect)
            .DefineDynamicModule("KernelDiagnosticInitializeArray")
            .DefineType("Methods", TypeAttributes.Public);
        var data = type.DefineInitializedData(
            "Data",
            [1, 0, 0, 0, 2, 0, 0, 0],
            FieldAttributes.Private | FieldAttributes.Static);
        var builder = type.DefineMethod(
            "Method",
            MethodAttributes.Public | MethodAttributes.Static,
            typeof(int),
            [typeof(int)]);
        var il = builder.GetILGenerator();
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ldtoken, data);
        il.Emit(
            OpCodes.Call,
            typeof(RuntimeHelpers).GetMethod(nameof(RuntimeHelpers.InitializeArray))!);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ret);
        var method = type.CreateType().GetMethod(builder.Name)!;

        using var helper = new CompilationHelper(BackendType.CPU);
        var exception = Assert.Throws<InternalCompilerException>(() =>
            helper.CompileToModule(method));
        var notSupported = Assert.IsType<NotSupportedException>(
            exception.InnerException);
        Assert.StartsWith(
            "Array initializers of multi-dimensional arrays and of arrays created " +
            "outside the initializing method are not supported in kernels.",
            notSupported.Message,
            StringComparison.Ordinal);
    }

    #endregion

    #region Spans over Arrays (ILGPU1200)

    /// <summary>
    /// Kernels creating spans or references from arrays, keyed by name, with
    /// the method that the error names.
    /// </summary>
    private static readonly Dictionary<string, (string Body, string Message)>
        ArraySpans = new()
    {
        ["Conversion"] = (
            """
            ReadOnlySpan<int> span = values; // error
            d[i] = span.Length;
            """,
            "'ReadOnlySpan<Int32>.op_Implicit' creates a span"),
        ["Constructor"] = (
            """
            var span = new Span<int>(values); // error
            d[i] = span[2];
            """,
            "'Span<Int32>..ctor' creates a span"),
        ["AsSpan"] = (
            """
            d[i] = values.AsSpan(1, 2)[0]; // error
            """,
            "'MemoryExtensions.AsSpan<Int32>' creates a span"),
        ["DataReference"] = (
            """
            ref int first = ref MemoryMarshal.GetArrayDataReference(values); // error
            d[i] = first;
            """,
            "'MemoryMarshal.GetArrayDataReference<Int32>' creates a span"),
        ["Helper"] = (
            """
            d[i] = Length(values); // error
            """,
            "'ReadOnlySpan<Int32>.op_Implicit' creates a span"),
        ["Fill"] = (
            """
            Array.Fill(values, 3); // error
            d[i] = values[i & 3];
            """,
            "'K.Kern' calls 'Array.Fill<Int32>', which could not be compiled: " +
            "Spans over arrays are not supported in kernels: 'Span<Int32>..ctor' " +
            "creates a span"),
    };

    /// <summary>
    /// The kernels of <see cref="ArraySpans"/> on the CPU and Metal, from Debug
    /// and Release IL, at every optimization level.
    /// </summary>
    public static TheoryData<
        string,
        BackendType,
        RoslynOptimizationLevel,
        OptimizationLevel> ArraySpansData
    {
        get
        {
            var data = new TheoryData<
                string,
                BackendType,
                RoslynOptimizationLevel,
                OptimizationLevel>();
            foreach (var name in ArraySpans.Keys)
            {
                foreach (var backend in new[] { BackendType.CPU, BackendType.Metal })
                {
                    foreach (var il in new[]
                    {
                        RoslynOptimizationLevel.Debug,
                        RoslynOptimizationLevel.Release,
                    })
                    {
                        data.Add(name, backend, il, OptimizationLevel.O0);
                        data.Add(name, backend, il, OptimizationLevel.O1);
                        data.Add(name, backend, il, OptimizationLevel.O2);
                    }
                }
            }
            return data;
        }
    }

    /// <summary>
    /// Spans over arrays reached the first element through
    /// MemoryMarshal.GetArrayDataReference, whose library body calls itself:
    /// the program crashed with a stack overflow on the CPU, Metal reported
    /// recursion at the launch, and indexers and other members failed on
    /// exceptions reported at the launch. They are reported as unsupported
    /// where the span is created.
    /// </summary>
    [Theory]
    [MemberData(nameof(ArraySpansData))]
    public Task ArraySpan_FailsBuild(
        string name,
        BackendType backend,
        RoslynOptimizationLevel optimizationLevel,
        OptimizationLevel kernelOptimization) =>
        AssertBuildErrorAsync(
            $$"""
            using System.Runtime.InteropServices;
            static class K
            {
                static int Length(ReadOnlySpan<int> span) => span.Length;

                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                {
                    int[] values = new int[4];
                    values[2] = d[i];
            {{ArraySpans[name].Body}}
                }
            }
            """,
            "ILGPU1200",
            ArraySpans[name].Message,
            optimizationLevel,
            backend: backend,
            kernelOptimization: kernelOptimization);

    #endregion

    #region Integers Converted to Pointers (ILGPU1215)

    // Integers are traced through phis, as the addresses they hold remain the
    // addresses of local or shared memory
    [Theory]
    [InlineData(BackendType.Metal, OptimizationLevel.O0)]
    [InlineData(BackendType.Metal, OptimizationLevel.O1)]
    [InlineData(BackendType.Metal, OptimizationLevel.O2)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O0)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O1)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O2)]
    public void LocalAddressLoop_WithoutGenericPointers_Reports1215(
        BackendType backend,
        OptimizationLevel level) =>
        AssertDiagnostic(
            Generate(nameof(Kernels.LocalAddressLoopKernel), backend, level),
            "ILGPU1215",
            "Method 'Kernels.LocalAddressLoopKernel' converts an integer that " +
            "holds the address of local memory to a pointer",
            "LocalAddressLoop");

    [Theory]
    [InlineData(BackendType.Metal, OptimizationLevel.O0)]
    [InlineData(BackendType.Metal, OptimizationLevel.O1)]
    [InlineData(BackendType.Metal, OptimizationLevel.O2)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O0)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O1)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O2)]
    public void LocalAddressSelect_WithoutGenericPointers_Reports1215(
        BackendType backend,
        OptimizationLevel level) =>
        AssertDiagnostic(
            Generate(nameof(Kernels.LocalAddressSelectKernel), backend, level),
            "ILGPU1215",
            "Method 'Kernels.LocalAddressSelectKernel' converts an integer that " +
            "holds the address of local memory to a pointer",
            "LocalAddressSelect");

    [Theory]
    [InlineData(BackendType.Metal, OptimizationLevel.O0)]
    [InlineData(BackendType.Metal, OptimizationLevel.O1)]
    [InlineData(BackendType.Metal, OptimizationLevel.O2)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O0)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O1)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O2)]
    public void SharedAddressSelect_WithoutGenericPointers_Reports1215(
        BackendType backend,
        OptimizationLevel level) =>
        AssertDiagnostic(
            Generate(nameof(Kernels.SharedAddressSelectKernel), backend, level),
            "ILGPU1215",
            "Method 'Kernels.SharedAddressSelectKernel' converts an integer that " +
            "holds the address of shared memory to a pointer",
            "SharedAddressSelect");

    // Helper parameters hold the arguments of their calls
    [Theory]
    [InlineData(BackendType.Metal, OptimizationLevel.O0)]
    [InlineData(BackendType.Metal, OptimizationLevel.O1)]
    [InlineData(BackendType.Metal, OptimizationLevel.O2)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O0)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O1)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O2)]
    public void LocalAddressHelper_WithoutGenericPointers_Reports1215(
        BackendType backend,
        OptimizationLevel level) =>
        AssertDiagnostic(
            Generate(nameof(Kernels.LocalAddressHelperKernel), backend, level),
            "ILGPU1215",
            "Method 'Kernels.WriteAt' converts an integer that holds the " +
            "address of local memory to a pointer",
            "LocalAddressHelper");

    // Helper results hold the values they return
    [Theory]
    [InlineData(BackendType.Metal, OptimizationLevel.O0)]
    [InlineData(BackendType.Metal, OptimizationLevel.O1)]
    [InlineData(BackendType.Metal, OptimizationLevel.O2)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O0)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O1)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O2)]
    public void LocalAddressReturn_WithoutGenericPointers_Reports1215(
        BackendType backend,
        OptimizationLevel level) =>
        AssertDiagnostic(
            Generate(nameof(Kernels.LocalAddressReturnKernel), backend, level),
            "ILGPU1215",
            "Method 'Kernels.LocalAddressReturnKernel' converts an integer that " +
            "holds the address of local memory to a pointer",
            "LocalAddressReturn");

    // Integers are traced through the native integers they were converted
    // from, such as a native integer selected from two local addresses and
    // aligned, through fields of structures, through native integers moved by
    // an offset that holds the address, and through pointers of unknown origin
    // moved by such an offset
    [Theory]
    [InlineData(
        nameof(Kernels.LocalAddressAlignedSelectKernel),
        "Kernels.LocalAddressAlignedSelectKernel",
        "local",
        "LocalAddressAlignedSelect")]
    [InlineData(
        nameof(Kernels.SharedAddressAlignedHelperKernel),
        "Kernels.WriteAligned",
        "shared",
        "SharedAddressAlignedHelper")]
    [InlineData(
        nameof(Kernels.LocalAddressOffsetKernel),
        "Kernels.LocalAddressOffsetKernel",
        "local",
        "LocalAddressOffset")]
    [InlineData(
        nameof(Kernels.LoadedPointerLocalOffsetKernel),
        "Kernels.LoadedPointerLocalOffsetKernel",
        "local",
        "LoadedPointerLocalOffset")]
    public void TracedLocalAddress_WithoutGenericPointers_Reports1215(
        string kernelName,
        string methodName,
        string space,
        string marker)
    {
        foreach (var backend in new[] { BackendType.Metal, BackendType.OpenCL })
        {
            foreach (var level in new[]
            {
                OptimizationLevel.O0,
                OptimizationLevel.O1,
                OptimizationLevel.O2,
            })
            {
                AssertDiagnostic(
                    Generate(kernelName, backend, level),
                    "ILGPU1215",
                    $"Method '{methodName}' converts an integer that holds the " +
                    $"address of {space} memory to a pointer, which {backend} " +
                    "does not support",
                    marker);
            }
        }
    }

    // Stored native integers are not traced, as integers loaded from memory
    // are assumed to hold global addresses
    [Theory]
    [InlineData(BackendType.Metal, OptimizationLevel.O0)]
    [InlineData(BackendType.Metal, OptimizationLevel.O1)]
    [InlineData(BackendType.Metal, OptimizationLevel.O2)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O0)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O1)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O2)]
    public void LocalOffsetStore_WithoutGenericPointers_GeneratesCode(
        BackendType backend,
        OptimizationLevel level)
    {
        using var helper = new CompilationHelper(backend);
        var result = helper.GenerateBackendCode(
            GetKernel(nameof(Kernels.LocalOffsetStoreKernel)),
            backend,
            new CompilationProperties(OptimizationLevel: level));
        Assert.False(string.IsNullOrWhiteSpace(result.SourceCode));
    }

    // Native integers that are never converted back to addresses, such as the
    // distance of two local or shared addresses, are integers, also in fields of
    // structures, returned from helpers or added to global addresses
    public static TheoryData<string> AddressDistanceKernels() =>
        new(
            nameof(Kernels.LocalOffsetSelectKernel),
            nameof(Kernels.LocalOffsetHelperKernel),
            nameof(Kernels.LocalOffsetLoopKernel),
            nameof(Kernels.SharedOffsetIndexKernel),
            nameof(Kernels.LocalOffsetReturnKernel),
            nameof(Kernels.LocalOffsetFieldKernel),
            nameof(Kernels.GlobalAddressFieldKernel),
            nameof(Kernels.GlobalFieldAddressKernel),
            nameof(Kernels.GlobalBytesPlusDistanceKernel),
            nameof(Kernels.LocalAddressRoundTripKernel),
            nameof(Kernels.LocalAddressFieldKernel));

    [SkippableTheory]
    [Trait("Backend", "Metal")]
    [MemberData(nameof(AddressDistanceKernels))]
    public Task Metal_AddressDistance_WithoutGenericPointers_Compiles(
        string kernelName) =>
        AssertCompilesNativelyAtEveryLevelAsync(kernelName, BackendType.Metal);

    [SkippableTheory]
    [Trait("Backend", "OpenCL")]
    [MemberData(nameof(AddressDistanceKernels))]
    public Task OpenCL_AddressDistance_WithoutGenericPointers_Compiles(
        string kernelName) =>
        AssertCompilesNativelyAtEveryLevelAsync(kernelName, BackendType.OpenCL);

    // The build reports the loop of Release IL at its line
    [Fact]
    public Task LocalAddressLoop_InReleaseBuild_FailsBuild() =>
        AssertBuildErrorAsync(
            """
            static class K
            {
                public static unsafe void Kern(
                    Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    int value = 0;
                    long address = (long)&value;
                    for (int k = 0; k < data[i]; ++k)
                        address += 4;
                    *(int*)address = data[i]; // error
                    data[i] = value;
                }
            }
            """,
            "ILGPU1215",
            "Method 'K.Kern' converts an integer that holds the address of " +
            "local memory to a pointer, which Metal does not support",
            backend: BackendType.Metal);

    // Generic pointers keep the address space of any address
    [SkippableFact]
    [Trait("Backend", "Cuda")]
    public Task Cuda_LocalAddressRoundTrip_WithGenericPointers_Compiles() =>
        AssertCompilesNativelyAsync(
            nameof(Kernels.LocalAddressRoundTripKernel),
            BackendType.Cuda);

    [SkippableFact]
    [Trait("Backend", "ROCm")]
    public Task ROCm_LocalAddressRoundTrip_WithGenericPointers_Compiles() =>
        AssertCompilesNativelyAsync(
            nameof(Kernels.LocalAddressRoundTripKernel),
            BackendType.ROCm);

    #endregion

    #region Pointers Compared Across Address Spaces (ILGPU1216)

    // Without generic pointers, addresses in different address spaces can be
    // equal
    [Theory]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.OpenCL)]
    public void MixedSpaceCompare_WithoutGenericPointers_Reports1216(
        BackendType backend) =>
        AssertDiagnostic(
            Generate(nameof(Kernels.MixedSpaceCompareKernel), backend),
            "ILGPU1216",
            "Method 'Kernels.MixedSpaceCompareKernel' compares a pointer to local " +
            $"memory with a pointer to global memory, which {backend} does not " +
            "support",
            "MixedSpaceCompare");

    // Pointers of unknown origin, such as pointers loaded from memory, are
    // treated as pointers to global memory
    [Theory]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.OpenCL)]
    public void LoadedPointerCompare_WithoutGenericPointers_Reports1216(
        BackendType backend) =>
        AssertDiagnostic(
            Generate(nameof(Kernels.LoadedPointerCompareKernel), backend),
            "ILGPU1216",
            "Method 'Kernels.LoadedPointerCompareKernel' compares a pointer to " +
            "global memory with a pointer to local memory, which " +
            $"{backend} does not support",
            "LoadedPointerCompare");

    // An integer holding the address of a local converted back to a pointer
    // is that pointer again, a pointer to local memory, not a pointer of
    // unknown origin: its comparison with the address of another local is not
    // rejected
    [SkippableFact]
    [Trait("Backend", "Metal")]
    public Task Metal_LocalAddressOnlyCompare_WithoutGenericPointers_Compiles() =>
        AssertCompilesNativelyAtEveryLevelAsync(
            nameof(Kernels.LocalAddressOnlyCompareKernel),
            BackendType.Metal);

    [SkippableFact]
    [Trait("Backend", "OpenCL")]
    public Task OpenCL_LocalAddressOnlyCompare_WithoutGenericPointers_Compiles() =>
        AssertCompilesNativelyAtEveryLevelAsync(
            nameof(Kernels.LocalAddressOnlyCompareKernel),
            BackendType.OpenCL);

    // Generic pointers compare the addresses of all address spaces
    [SkippableFact]
    [Trait("Backend", "Cuda")]
    public Task Cuda_MixedSpaceCompare_WithGenericPointers_Compiles() =>
        AssertCompilesNativelyAsync(
            nameof(Kernels.MixedSpaceCompareKernel),
            BackendType.Cuda);

    [SkippableFact]
    [Trait("Backend", "ROCm")]
    public Task ROCm_MixedSpaceCompare_WithGenericPointers_Compiles() =>
        AssertCompilesNativelyAsync(
            nameof(Kernels.MixedSpaceCompareKernel),
            BackendType.ROCm);

    /// <summary>
    /// Compiles the given kernel with the native compiler of the backend.
    /// </summary>
    private static async Task AssertCompilesNativelyAsync(
        string kernelName,
        BackendType backend)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(backend),
            $"Native compiler for {backend} is not available");
        using var helper = new CompilationHelper(backend);
        var result = await AssertionRecorder.RunAsync(() =>
            helper.CompileToNativeAsync(GetKernel(kernelName), backend));
        Assert.NotNull(result);
        Assert.True(result!.Success, result.StdErr);
    }

    /// <summary>
    /// Compiles the given kernel with the native compiler of the backend at
    /// every optimization level.
    /// </summary>
    private static async Task AssertCompilesNativelyAtEveryLevelAsync(
        string kernelName,
        BackendType backend)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(backend),
            $"Native compiler for {backend} is not available");
        using var helper = new CompilationHelper(backend);
        foreach (var level in new[]
        {
            OptimizationLevel.O0,
            OptimizationLevel.O1,
            OptimizationLevel.O2,
        })
        {
            var result = await AssertionRecorder.RunAsync(() =>
                helper.CompileToNativeAsync(
                    GetKernel(kernelName),
                    backend,
                    new CompilationProperties(OptimizationLevel: level)));
            Assert.NotNull(result);
            Assert.True(result!.Success, $"{level}: {result.StdErr}");
        }
    }

    #endregion

    #region Dynamically Sized Arrays and stackalloc (ILGPU1200)

    /// <summary>
    /// The CPU and Metal backends with Debug and Release IL at the optimization
    /// levels O0 to O2.
    /// </summary>
    public static TheoryData<BackendType, RoslynOptimizationLevel, OptimizationLevel>
        BuildConfigurations
    {
        get
        {
            var data = new TheoryData<
                BackendType,
                RoslynOptimizationLevel,
                OptimizationLevel>();
            foreach (var backend in new[] { BackendType.CPU, BackendType.Metal })
            {
                foreach (var optimizationLevel in new[]
                {
                    RoslynOptimizationLevel.Debug,
                    RoslynOptimizationLevel.Release,
                })
                {
                    data.Add(backend, optimizationLevel, OptimizationLevel.O0);
                    data.Add(backend, optimizationLevel, OptimizationLevel.O1);
                    data.Add(backend, optimizationLevel, OptimizationLevel.O2);
                }
            }
            return data;
        }
    }

    /// <summary>
    /// Builds the given kernel class <c>K</c> like
    /// <see cref="AssertBuildErrorAsync"/> for the given backend at the given
    /// optimization level.
    /// </summary>
    private static async Task<string> AssertBuildErrorAtLevelAsync(
        string kernelClass,
        string message,
        RoslynOptimizationLevel optimizationLevel,
        BackendType backend,
        OptimizationLevel level)
    {
        var (source, compilation, analysis) = AnalyzeBuild(
            kernelClass,
            optimizationLevel);
        var exception = await Assert.ThrowsAsync<KernelDiagnosticException>(() =>
            MainKernelProvider.CreateAsync(
                compilation,
                analysis,
                [CompilationHelper.CreateBackend(backend)],
                new KernelCompiler(
                    new CompilationProperties(OptimizationLevel: level))));
        int line = Array.FindIndex(
            source.Split('\n'),
            l => l.TrimEnd().EndsWith("// error", StringComparison.Ordinal)) + 1;
        Assert.True(line > 0, "Marker '// error' not found");
        var diagnostic = exception.Diagnostic.ToString();
        Assert.StartsWith($"source0.cs({line},", diagnostic, StringComparison.Ordinal);
        Assert.Contains("): error ILGPU1200: ", diagnostic, StringComparison.Ordinal);
        Assert.Contains(message, diagnostic, StringComparison.Ordinal);
        return diagnostic;
    }

    /// <summary>
    /// The message for arrays whose length is not a compile-time constant,
    /// after the name of the method.
    /// </summary>
    private const string NonConstantArrayLengthMessage =
        "allocates an array whose length is not a compile-time constant. Local " +
        "arrays need a length that is a constant when the method is compiled, " +
        "before inlining";

    /// <summary>
    /// The replacement that the messages for arrays whose length is not a
    /// compile-time constant and for stackalloc recommend.
    /// </summary>
    private const string LocalMemoryAdvice =
        "Group.GetLocalMemoryPerThread<T>(int)";

    /// <summary>
    /// An array whose length was not a compile-time constant had no back buffer:
    /// the build failed with an internal compiler error (an
    /// ArgumentNullException) at every optimization level.
    /// </summary>
    [Theory]
    [MemberData(nameof(BuildConfigurations))]
    public async Task NonConstantArrayLength_FailsBuild(
        BackendType backend,
        RoslynOptimizationLevel optimizationLevel,
        OptimizationLevel level)
    {
        var diagnostic = await AssertBuildErrorAtLevelAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                {
                    var a = new int[d.IntLength]; // error
                    a[0] = i;
                    d[i] = a[0] + a.Length;
                }
            }
            """,
            "Method 'Kern' " + NonConstantArrayLengthMessage,
            optimizationLevel,
            backend,
            level);
        Assert.Contains("ArrayView parameter", diagnostic, StringComparison.Ordinal);
        Assert.Contains(LocalMemoryAdvice, diagnostic, StringComparison.Ordinal);
        Assert.DoesNotContain("GetSharedMemory", diagnostic, StringComparison.Ordinal);
    }

    /// <summary>
    /// Lengths computed from the index or merged from branches, arrays of
    /// structures, of arrays and of two dimensions are rejected likewise, and so
    /// are lengths that become constants only after inlining, such as the length
    /// of another array or the result of a helper method.
    /// </summary>
    [Theory]
    [InlineData("var a = new int[i + 1]; // error", "a[0]")]
    [InlineData("int n = i > 1 ? 4 : 8; var a = new int[n]; // error", "a[0]")]
    [InlineData("var a = new Pair[d.IntLength]; // error", "a[0].X")]
    [InlineData("var a = new int[d.IntLength][]; // error", "a.Length")]
    [InlineData("var a = new int[d.IntLength, 2]; // error", "a[0, 1]")]
    [InlineData("var t = new int[4]; var a = new int[t.Length]; // error", "a[0]")]
    [InlineData("static int N() => 4; var a = new int[N()]; // error", "a[0]")]
    public async Task NonConstantArrayLengthVariants_FailBuild(
        string allocation,
        string value)
    {
        foreach (var optimizationLevel in new[]
        {
            RoslynOptimizationLevel.Debug,
            RoslynOptimizationLevel.Release,
        })
        {
            await AssertBuildErrorAtLevelAsync(
                $$"""
                struct Pair { public int X; public float Y; }
                static class K
                {
                    public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                    {
                        {{allocation}}
                        d[i] = {{value}};
                    }
                }
                """,
                "Method 'Kern' " + NonConstantArrayLengthMessage,
                optimizationLevel,
                BackendType.CPU,
                OptimizationLevel.O1);
        }
    }

    /// <summary>
    /// A helper is compiled before it is inlined: the length of its array is a
    /// parameter even if every call passes a constant, and the call is rejected
    /// at every optimization level.
    /// </summary>
    [Theory]
    [MemberData(nameof(BuildConfigurations))]
    public Task ArrayLengthFromHelperParameter_FailsBuild(
        BackendType backend,
        RoslynOptimizationLevel optimizationLevel,
        OptimizationLevel level) =>
        AssertBuildErrorAtLevelAsync(
            """
            static class K
            {
                static int Sum(int n, int k)
                {
                    var a = new int[n];
                    a[k & 3] = 1;
                    return a[0] + a.Length;
                }

                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d) =>
                    d[i] = Sum(4, i); // error
            }
            """,
            "'K.Kern' calls 'K.Sum', which could not be compiled: Method 'Sum' " +
            NonConstantArrayLengthMessage,
            optimizationLevel,
            backend,
            level);

    /// <summary>
    /// Lengths that are constants when the method is compiled build at every
    /// optimization level: literals, const locals, locals stored once, static
    /// readonly fields, static properties of type arguments and the sizes of
    /// type arguments.
    /// </summary>
    [Theory]
    [MemberData(nameof(BuildConfigurations))]
    public async Task ConstantArrayLengths_Build(
        BackendType backend,
        RoslynOptimizationLevel optimizationLevel,
        OptimizationLevel level)
    {
        var (_, compilation, analysis) = AnalyzeBuild(
            """
            using System.Runtime.CompilerServices;
            interface ISize { static abstract int Size { get; } }
            struct Four : ISize { public static int Size => 4; }
            static class K
            {
                static readonly int Length = 4;

                static int Sum<T>(int k) where T : ISize
                {
                    var a = new int[T.Size];
                    a[k & 3] = 1;
                    return a[0] + a.Length;
                }

                static int Bytes<T>(int k) where T : unmanaged
                {
                    var a = new int[Unsafe.SizeOf<T>()];
                    a[k & 3] = 1;
                    return a[0] + a.Length;
                }

                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                {
                    const int c = 4;
                    int n = 4;
                    var a = new int[4];
                    var b = new int[c];
                    var e = new int[n];
                    var f = new int[Length];
                    a[i & 3] = 1;
                    b[i & 3] = 2;
                    e[i & 3] = 3;
                    f[i & 3] = 4;
                    d[i] = a[0] + b[0] + e[0] + f[0] + Sum<Four>(i) + Bytes<int>(i);
                }
            }
            """,
            optimizationLevel);
        await MainKernelProvider.CreateAsync(
            compilation,
            analysis,
            [CompilationHelper.CreateBackend(backend)],
            new KernelCompiler(new CompilationProperties(OptimizationLevel: level)));
    }

    /// <summary>
    /// The uses of stackalloc in kernels: in unsafe code and for spans, of
    /// constant and other lengths, and with initializers.
    /// </summary>
    private static readonly Dictionary<string, string> Stackallocs = new()
    {
        ["Pointer"] = "int* p = stackalloc int[4]; // error",
        ["PointerOfLength"] = "int* p = stackalloc int[d.IntLength]; // error",
        ["PointerWithInitializer"] = "int* p = stackalloc int[] { 1, 2 }; // error",
        ["Span"] = "Span<int> p = stackalloc int[4]; // error",
        ["SpanOfLength"] = "Span<int> p = stackalloc int[d.IntLength]; // error",
        ["SpanWithInitializer"] = "Span<int> p = stackalloc int[] { 1, 2 }; // error",
    };

    /// <summary>
    /// The uses of <see cref="Stackallocs"/> on the CPU and Metal.
    /// </summary>
    public static TheoryData<string, BackendType, RoslynOptimizationLevel>
        StackallocData
    {
        get
        {
            var data = new TheoryData<string, BackendType, RoslynOptimizationLevel>();
            foreach (var name in Stackallocs.Keys)
            {
                foreach (var backend in new[] { BackendType.CPU, BackendType.Metal })
                {
                    data.Add(name, backend, RoslynOptimizationLevel.Debug);
                    data.Add(name, backend, RoslynOptimizationLevel.Release);
                }
            }
            return data;
        }
    }

    /// <summary>
    /// stackalloc was rejected as the unsupported instruction Localloc, without
    /// advice.
    /// </summary>
    [Theory]
    [MemberData(nameof(StackallocData))]
    public async Task Stackalloc_FailsBuild(
        string name,
        BackendType backend,
        RoslynOptimizationLevel optimizationLevel)
    {
        var diagnostic = await AssertBuildErrorAsync(
            $$"""
            static unsafe class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                {
                    {{Stackallocs[name]}}
                    p[i & 1] = i;
                    d[i] = p[0];
                }
            }
            """,
            "ILGPU1200",
            "stackalloc is not supported in kernels ('Kern')",
            optimizationLevel,
            backend: backend);
        Assert.Contains("a local array", diagnostic, StringComparison.Ordinal);
        Assert.Contains("not through a Span", diagnostic, StringComparison.Ordinal);
        Assert.Contains(LocalMemoryAdvice, diagnostic, StringComparison.Ordinal);
    }

    /// <summary>
    /// The replacement that the messages recommend builds at every optimization
    /// level: per-thread local memory whose length is a constant, also in a
    /// helper whose length becomes a constant only after inlining.
    /// </summary>
    [Theory]
    [MemberData(nameof(BuildConfigurations))]
    public async Task LocalMemoryPerThreadOfConstantLength_Builds(
        BackendType backend,
        RoslynOptimizationLevel optimizationLevel,
        OptimizationLevel level)
    {
        var (_, compilation, analysis) = AnalyzeBuild(
            """
            static class K
            {
                static int Sum(int n, int k)
                {
                    var a = Group.GetLocalMemoryPerThread<int>(n);
                    a[k & 3] = 1;
                    return a[0] + a.IntLength;
                }

                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                {
                    var p = Group.GetLocalMemoryPerThread<int>(4);
                    p[i & 3] = i;
                    d[i] = p[0] + Sum(4, i);
                }
            }
            """,
            optimizationLevel);
        await MainKernelProvider.CreateAsync(
            compilation,
            analysis,
            [CompilationHelper.CreateBackend(backend)],
            new KernelCompiler(new CompilationProperties(OptimizationLevel: level)));
    }

    #endregion

    #region Shared Memory Per Thread Over the Static Limit (ILGPU1217)

    // The group size launched is not known when compiling, so that shared
    // memory per thread is sized for the largest group
    [Theory]
    [InlineData(BackendType.Metal, "PerThread40KB", 40960, 32768)]
    [InlineData(BackendType.Cuda, "PerThread64KB", 65536, 49152)]
    [InlineData(BackendType.Metal, "PerThread64KB", 65536, 32768)]
    [InlineData(BackendType.ROCm, "PerThread128KB", 131072, 65536)]
    public void SharedMemoryPerThread_OverStaticLimit_Reports1217(
        BackendType backend,
        string marker,
        int numBytes,
        int maxBytes) =>
        AssertDiagnostic(
            Generate($"Shared{marker}Kernel", backend),
            "ILGPU1217",
            $"which is {numBytes} bytes for the largest group of 1024 threads, but " +
            $"{backend} supports at most {maxBytes} bytes of static shared memory",
            marker);

    [Theory]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    public void SharedMemoryPerThread_WithinStaticLimit_Compiles(
        BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var source = helper.GenerateBackendCode(
            GetKernel(nameof(Kernels.SharedPerThread32KBKernel)),
            backend).SourceCode;
        Assert.Matches(@"\blong global_\d+\[4096\]", source);
    }

    // The limit is the static shared memory of the whole kernel, not of one allocation
    [Theory]
    [InlineData("SharedTwoPerThreadKernel", "TotalTwoPerThread", 65536)]
    [InlineData("SharedPerThreadAndFixedKernel", "TotalFixed", 57344)]
    public void SharedMemory_TotalOverStaticLimit_Reports1217(
        string kernel,
        string marker,
        int numBytes) =>
        AssertDiagnostic(
            Generate(kernel, BackendType.Cuda),
            "ILGPU1217",
            $"allocates {numBytes} bytes in total",
            marker);

    // Shared memory per warp is sized for the warps of the largest group
    [Fact]
    public void SharedMemoryPerWarp_OverStaticLimit_Reports1217() =>
        AssertDiagnostic(
            Generate(nameof(Kernels.SharedPerWarpKernel), BackendType.Metal),
            "ILGPU1217",
            "supports at most 32768 bytes of static shared memory",
            "PerWarp64KB");

    // OpenCL has no static limit, and 40 KB per thread fits Cuda and ROCm
    [Theory]
    [InlineData(BackendType.OpenCL, nameof(Kernels.SharedPerThread128KBKernel))]
    [InlineData(BackendType.Cuda, nameof(Kernels.SharedPerThread40KBKernel))]
    [InlineData(BackendType.ROCm, nameof(Kernels.SharedPerThread40KBKernel))]
    public void SharedMemory_WithoutLimitOrWithinIt_Compiles(
        BackendType backend,
        string kernel)
    {
        using var helper = new CompilationHelper(backend);
        var source = helper.GenerateBackendCode(GetKernel(kernel), backend).SourceCode;
        Assert.NotEmpty(source);
    }

    // The number of elements of an allocation is an int
    [Theory]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.Cuda)]
    public void SharedMemoryPerThread_ElementCountOverflow_Reports1217(
        BackendType backend) =>
        AssertDiagnostic(
            Generate(nameof(Kernels.SharedPerThreadOverflowKernel), backend),
            "ILGPU1217",
            "allocates 3000000 elements for each of the 1024 threads or warps of " +
            "the largest group, which is more than the 2147483647 elements",
            "Overflow");

    #endregion

    #region Compare-Exchange Operations of Atomic.MakeAtomic (ILGPU1200)

    /// <summary>
    /// Returns the start of the error for a compare-exchange operation of
    /// Atomic.MakeAtomic that is not Atomic.CompareExchange.
    /// </summary>
    /// <param name="operation">The operation, as the error names it.</param>
    private static string MakeAtomicCompareExchangeMessage(string operation) =>
        $"The compare-exchange operation of Atomic.MakeAtomic, {operation}, is not " +
        "supported. Atomic.MakeAtomic supports only Atomic.CompareExchange as its " +
        "compare-exchange delegate";

    /// <summary>
    /// The kernels of <see cref="Kernels"/> with compare-exchange operations of
    /// Atomic.MakeAtomic that are not Atomic.CompareExchange: their markers and the
    /// operations as the error names them.
    /// </summary>
    private static readonly Dictionary<string, (string Marker, string Operation)>
        MakeAtomicCompareExchangeKernels = new()
    {
        [nameof(Kernels.MakeAtomicOtherMethodKernel)] = (
            "MakeAtomicOtherMethod",
            "method 'Kernels.ExchangeInsteadOfCompareExchange'"),
        [nameof(Kernels.MakeAtomicSwappedArgumentsKernel)] = (
            "MakeAtomicSwappedArguments",
            "a lambda in method 'MakeAtomicSwappedArgumentsKernel'"),
        [nameof(Kernels.MakeAtomicSideEffectKernel)] = (
            "MakeAtomicSideEffect",
            "a lambda in method 'MakeAtomicSideEffectKernel'"),
        [nameof(Kernels.MakeAtomicCapturingCompareExchangeKernel)] = (
            "MakeAtomicCapturingCompareExchange",
            "a lambda in method 'MakeAtomicCapturingCompareExchangeKernel'"),
    };

    /// <summary>
    /// The kernels of <see cref="MakeAtomicCompareExchangeKernels"/> on all
    /// backends.
    /// </summary>
    public static TheoryData<string, BackendType> MakeAtomicCompareExchangeData
    {
        get
        {
            var data = new TheoryData<string, BackendType>();
            foreach (var name in MakeAtomicCompareExchangeKernels.Keys)
            {
                foreach (var backend in Enum.GetValues<BackendType>())
                    data.Add(name, backend);
            }
            return data;
        }
    }

    /// <summary>
    /// A compare-exchange operation of Atomic.MakeAtomic that is not
    /// Atomic.CompareExchange (another method, swapped arguments, another effect or
    /// a capture) is rejected on every backend: the atomic always uses its own
    /// compare-and-swap, which ignored the operation.
    /// </summary>
    [Theory]
    [MemberData(nameof(MakeAtomicCompareExchangeData))]
    public void MakeAtomicCompareExchange_Reports1200(string name, BackendType backend)
    {
        var (marker, operation) = MakeAtomicCompareExchangeKernels[name];
        AssertDiagnostic(
            Generate(name, backend),
            "ILGPU1200",
            MakeAtomicCompareExchangeMessage(operation),
            marker);
    }

    /// <summary>
    /// Compare-exchange operations of Atomic.MakeAtomic that are not
    /// Atomic.CompareExchange, and the operations as the error names them.
    /// </summary>
    private static readonly Dictionary<string, (string Code, string Operation)>
        MakeAtomicUnsupportedCompareExchanges = new()
    {
        ["OtherMethod"] = (
            "(c, v) => c + v, Exchange",
            "method 'K.Exchange'"),
        ["OtherLocalFunction"] = (
            "(c, v) => c + v, Swap",
            "local function 'Swap'"),
        ["SwappedArguments"] = (
            """
            (c, v) => c + v,
                        (ref int t, int c, int v) => Atomic.CompareExchange(ref t, v, c)
            """,
            "a lambda in method 'Kern'"),
        ["OtherValue"] = (
            """
            (c, v) => c + v,
                        (ref int t, int c, int v) =>
                            Atomic.CompareExchange(ref t, c, v + 1)
            """,
            "a lambda in method 'Kern'"),
        ["SideEffect"] = (
            """
            (c, v) => c + v,
                        (ref int t, int c, int v) =>
                        {
                            Atomic.Add(ref t, 0);
                            return Atomic.CompareExchange(ref t, c, v);
                        }
            """,
            "a lambda in method 'Kern'"),
        ["ResultNotReturned"] = (
            """
            (c, v) => c + v,
                        (ref int t, int c, int v) =>
                        {
                            Atomic.CompareExchange(ref t, c, v);
                            return c;
                        }
            """,
            "a lambda in method 'Kern'"),
        ["Capture"] = (
            """
            (c, v) => c + v,
                        (ref int t, int c, int v) =>
                            v <= limit ? Atomic.CompareExchange(ref t, c, v) : c
            """,
            "a lambda in method 'Kern'"),
        // The operation and the compare-exchange operation share one closure,
        // which compiles; the compare-exchange lambda is rejected because it
        // captures a variable, as in Capture
        ["SharedClosure"] = (
            """
            (c, v) => c + v * limit,
                        (ref int t, int c, int v) =>
                            v <= limit ? Atomic.CompareExchange(ref t, c, v) : c
            """,
            "a lambda in method 'Kern'"),
    };

    /// <summary>
    /// The operations of <see cref="MakeAtomicUnsupportedCompareExchanges"/> on the
    /// CPU and Metal, built from Debug and Release IL.
    /// </summary>
    public static TheoryData<string, BackendType, RoslynOptimizationLevel>
        MakeAtomicUnsupportedCompareExchangeData
    {
        get
        {
            var data = new TheoryData<string, BackendType, RoslynOptimizationLevel>();
            foreach (var name in MakeAtomicUnsupportedCompareExchanges.Keys)
            {
                foreach (var backend in new[] { BackendType.CPU, BackendType.Metal })
                {
                    data.Add(name, backend, RoslynOptimizationLevel.Debug);
                    data.Add(name, backend, RoslynOptimizationLevel.Release);
                }
            }
            return data;
        }
    }

    /// <summary>
    /// Builds a kernel calling Atomic.MakeAtomic with the given operation and
    /// compare-exchange operation.
    /// </summary>
    /// <param name="code">The operation and the compare-exchange operation.</param>
    private static string MakeAtomicKernel(string code) =>
        $$"""
        static class K
        {
            static int Exchange(ref int t, int c, int v) => Atomic.Exchange(ref t, v);
            static int Forward(ref int t, int c, int v) =>
                Atomic.CompareExchange(ref t, c, v);
            public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
            {
                int limit = data.IntLength + 1;
                static int Cas(ref int t, int c, int v) =>
                    Atomic.CompareExchange(ref t, c, v);
                int Swap(ref int t, int c, int v) => Atomic.Exchange(ref t, v);
                Atomic.MakeAtomic( // error
                    ref data[0],
                    2,
                    {{code}});
                data[1] = Cas(ref data[2], 0, 1) + Swap(ref data[3], 0, 1) +
                    Forward(ref data[2], 0, 1) + Exchange(ref data[3], 0, 1);
            }
        }
        """;

    /// <summary>
    /// A compare-exchange operation of Atomic.MakeAtomic that is not
    /// Atomic.CompareExchange fails the build from Debug and Release IL, also when
    /// it shares its closure with the operation.
    /// </summary>
    [Theory]
    [MemberData(nameof(MakeAtomicUnsupportedCompareExchangeData))]
    public Task MakeAtomicUnsupportedCompareExchange_FailsBuild(
        string name,
        BackendType backend,
        RoslynOptimizationLevel optimizationLevel)
    {
        var (code, operation) = MakeAtomicUnsupportedCompareExchanges[name];
        return AssertBuildErrorAsync(
            MakeAtomicKernel(code),
            "ILGPU1200",
            MakeAtomicCompareExchangeMessage(operation),
            optimizationLevel,
            backend: backend);
    }

    /// <summary>
    /// Compare-exchange operations of Atomic.MakeAtomic that are
    /// Atomic.CompareExchange: a method group, lambdas and local functions
    /// returning it, a method forwarding to it, and the unsigned overload.
    /// </summary>
    private static readonly Dictionary<string, string>
        MakeAtomicCompareExchanges = new()
    {
        ["MethodGroup"] = "(c, v) => c + v, Atomic.CompareExchange",
        ["Lambda"] = """
            (c, v) => c + v,
                        (ref int t, int c, int v) => Atomic.CompareExchange(ref t, c, v)
            """,
        ["BlockLambda"] = """
            (c, v) => c + v,
                        (ref int t, int c, int v) =>
                        {
                            return Atomic.CompareExchange(ref t, c, v);
                        }
            """,
        ["LocalFunction"] = "(c, v) => c + v, Cas",
        ["Method"] = "(c, v) => c + v, Forward",
        ["CapturingOperation"] = "(c, v) => c + v * limit, Atomic.CompareExchange",
    };

    /// <summary>
    /// The operations of <see cref="MakeAtomicCompareExchanges"/> built from Debug
    /// and Release IL.
    /// </summary>
    public static TheoryData<string, RoslynOptimizationLevel>
        MakeAtomicCompareExchangeBuildData
    {
        get
        {
            var data = new TheoryData<string, RoslynOptimizationLevel>();
            foreach (var name in MakeAtomicCompareExchanges.Keys)
            {
                data.Add(name, RoslynOptimizationLevel.Debug);
                data.Add(name, RoslynOptimizationLevel.Release);
            }
            return data;
        }
    }

    /// <summary>
    /// Atomic.CompareExchange is accepted as the compare-exchange operation of
    /// Atomic.MakeAtomic in all the forms that forward to it.
    /// </summary>
    [Theory]
    [MemberData(nameof(MakeAtomicCompareExchangeBuildData))]
    public Task MakeAtomicCompareExchange_Builds(
        string name,
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildSucceedsAsync(
            MakeAtomicKernel(MakeAtomicCompareExchanges[name]),
            optimizationLevel);

    /// <summary>
    /// Builds a kernel passing the given compare-exchange operation to a helper,
    /// which passes it to Atomic.MakeAtomic.
    /// </summary>
    /// <param name="compareExchange">The compare-exchange operation.</param>
    private static string MakeAtomicHelperKernel(string compareExchange) =>
        $$"""
        static class K
        {
            static int Add(ref int t, CompareExchangeOperation<int> cas) =>
                Atomic.MakeAtomic(ref t, 2, (c, v) => c + v, cas); // error
            public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
            {
                Add(ref data[0], {{compareExchange}});
            }
        }
        """;

    /// <summary>
    /// A compare-exchange operation passed through a helper is resolved like the
    /// operation: Atomic.CompareExchange builds, as a method group and as a lambda.
    /// </summary>
    [Theory]
    [InlineData("Atomic.CompareExchange", RoslynOptimizationLevel.Debug)]
    [InlineData("Atomic.CompareExchange", RoslynOptimizationLevel.Release)]
    [InlineData(
        "(ref int t, int c, int v) => Atomic.CompareExchange(ref t, c, v)",
        RoslynOptimizationLevel.Debug)]
    [InlineData(
        "(ref int t, int c, int v) => Atomic.CompareExchange(ref t, c, v)",
        RoslynOptimizationLevel.Release)]
    public Task MakeAtomicCompareExchangeThroughHelper_Builds(
        string compareExchange,
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildSucceedsAsync(
            MakeAtomicHelperKernel(compareExchange),
            optimizationLevel);

    /// <summary>
    /// A compare-exchange operation passed through a helper that is not
    /// Atomic.CompareExchange is reported at the atomic in the helper.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task MakeAtomicSwappedCompareExchangeThroughHelper_FailsBuild(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            MakeAtomicHelperKernel(
                "(ref int t, int c, int v) => Atomic.CompareExchange(ref t, v, c)"),
            "ILGPU1200",
            MakeAtomicCompareExchangeMessage("a lambda in method 'Kern'"),
            optimizationLevel);

    /// <summary>
    /// The unsigned overload of Atomic.CompareExchange is accepted as the
    /// compare-exchange operation of Atomic.MakeAtomic.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task MakeAtomicUnsignedCompareExchange_Builds(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildSucceedsAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    var bits = data.AsContiguous().Cast<uint>();
                    Atomic.MakeAtomic(
                        ref bits[0],
                        2u,
                        (c, v) => c + v,
                        (ref uint t, uint c, uint v) =>
                            Atomic.CompareExchange(ref t, c, v));
                }
            }
            """,
            optimizationLevel);

    /// <summary>
    /// The CPU and Metal, with Debug and Release IL.
    /// </summary>
    public static TheoryData<BackendType, RoslynOptimizationLevel>
        MakeAtomicBackendBuildData
    {
        get
        {
            var data = new TheoryData<BackendType, RoslynOptimizationLevel>();
            foreach (var backend in new[] { BackendType.CPU, BackendType.Metal })
            {
                data.Add(backend, RoslynOptimizationLevel.Debug);
                data.Add(backend, RoslynOptimizationLevel.Release);
            }
            return data;
        }
    }

    /// <summary>
    /// Interlocked.CompareExchange takes the value before the comparand, so as the
    /// compare-exchange operation of Atomic.MakeAtomic it would store the comparand
    /// when the target equals the value: the method group is rejected.
    /// </summary>
    [Theory]
    [MemberData(nameof(MakeAtomicBackendBuildData))]
    public Task MakeAtomicInterlockedCompareExchange_FailsBuild(
        BackendType backend,
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            MakeAtomicKernel(
                "(c, v) => c + v, System.Threading.Interlocked.CompareExchange"),
            "ILGPU1200",
            MakeAtomicCompareExchangeMessage(
                "method 'Interlocked.CompareExchange'"),
            optimizationLevel,
            backend: backend);

    /// <summary>
    /// A lambda that passes the compare and the value of Atomic.MakeAtomic to
    /// Interlocked.CompareExchange in .NET order is Atomic.CompareExchange and is
    /// accepted.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task MakeAtomicInterlockedCompareExchangeLambda_Builds(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildSucceedsAsync(
            MakeAtomicKernel(
                """
                (c, v) => c + v,
                            (ref int t, int c, int v) =>
                                System.Threading.Interlocked.CompareExchange(
                                    ref t, v, c)
                """),
            optimizationLevel);

    /// <summary>
    /// Builds for backends other than Cuda report inline PTX with arguments by
    /// reference at the call, also for kernels compiled from debug IL.
    /// </summary>
    [Theory]
    [InlineData(BackendType.CPU, RoslynOptimizationLevel.Release)]
    [InlineData(BackendType.Metal, RoslynOptimizationLevel.Release)]
    [InlineData(BackendType.OpenCL, RoslynOptimizationLevel.Release)]
    [InlineData(BackendType.ROCm, RoslynOptimizationLevel.Release)]
    [InlineData(BackendType.CPU, RoslynOptimizationLevel.Debug)]
    public Task InlinePTXRef_FailsBuildOnOtherBackends(
        BackendType backend,
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            using ILGPU.Runtime.Cuda;

            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    var sum = new Output<int>();
                    Input<int> x = data[i];
                    CudaAsm.EmitRef("add.u32 %0, %1, %%laneid;", ref sum, ref x); // error
                    data[i] = sum.Value;
                }
            }
            """,
            "ILGPU1200",
            "Inline PTX assembly 'add.u32 %0, %1, %%laneid;' is only supported by " +
            "the Cuda backend",
            optimizationLevel,
            backend: backend);

    /// <summary>
    /// Values passed by reference that fit no PTX register are rejected at the
    /// call with their C# type.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Release)]
    [InlineData(RoslynOptimizationLevel.Debug)]
    public Task InlinePTXRefNativeInteger_FailsBuildOnCuda(
        RoslynOptimizationLevel optimizationLevel) =>
        AssertBuildErrorAsync(
            """
            using ILGPU.Runtime.Cuda;

            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> data)
                {
                    Ref<nint> p = data[i];
                    CudaAsm.EmitRef("add.s64 %0, %0, 1;", ref p); // error
                    data[i] = (int)p.Value;
                }
            }
            """,
            "ILGPU1200",
            "Not supported inline PTX format argument type 'nint' in " +
            "'add.s64 %0, %0, 1;'",
            optimizationLevel,
            backend: BackendType.Cuda);

    #endregion

    #region Build Diagnostics

    /// <summary>
    /// The location of the launch site errors without a source location are
    /// reported at.
    /// </summary>
    private static readonly RoslynLocation LaunchSite = RoslynLocation.Create(
        "/src/Launch.cs",
        default,
        new LinePositionSpan(new LinePosition(4, 8), new LinePosition(4, 20)));

    private static string? Report(Exception exception) =>
        KernelCompilationErrors.TryCreateDiagnostic(
            exception,
            LaunchSite,
            out var diagnostic)
        ? diagnostic!.ToString()
        : null;

    [Fact]
    public void KernelCompilationException_IsReportedAtItsSourceLocation()
    {
        var exception = new KernelCompilationException(
            "ILGPU1201",
            "Message.",
            new FileLocation("/src/Kernels.cs", 9, 20, 12, 12));

        Assert.Equal(
            "/src/Kernels.cs(12,9): error ILGPU1201: Message.",
            Report(exception));
    }

    [Fact]
    public void KernelCompilationException_WithoutLocation_IsReportedAtLaunchSite()
    {
        var exception = new KernelCompilationException(
            "ILGPU1202",
            "Message.",
            Location.Unknown);

        Assert.Equal(
            "/src/Launch.cs(5,9): error ILGPU1202: Message.",
            Report(exception));
    }

    [Fact]
    public void UnsupportedConstruct_IsReportedAsILGPU1200()
    {
        var location = new FileLocation("/src/Kernels.cs", 5, 9, 3, 3);
        var exception = location.GetNotSupportedException("Not supported {0}", "X");

        Assert.Equal(
            "/src/Kernels.cs(3,5): error ILGPU1200: Kernel code uses an " +
            "unsupported construct: Not supported X",
            Report(exception));
    }

    [Fact]
    public void UnsupportedConstruct_WithoutLocation_IsReportedAtLaunchSite()
    {
        Assert.Equal(
            "/src/Launch.cs(5,9): error ILGPU1200: Kernel code uses an " +
            "unsupported construct: Not supported",
            Report(new NotSupportedException("Not supported")));
    }

    [Fact]
    public void InternalCompilerErrors_AreNotReportedAsDiagnostics()
    {
        var location = new FileLocation("/src/Kernels.cs", 5, 9, 3, 3);
        Assert.Null(Report(location.GetInvalidOperationException()));
        Assert.Null(Report(new InvalidOperationException()));
    }

    #endregion

    #region Jagged Arrays (ILGPU1200)

    /// <summary>
    /// The message for element accesses of jagged arrays, after the name of the
    /// method.
    /// </summary>
    private const string JaggedArrayMessage =
        "accesses an element of an array of arrays, such as 'int[][]': jagged " +
        "arrays are not supported in kernels, since their elements refer to " +
        "other arrays.";

    /// <summary>
    /// The CPU and Metal backends with Debug and Release IL at the optimization
    /// levels O0 to O2, for jagged arrays.
    /// </summary>
    public static TheoryData<BackendType, RoslynOptimizationLevel, OptimizationLevel>
        JaggedArrayConfigurations
    {
        get
        {
            var data = new TheoryData<
                BackendType,
                RoslynOptimizationLevel,
                OptimizationLevel>();
            foreach (var backend in new[] { BackendType.CPU, BackendType.Metal })
            {
                foreach (var optimizationLevel in new[]
                {
                    RoslynOptimizationLevel.Debug,
                    RoslynOptimizationLevel.Release,
                })
                {
                    data.Add(backend, optimizationLevel, OptimizationLevel.O0);
                    data.Add(backend, optimizationLevel, OptimizationLevel.O1);
                    data.Add(backend, optimizationLevel, OptimizationLevel.O2);
                }
            }
            return data;
        }
    }

    /// <summary>
    /// Builds the given kernel class <c>K</c> like
    /// <see cref="AssertBuildErrorAsync"/> for the given backend at the given
    /// optimization level.
    /// </summary>
    private static Task BuildJaggedArrayKernelAsync(
        string kernelClass,
        BackendType backend,
        RoslynOptimizationLevel optimizationLevel,
        OptimizationLevel level,
        out string source)
    {
        var (kernelSource, compilation, analysis) = AnalyzeBuild(
            kernelClass,
            optimizationLevel);
        source = kernelSource;
        return MainKernelProvider.CreateAsync(
            compilation,
            analysis,
            [CompilationHelper.CreateBackend(backend)],
            new KernelCompiler(new CompilationProperties(OptimizationLevel: level)));
    }

    /// <summary>
    /// Asserts that the build of the given kernel class fails with ILGPU1200
    /// and the given message at the line marked with <c>// error</c>.
    /// </summary>
    /// <returns>The diagnostic of the build.</returns>
    private static async Task<string> AssertJaggedArrayErrorAsync(
        string kernelClass,
        string message,
        BackendType backend,
        RoslynOptimizationLevel optimizationLevel,
        OptimizationLevel level)
    {
        var build = BuildJaggedArrayKernelAsync(
            kernelClass,
            backend,
            optimizationLevel,
            level,
            out var source);
        var exception = await Assert.ThrowsAsync<KernelDiagnosticException>(
            () => build);
        int line = Array.FindIndex(
            source.Split('\n'),
            l => l.TrimEnd().EndsWith("// error", StringComparison.Ordinal)) + 1;
        Assert.True(line > 0, "Marker '// error' not found");
        var diagnostic = exception.Diagnostic.ToString();
        Assert.StartsWith($"source0.cs({line},", diagnostic, StringComparison.Ordinal);
        Assert.Contains("): error ILGPU1200: ", diagnostic, StringComparison.Ordinal);
        Assert.Contains(message, diagnostic, StringComparison.Ordinal);
        return diagnostic;
    }

    /// <summary>
    /// C# loads and stores the elements of jagged arrays with ldelem.ref and
    /// stelem.ref, typed as object: the build failed with the unnamed error that
    /// the class type System.Object is not supported.
    /// </summary>
    [Theory]
    [MemberData(nameof(JaggedArrayConfigurations))]
    public async Task JaggedArrayElementStore_FailsBuild(
        BackendType backend,
        RoslynOptimizationLevel optimizationLevel,
        OptimizationLevel level)
    {
        var diagnostic = await AssertJaggedArrayErrorAsync(
            """
            static class K
            {
                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                {
                    int[][] a = new int[2][];
                    a[0] = new int[2]; // error
                    a[1] = new int[3];
                    a[0][1] = i;
                    d[i] = a[0][1] + a[1].Length;
                }
            }
            """,
            "Method 'Kern' " + JaggedArrayMessage,
            backend,
            optimizationLevel,
            level);
        Assert.Contains(
            "'new int[Rows * Columns]' indexed by 'row * Columns + column'",
            diagnostic,
            StringComparison.Ordinal);
        Assert.Contains("ArrayView2D parameter", diagnostic, StringComparison.Ordinal);
        Assert.DoesNotContain("System.Object", diagnostic, StringComparison.Ordinal);
    }

    /// <summary>
    /// Initializers, loads of rows, their lengths and comparisons with null,
    /// foreach loops over rows and rows of structures are rejected likewise.
    /// </summary>
    [Theory]
    [InlineData(
        "int[][] a = { new[] { 1, 2 }, new[] { 3, 4 } }; // error\n" +
        "d[i] = a[i & 1][1];")]
    [InlineData("var a = new int[2][];\nd[i] = a[i & 1].Length; // error")]
    [InlineData("var a = new int[2][];\nd[i] = a[0] == null ? 1 : 0; // error")]
    [InlineData(
        "var a = new int[2][];\nint s = 0;\n" +
        "foreach (var row in a) // error\n    s += row.Length;\nd[i] = s;")]
    [InlineData(
        "var a = new Pair[2][];\na[0] = new Pair[2]; // error\n" +
        "a[0][1].X = i;\nd[i] = a[0][1].X;")]
    [InlineData(
        "var a = new int[2][];\na[1] = new int[2]; // error\n" +
        "a[1][0] += i;\nd[i] = a[1][0];")]
    public async Task JaggedArrayElementAccesses_FailBuild(string statements)
    {
        foreach (var backend in new[] { BackendType.CPU, BackendType.Metal })
        {
            foreach (var optimizationLevel in new[]
            {
                RoslynOptimizationLevel.Debug,
                RoslynOptimizationLevel.Release,
            })
            {
                await AssertJaggedArrayErrorAsync(
                    $$"""
                    struct Pair { public int X; public float Y; }
                    static class K
                    {
                        public static void Kern(
                            Index1D i,
                            ArrayView1D<int, Stride1D.Dense> d)
                        {
                            {{statements}}
                        }
                    }
                    """,
                    "Method 'Kern' " + JaggedArrayMessage,
                    backend,
                    optimizationLevel,
                    OptimizationLevel.O1);
            }
        }
    }

    /// <summary>
    /// Helpers taking, returning or reading jagged arrays, also of generic
    /// element types, cannot be compiled, and their calls are rejected.
    /// </summary>
    [Theory]
    [InlineData(
        "static int Sum(int[][] a) => a[0].Length + a[1].Length;",
        "var a = new int[2][];\nd[i] = Sum(a); // error",
        "Sum",
        "Sum")]
    [InlineData(
        "static int[][] Make(int i)\n{\n    var a = new int[2][];\n" +
        "    a[0] = new[] { i };\n    return a;\n}",
        "d[i] = Make(i).Length; // error",
        "Make",
        "Make")]
    [InlineData(
        "static T Get<T>(T[][] a, int r, int c) => a[r][c];",
        "var a = new int[2][];\nd[i] = Get(a, 1, 0); // error",
        "Get<Int32>",
        "Get")]
    public async Task JaggedArrayInHelper_FailsBuild(
        string helper,
        string statements,
        string callee,
        string helperName)
    {
        foreach (var backend in new[] { BackendType.CPU, BackendType.Metal })
        {
            foreach (var optimizationLevel in new[]
            {
                RoslynOptimizationLevel.Debug,
                RoslynOptimizationLevel.Release,
            })
            {
                await AssertJaggedArrayErrorAsync(
                    $$"""
                    static class K
                    {
                        {{helper}}

                        public static void Kern(
                            Index1D i,
                            ArrayView1D<int, Stride1D.Dense> d)
                        {
                            {{statements}}
                        }
                    }
                    """,
                    $"'K.Kern' calls 'K.{callee}', which could not be compiled: " +
                    $"Method '{helperName}' " + JaggedArrayMessage,
                    backend,
                    optimizationLevel,
                    OptimizationLevel.O1);
            }
        }
    }

    /// <summary>
    /// Jagged arrays whose elements are not loaded or stored by C# directly
    /// still build: lengths of arrays of arrays, also empty ones, and rows
    /// stored and loaded through generic helpers or element references, which
    /// optimization removes.
    /// </summary>
    [Theory]
    [MemberData(nameof(JaggedArrayConfigurations))]
    [InlineData(
        BackendType.Cuda,
        RoslynOptimizationLevel.Release,
        OptimizationLevel.O1)]
    [InlineData(
        BackendType.ROCm,
        RoslynOptimizationLevel.Release,
        OptimizationLevel.O1)]
    [InlineData(
        BackendType.OpenCL,
        RoslynOptimizationLevel.Release,
        OptimizationLevel.O1)]
    [InlineData(
        BackendType.Cuda,
        RoslynOptimizationLevel.Debug,
        OptimizationLevel.O0)]
    [InlineData(
        BackendType.ROCm,
        RoslynOptimizationLevel.Debug,
        OptimizationLevel.O0)]
    [InlineData(
        BackendType.OpenCL,
        RoslynOptimizationLevel.Debug,
        OptimizationLevel.O0)]
    public Task JaggedArraysWithoutElementAccesses_Build(
        BackendType backend,
        RoslynOptimizationLevel optimizationLevel,
        OptimizationLevel level) =>
        BuildJaggedArrayKernelAsync(
            """
            static class K
            {
                static T Get<T>(T[] a, int k) => a[k];
                static void Set<T>(T[] a, int k, T v) => a[k] = v;

                public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
                {
                    var a = new int[3][];
                    var e = new int[0][];
                    var b = new int[2][];
                    Set(b, 0, new int[] { i, 1 });
                    ref int[] r = ref b[1];
                    r = new int[] { 5 };
                    d[i] = a.Length + e.Length + Get(b, 0)[0] + r[0] +
                        (Get(b, 1) == null ? 100 : 0);
                }
            }
            """,
            backend,
            optimizationLevel,
            level,
            out _);

    #endregion
}
