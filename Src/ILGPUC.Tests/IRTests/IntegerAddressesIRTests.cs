// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: IntegerAddressesIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.IR.Analyses;
using ILGPUC.IR.PureValues;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;
using IRModule = ILGPUC.IR.ModuleValues.Module;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Tests of the <see cref="IntegerAddresses"/> analysis, which decides whether a
/// native integer converted to a pointer is used as an address and which shared or
/// local addresses it can hold, without generating backend code.
/// </summary>
public sealed class IntegerAddressesIRTests
{
    #region Kernels

    // Kernels defined here (not in Kernels/) to avoid auto-discovery by
    // KernelRegistry.
    private static class AddressKernels
    {
        public static unsafe void LocalAddressLoop(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int value = 0;
            long address = (long)&value;
            for (int i = 0; i < data[index]; ++i)
                address += 4;
            *(int*)address = data[index];
            data[index] = value;
        }

        public static unsafe void LocalAddressSelect(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int first = 0;
            int second = 0;
            long address = data[index] > 0 ? (long)&first : (long)&second;
            *(int*)address = data[index];
            data[index] = first + second;
        }

        public static unsafe void SharedAddressSelect(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var shared = Group.GetSharedMemory<int>(2);
            long address = data[index] > 0
                ? (long)Unsafe.AsPointer(ref shared[0])
                : (long)Unsafe.AsPointer(ref shared[1]);
            *(int*)address = data[index];
            Group.Barrier();
            data[index] = shared[0] + shared[1];
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static unsafe void WriteAt(long address, int value) =>
            *(int*)address = value;

        public static unsafe void LocalAddressHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int value = 0;
            WriteAt((long)&value, data[index]);
            data[index] = value;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static long Id(long address) => address;

        public static unsafe void LocalAddressReturn(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int value = 0;
            *(int*)Id((long)&value) = data[index];
            data[index] = value;
        }

        private struct NativeValue
        {
            public nint Value;
            public int Count;
        }

        public struct IntPair
        {
            public int A;
            public int B;
        }

        public static unsafe void LocalAddressOffset(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            IntPair pair = default;
            pair.B = index;
            nint offset = 0;
            for (int i = 0; i < (data[index] & 1); ++i)
                offset += 4;
            *(int*)((nint)(long)&pair.A + offset) = data[index];
            data[index] = pair.A + pair.B;
        }

        public static unsafe void LocalOffsetSelect(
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

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int ToInt(nint offset) => (int)offset;

        public static unsafe void LocalOffsetHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int first = 0;
            int second = 0;
            data[index] = ToInt((nint)(&second) - (nint)(&first)) + first + second;
        }

        public static unsafe void LocalOffsetField(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int first = 0;
            int second = 0;
            NativeValue distance = default;
            distance.Value = (nint)(&second) - (nint)(&first);
            distance.Count = data[index];
            data[index] = (int)distance.Value + distance.Count + first + second;
        }

        public static unsafe void SharedOffsetIndex(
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

        public static unsafe void LoadedAddress(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data)
        {
            *(int*)data[index] = index;
        }
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Returns the module of the given kernel after all optimizations.
    /// </summary>
    private static IRModule Optimize(
        CompilationHelper helper,
        string kernelName,
        OptimizationLevel level)
    {
        var kernel = typeof(AddressKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException(kernelName);
        var properties = new CompilationProperties(OptimizationLevel: level);
        var module = helper.CompileToModule(kernel, properties, BackendType.Metal);
        return level.CreateTransformer().Apply(properties, helper.TypeManager, module);
    }

    /// <summary>
    /// Traces all native integers that are converted to pointers or moved by an
    /// offset in the given kernel, selected like the backends do (see
    /// <see cref="IntegerAddresses.TryGetAddressInteger"/>), and returns the number
    /// of integers used as addresses, the shared and local spaces they can hold and
    /// the number of integers converted to pointers and the number of them that are
    /// used as addresses.
    /// </summary>
    private static (int Used, AddressSpaceFlags Spaces, int Casts, int UsedCasts)
        Analyze(
        string kernelName,
        OptimizationLevel level)
    {
        using var helper = new CompilationHelper(BackendType.Metal);
        var module = Optimize(helper, kernelName, level);
        var results = PointerAddressSpaces.AnalyzeModule(
            module.EntryPoint,
            PointerAddressSpaces.AnalysisFlags.IgnoreGenericAddressSpace);
        var addresses = new IntegerAddresses(module, results);

        int used = 0;
        int casts = 0;
        int usedCasts = 0;
        var spaces = AddressSpaceFlags.None;
        foreach (var method in module.Methods)
        {
            if (!method.HasImplementation)
                continue;
            void Trace(Value value)
            {
                if (!addresses.TryGetAddressInteger(value, out var integer))
                    return;
                ++used;
                spaces |= addresses.GetLocalSpaces(integer);
            }

            method.ForEachValue<IntAsPointerCast>(cast =>
            {
                ++casts;
                if (addresses.IsUsedAsAddress(cast)) ++usedCasts;
                Trace(cast);
            });
            method.ForEachValue<LoadElementAddress>(Trace);
        }
        return (used, spaces, casts, usedCasts);
    }

    #endregion

    #region Tests

    // Addresses of local and shared memory converted to integers and back are
    // addresses again: directly, after loops, selects and moves by offsets, in
    // fields of structures and through the parameters and results of helpers
    [Theory]
    [InlineData(nameof(AddressKernels.LocalAddressLoop), "Local")]
    [InlineData(nameof(AddressKernels.LocalAddressSelect), "Local")]
    [InlineData(nameof(AddressKernels.SharedAddressSelect), "Shared")]
    [InlineData(nameof(AddressKernels.LocalAddressHelper), "Local")]
    [InlineData(nameof(AddressKernels.LocalAddressReturn), "Local")]
    [InlineData(nameof(AddressKernels.LocalAddressOffset), "Local")]
    public void LocalAddressUsedAsAddress_IsTraced(
        string kernelName,
        string space)
    {
        var expected = Enum.Parse<AddressSpaceFlags>(space);
        foreach (var level in new[]
        {
            OptimizationLevel.O0,
            OptimizationLevel.O1,
            OptimizationLevel.O2,
        })
        {
            var (used, spaces, _, _) = Analyze(kernelName, level);
            Assert.True(used > 0, $"{kernelName} at {level}: no address use");
            Assert.Equal(expected, spaces);
        }
    }

    // Native integers that are never converted back to addresses, such as the
    // distance of two local or shared addresses, are no addresses, also in fields
    // of structures and when passed to helpers. The kernels convert the distances
    // to pointers except for the one that keeps it in a field of a structure, so
    // that the negative cases of IsUsedAsAddress are exercised: none of the
    // converted integers is used as an address.
    [Theory]
    [InlineData(nameof(AddressKernels.LocalOffsetSelect), true)]
    [InlineData(nameof(AddressKernels.LocalOffsetHelper), true)]
    [InlineData(nameof(AddressKernels.LocalOffsetField), false)]
    [InlineData(nameof(AddressKernels.SharedOffsetIndex), true)]
    public void LocalDistance_IsNoAddressUse(string kernelName, bool convertsToPointer)
    {
        foreach (var level in new[]
        {
            OptimizationLevel.O0,
            OptimizationLevel.O1,
            OptimizationLevel.O2,
        })
        {
            var (_, spaces, casts, usedCasts) = Analyze(kernelName, level);
            Assert.Equal(convertsToPointer, casts > 0);
            Assert.Equal(0, usedCasts);
            Assert.Equal(AddressSpaceFlags.None, spaces);
        }
    }

    // Integers loaded from memory are assumed to hold global addresses, which is
    // allowed without generic pointers
    [Fact]
    public void LoadedAddress_HoldsNoLocalSpaces()
    {
        var (used, spaces, _, _) = Analyze(
            nameof(AddressKernels.LoadedAddress),
            OptimizationLevel.O1);
        Assert.True(used > 0);
        Assert.Equal(AddressSpaceFlags.None, spaces);
    }

    #endregion
}
