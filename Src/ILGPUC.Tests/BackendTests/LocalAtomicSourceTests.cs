// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LocalAtomicSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.Roslyn.Analysis;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks of the generated source of atomic operations on local memory, which is
/// private to a thread. No accelerator has atomic instructions on such memory
/// (nvcc compiles them to a trap, Metal rejects them), so every backend gets plain
/// loads and stores instead.
/// </summary>
public sealed class LocalAtomicSourceTests
{
    /// <summary>
    /// Matches the atomic functions and types of all backends: atomicAdd (CUDA,
    /// ROCm), atomic_add and atom_cmpxchg (OpenCL), atomic_fetch_add_explicit
    /// and atomic_int (Metal), but not the atomic_thread_fence of the Metal
    /// prelude (see <see cref="Generate"/>).
    /// </summary>
    private static readonly Regex AtomicRegex = new(
        @"\batom(ic)?(_(?!thread_fence)|[A-Z])\w*",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Returns the call of the atomic add of a backend.
    /// </summary>
    private static Regex AtomicAddCall(BackendType backend) =>
        new(
            backend switch
            {
                BackendType.OpenCL => @"\batomic_add\(",
                BackendType.Metal => @"\batomic_fetch_add_explicit\(",
                _ => @"\batomicAdd\(",
            },
            RegexOptions.CultureInvariant);

    /// <summary>
    /// Applies every atomic operation to elements of thread-private local memory.
    /// </summary>
    internal static void LocalAtomicsKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        var local = ILGPU.Group.GetLocalMemoryPerThread<int>(1);
        var unsigned = ILGPU.Group.GetLocalMemoryPerThread<uint>(1);
        var floats = ILGPU.Group.GetLocalMemoryPerThread<float>(1);
        local[0] = data[index];
        unsigned[0] = (uint)data[index];
        floats[0] = data[index];
        data[index] =
            Atomic.Add(ref local[0], 5) +
            Atomic.Exchange(ref local[0], 40) +
            Atomic.CompareExchange(ref local[0], 40, 7) +
            Atomic.Min(ref local[0], 3) +
            Atomic.Max(ref local[0], 20) +
            Atomic.And(ref local[0], 12) +
            Atomic.Or(ref local[0], 3) +
            Atomic.Xor(ref local[0], 5) +
            (int)Atomic.Min(ref unsigned[0], 2U) +
            (int)Atomic.CompareExchange(ref unsigned[0], 2U, 9U) +
            (int)Atomic.Add(ref floats[0], 1.5f) +
            (int)Atomic.Exchange(ref floats[0], 2.5f) +
            (int)Atomic.CompareExchange(ref floats[0], 2.5f, 3.5f) +
            (int)Atomic.Max(ref floats[0], 6f);
    }

    /// <summary>
    /// Applies an atomic operation to the element of a local array that a
    /// reference selects: at O0, the reference is a phi of two element addresses.
    /// </summary>
    internal static void LocalPhiAtomicKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        var local = ILGPU.Group.GetLocalMemoryPerThread<int>(4);
        local[1] = data[index];
        local[2] = data[index];
        ref int target = ref (index.X & 1) == 0 ? ref local[1] : ref local[2];
        data[index] = Atomic.Add(ref target, 1) + local[1] + local[2];
    }

    /// <summary>
    /// Applies an atomic operation to the element of a local array allocated with
    /// new that a reference selects: at O0, the element addresses are cast back
    /// to generic pointers to flow into a phi.
    /// </summary>
    internal static void LocalArrayPhiAtomicKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int[] local = new int[4];
        local[1] = data[index];
        local[2] = data[index];
        ref int target = ref (index.X & 1) == 0 ? ref local[1] : ref local[2];
        data[index] = Atomic.Add(ref target, 1) + local[1] + local[2];
    }

    /// <summary>
    /// Applies an atomic operation to an element of a local array in a helper that
    /// takes the element by reference.
    /// </summary>
    internal static void LocalHelperAtomicKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        var local = ILGPU.Group.GetLocalMemoryPerThread<int>(2);
        local[1] = data[index];
        data[index] = AddOne(ref local[1]) + local[1];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int AddOne(ref int value) => Atomic.Add(ref value, 1);

    /// <summary>
    /// Calls a helper that applies an atomic operation to a reference with a
    /// local and with a global element: the pointer of the helper is generic.
    /// </summary>
    internal static void MixedHelperAtomicKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        var local = ILGPU.Group.GetLocalMemoryPerThread<int>(2);
        local[1] = data[index];
        data[index] = AddOne(ref local[1]) + AddOne(ref data[0]);
    }

    /// <summary>
    /// Applies atomic operations to global memory and to a thread-local element.
    /// </summary>
    internal static void GlobalAtomicsKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        var local = ILGPU.Group.GetLocalMemoryPerThread<int>(1);
        local[0] = data[index];
        data[index] = Atomic.Add(ref data[0], 1) + Atomic.Add(ref local[0], 1);
    }

    /// <summary>
    /// Adds to signed 32-bit and 64-bit elements of thread-private local memory.
    /// </summary>
    internal static void LocalWrappingAddKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> data)
    {
        var ints = ILGPU.Group.GetLocalMemoryPerThread<int>(1);
        var longs = ILGPU.Group.GetLocalMemoryPerThread<long>(1);
        ints[0] = (int)data[index];
        longs[0] = data[index];
        Atomic.Add(ref ints[0], (int)data[0]);
        Atomic.Add(ref longs[0], data[1]);
        data[index] = ints[0] + longs[0];
    }

    /// <summary>
    /// Compares a float of thread-private local memory with a compare-exchange.
    /// </summary>
    internal static void LocalFloatCompareExchangeKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data)
    {
        var floats = ILGPU.Group.GetLocalMemoryPerThread<float>(1);
        floats[0] = data[index];
        Atomic.CompareExchange(ref floats[0], data[0], data[1]);
        data[index] = floats[0];
    }

    private static MethodInfo GetKernel(string name) =>
        typeof(LocalAtomicSourceTests).GetMethod(
            name,
            BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// Generates the source of a kernel without the compare-and-swap functions
    /// that the Metal prelude defines for every kernel.
    /// </summary>
    private static string Generate(
        string kernel,
        BackendType backend,
        OptimizationLevel level)
    {
        using var helper = new CompilationHelper(backend);
        var source = AssertionRecorder.Run(
            () => helper.GenerateBackendCode(
                GetKernel(kernel),
                backend,
                new CompilationProperties { OptimizationLevel = level })).SourceCode;
        return Regex.Replace(
            source,
            @"inline int ilgpu_atomic_cas\(.*?\n\}",
            string.Empty,
            RegexOptions.Singleline | RegexOptions.CultureInvariant);
    }

    public static TheoryData<BackendType, OptimizationLevel> Cases()
    {
        var data = new TheoryData<BackendType, OptimizationLevel>();
        foreach (var backend in new[]
        {
            BackendType.Cuda,
            BackendType.ROCm,
            BackendType.OpenCL,
            BackendType.Metal,
        })
        {
            foreach (var level in new[] { OptimizationLevel.O0, OptimizationLevel.O2 })
                data.Add(backend, level);
        }
        return data;
    }

    /// <summary>
    /// Every atomic operation on thread-private memory, including the
    /// compare-exchange and the compare-and-swap loops of the floating-point min
    /// and max, is a plain read-modify-write sequence: the source of the kernel
    /// contains no atomic function or type.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void LocalAtomics_AreReadModifyWrite(
        BackendType backend,
        OptimizationLevel level)
    {
        var source = Generate(nameof(LocalAtomicsKernel), backend, level);
        Assert.DoesNotMatch(AtomicRegex, source);
    }

    /// <summary>
    /// The addition of signed integers on thread-private memory wraps around like
    /// the hardware atomics: the sources add the operands as unsigned values, as
    /// the overflow of signed integers is undefined in C-family languages.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void LocalSignedAdd_IsComputedOnUnsignedValues(
        BackendType backend,
        OptimizationLevel level)
    {
        var source = Generate(nameof(LocalWrappingAddKernel), backend, level);
        Assert.DoesNotMatch(AtomicRegex, source);
        Assert.Matches(
            @"\((unsigned int|uint)\)[^;+]*\+ \((unsigned int|uint)\)",
            source);
        Assert.Matches(
            @"\((unsigned long long|unsigned long|ulong)\)[^;+]*\+ " +
            @"\((unsigned long long|unsigned long|ulong)\)",
            source);
    }

    /// <summary>
    /// The compare-exchange of floats on thread-private memory compares the bits
    /// of the values: the compare operands are reinterpretations as integers.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void LocalFloatCompareExchange_ComparesBits(
        BackendType backend,
        OptimizationLevel level)
    {
        var source = Generate(
            nameof(LocalFloatCompareExchangeKernel),
            backend,
            level);
        Assert.DoesNotMatch(AtomicRegex, source);
        Assert.Matches(
            backend switch
            {
                BackendType.Cuda or BackendType.ROCm => @"float_as_int|as_int",
                BackendType.OpenCL => @"as_int\(",
                _ => @"as_type<int>\(",
            },
            source);
    }

    /// <summary>
    /// A reference that selects one of two local elements is in local memory
    /// again, so that its atomic operation is lowered as well.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void LocalPhiAtomic_IsReadModifyWrite(
        BackendType backend,
        OptimizationLevel level)
    {
        var source = Generate(nameof(LocalPhiAtomicKernel), backend, level);
        Assert.DoesNotMatch(AtomicRegex, source);
    }

    /// <summary>
    /// Like <see cref="LocalPhiAtomic_IsReadModifyWrite"/> for a local array
    /// allocated with new.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void LocalArrayPhiAtomic_IsReadModifyWrite(
        BackendType backend,
        OptimizationLevel level)
    {
        var source = Generate(nameof(LocalArrayPhiAtomicKernel), backend, level);
        Assert.DoesNotMatch(AtomicRegex, source);
    }

    /// <summary>
    /// The element of a local array that a helper takes by reference is an atomic
    /// operation on thread-private memory as well.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void LocalHelperAtomic_IsReadModifyWrite(
        BackendType backend,
        OptimizationLevel level)
    {
        var source = Generate(nameof(LocalHelperAtomicKernel), backend, level);
        Assert.DoesNotMatch(AtomicRegex, source);
    }

    /// <summary>
    /// A helper whose reference points to local and to global memory applies an
    /// atomic operation to a generic pointer: CUDA and ROCm have no atomic
    /// instructions on local memory and reject it with a located diagnostic, and
    /// the backends without generic pointers reject the pointer.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void MixedHelperAtomic_IsRejected(
        BackendType backend,
        OptimizationLevel level)
    {
        var exception = Assert.ThrowsAny<Exception>(
            () => Generate(nameof(MixedHelperAtomicKernel), backend, level));
        if (backend is BackendType.Cuda or BackendType.ROCm)
        {
            var compilation = Assert.IsType<KernelCompilationException>(exception);
            Assert.Equal(KernelDiagnostic.UnsupportedConstructId, compilation.Id);
            Assert.Contains("thread-local memory", compilation.Message);
            Assert.Contains("AddOne", compilation.Message);
            Assert.IsAssignableFrom<FileLocation>(compilation.Location);
        }
        else
        {
            Assert.Contains("does not support generic pointers", exception.Message);
        }
    }

    /// <summary>
    /// Atomics on global memory stay atomic instructions, next to the plain
    /// read-modify-write of the atomic on local memory.
    /// </summary>
    [SkippableTheory]
    [MemberData(nameof(Cases))]
    public void GlobalAtomics_StayAtomicInstructions(
        BackendType backend,
        OptimizationLevel level)
    {
        // OpenCL has no generic pointers, and the view of the kernel is only
        // inferred to be global memory by the optimizing pipeline
        Skip.If(
            backend == BackendType.OpenCL && level == OptimizationLevel.O0,
            "The OpenCL backend needs the address spaces inferred at O2");

        var source = Generate(nameof(GlobalAtomicsKernel), backend, level);
        Assert.Single(AtomicAddCall(backend).Matches(source));
    }

    private static MethodInfo GetAtomicKernel(string name) =>
        typeof(AtomicKernels).GetMethod(name)!;

    private static int CountAtomics(
        CompilationHelper helper,
        string kernel,
        BackendType backend,
        CompilationProperties properties)
    {
        var source = helper
            .GenerateBackendCode(GetAtomicKernel(kernel), backend, properties)
            .SourceCode;
        return Regex.Count(source, "atomic|Interlocked", RegexOptions.IgnoreCase);
    }

    [Theory]
    [InlineData(BackendType.CPU, OptimizationLevel.O0)]
    [InlineData(BackendType.CPU, OptimizationLevel.O2)]
    [InlineData(BackendType.Cuda, OptimizationLevel.O0)]
    [InlineData(BackendType.Cuda, OptimizationLevel.O2)]
    [InlineData(BackendType.ROCm, OptimizationLevel.O2)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O2)]
    [InlineData(BackendType.Metal, OptimizationLevel.O0)]
    [InlineData(BackendType.Metal, OptimizationLevel.O1)]
    [InlineData(BackendType.Metal, OptimizationLevel.O2)]
    public void LocalAtomics_AreLoweredToPlainAccesses(
        BackendType backend,
        OptimizationLevel level)
    {
        using var helper = new CompilationHelper(backend);
        var properties = new CompilationProperties(OptimizationLevel: level);
        var ir = helper.GetNormalizedIR(
            GetAtomicKernel(nameof(AtomicKernels.AtomicLocalKernel)),
            IRDumpPoint.AfterBackendTransforms,
            properties,
            backend);

        Assert.DoesNotContain("atomic", ir);

        // The source holds no atomic function besides the fixed helpers of the
        // backend, which every source has
        Assert.Equal(
            CountAtomics(
                helper,
                nameof(AtomicKernels.NoAtomicKernel),
                backend,
                properties),
            CountAtomics(
                helper,
                nameof(AtomicKernels.AtomicLocalKernel),
                backend,
                properties));
    }

    [Theory]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.OpenCL)]
    public void LocalAtomics_KeepAtomicsOnGlobalMemory(BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var ir = helper.GetNormalizedIR(
            GetAtomicKernel(nameof(AtomicKernels.AtomicLocalAndGlobalKernel)),
            IRDumpPoint.AfterBackendTransforms,
            backend: backend);

        // Only the atomic on the view of the kernel remains
        Assert.Equal(1, Regex.Count(ir, "atomicrmw"));
    }
}
