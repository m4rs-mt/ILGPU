// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GenericAddressSpaceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Roslyn.Analysis;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that backends without a generic address space reject references
/// that can point to several address spaces with a clear compile-time error
/// instead of emitting them in the wrong address space.
/// </summary>
public sealed class GenericAddressSpaceTests
{
    /// <summary>
    /// A reference selected from shared and global memory, and a reference
    /// into shared memory returned by a helper method.
    /// </summary>
    public static TheoryData<BackendType, string, string, OptimizationLevel>
        GenericReferences()
    {
        var data = new TheoryData<BackendType, string, string, OptimizationLevel>();
        foreach (var backend in new[] { BackendType.Metal, BackendType.OpenCL })
        {
            foreach (var level in new[]
            {
                OptimizationLevel.O0,
                OptimizationLevel.O1,
                OptimizationLevel.O2,
            })
            {
                data.Add(
                    backend,
                    nameof(AddressSpaceKernels.MixedSpaceRefKernel),
                    "can point to global and shared memory",
                    level);
                data.Add(
                    backend,
                    nameof(AddressSpaceKernels.SharedRefReturnKernel),
                    "returned from a helper method as a generic pointer",
                    level);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(GenericReferences))]
    public void GenericReference_ReportsError(
        BackendType backend,
        string kernelName,
        string reason,
        OptimizationLevel opt)
    {
        var kernel = typeof(AddressSpaceKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(backend);

        var exception = Assert.Throws<KernelCompilationException>(
            () => helper.GenerateBackendCode(
                kernel,
                backend,
                new CompilationProperties { OptimizationLevel = opt }));
        var text = exception.ToString();
        Assert.Equal(KernelDiagnostic.GenericPointerId, exception.Id);
        Assert.Contains($"Kernel 'AddressSpaceKernels.{kernelName}'", text);
        Assert.Contains(reason, text);
        Assert.Contains(
            $"{backend} does not support generic pointers",
            text);
    }

    /// <summary>
    /// Addresses of local variables and of shared memory stored to memory: in a
    /// view of nint and in views of structs holding a pointer, directly or in a
    /// nested structure. Loaded back, they would point into global memory, so
    /// the store is reported at its location.
    /// </summary>
    [Theory]
    [InlineData(
        BackendType.Metal,
        nameof(AddressSpaceKernels.LocalAddressInViewKernel),
        "local")]
    [InlineData(
        BackendType.Metal,
        nameof(AddressSpaceKernels.SharedAddressInViewKernel),
        "shared")]
    [InlineData(
        BackendType.Metal,
        nameof(AddressSpaceKernels.NestedSharedAddressInViewKernel),
        "shared")]
    [InlineData(
        BackendType.OpenCL,
        nameof(AddressSpaceKernels.LocalAddressInViewKernel),
        "local")]
    [InlineData(
        BackendType.OpenCL,
        nameof(AddressSpaceKernels.SharedAddressInViewKernel),
        "shared")]
    [InlineData(
        BackendType.OpenCL,
        nameof(AddressSpaceKernels.NestedSharedAddressInViewKernel),
        "shared")]
    public void StoredReference_ReportsError(
        BackendType backend,
        string kernelName,
        string space)
    {
        var kernel = typeof(AddressSpaceKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(backend);

        var exception = Assert.Throws<KernelCompilationException>(
            () => helper.GenerateBackendCode(kernel, backend));
        var text = exception.ToString();
        Assert.Equal(KernelDiagnostic.GenericPointerId, exception.Id);
        Assert.Contains($"Kernel 'AddressSpaceKernels.{kernelName}'", text);
        Assert.Contains(
            $"points to {space} memory but is stored to memory as a generic pointer",
            text);
        Assert.Contains("AddressSpaceKernels.cs', line ", text);
        Assert.Contains(
            $"{backend} does not support generic pointers",
            text);
    }

    /// <summary>
    /// Pointers to locals stored in the elements of a local array, which holds
    /// generic pointers.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Metal, OptimizationLevel.O0)]
    [InlineData(BackendType.Metal, OptimizationLevel.O1)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O2)]
    public void StoredLocalPointer_ReportsError(
        BackendType backend,
        OptimizationLevel opt)
    {
        var kernel = typeof(PointerFieldKernels).GetMethod(
            nameof(PointerFieldKernels.HolderArrayKernel))!;
        using var helper = new CompilationHelper(backend);

        var exception = Assert.Throws<KernelCompilationException>(
            () => helper.GenerateBackendCode(
                kernel,
                backend,
                new CompilationProperties { OptimizationLevel = opt }));
        var text = exception.ToString();
        Assert.Equal(KernelDiagnostic.GenericPointerId, exception.Id);
        Assert.Contains(
            "Kernel 'PointerFieldKernels.HolderArrayKernel': a pointer or " +
            "reference points to local memory but is stored to memory as a " +
            "generic pointer",
            text);
        Assert.Contains(
            $"{backend} does not support generic pointers",
            text);
    }

    private const string StoredLocal =
        "points to local memory but is stored to memory as a generic pointer";

    private const string MixedHelperReference =
        "in 'LocalArrayKernels.Increment' can point to global and local memory";

    private const string MixedReturnedReference =
        "in 'LocalArrayKernels.ElementOrView' can point to global and local memory";

    /// <summary>
    /// Pointers to locals in structure fields and in pointer locals that cannot
    /// stay in local memory: the address of the holder or pointer local escapes
    /// to a helper, they point to global memory on other loop iterations or, at
    /// O0, after a loop, they are selected with pointers loaded from global
    /// memory, or they are stored through an element address relative to
    /// another field, and references to an element of a local array and to an
    /// element of a view passed to or returned from the same helper. The error
    /// is located in the kernel instead of failing the native build, and it is
    /// reported instead of comparisons of the pointers loaded from memory whose
    /// address escapes, which do not point to global memory (ILGPU1216). The
    /// pointer pinned on a local array is reported at O1 and O2 as well, where
    /// it is selected by a predicate.
    /// The cases of
    /// <see cref="MixedSelectCases"/> are
    /// pointers and references to locals selected on the IL stack with pointers
    /// to view elements, also loaded from a view, or with null in a helper that
    /// is not inlined, whose operands failed to join in a phi, pointers to one
    /// of two pointer locals or pointer fields holding the addresses of a local
    /// and of a view element or storing the address of a view element, and
    /// pointers to nested structures holding addresses of locals in two
    /// structure locals, which the specialized structure locals would not
    /// follow, and pointers selecting a pointer local and a pointer field, a
    /// structure and its field as void pointers or the fields of two local array
    /// elements, which cannot be retyped together.
    /// </summary>
    [Theory]
    [InlineData(
        BackendType.Metal,
        OptimizationLevel.O0,
        typeof(PointerLoopKernels),
        nameof(PointerLoopKernels.MixedFieldLoopKernel),
        "can point to global and local memory")]
    [InlineData(
        BackendType.OpenCL,
        OptimizationLevel.O1,
        typeof(PointerLoopKernels),
        nameof(PointerLoopKernels.MixedFieldLoopKernel),
        "can point to global and local memory")]
    [InlineData(
        BackendType.Metal,
        OptimizationLevel.O0,
        typeof(PointerFieldKernels),
        nameof(PointerFieldKernels.HolderByRefKernel),
        StoredLocal)]
    [InlineData(
        BackendType.OpenCL,
        OptimizationLevel.O2,
        typeof(PointerFieldKernels),
        nameof(PointerFieldKernels.HolderByRefKernel),
        StoredLocal)]
    [InlineData(
        BackendType.Metal,
        OptimizationLevel.O1,
        typeof(PointerFieldKernels),
        nameof(PointerFieldKernels.PointerToPointerHelperKernel),
        StoredLocal)]
    [InlineData(
        BackendType.OpenCL,
        OptimizationLevel.O0,
        typeof(PointerFieldKernels),
        nameof(PointerFieldKernels.PointerToPointerHelperKernel),
        StoredLocal)]
    [InlineData(
        BackendType.Metal,
        OptimizationLevel.O2,
        typeof(PointerLoopKernels),
        nameof(PointerLoopKernels.MixedPointerLoopKernel),
        StoredLocal)]
    [InlineData(
        BackendType.OpenCL,
        OptimizationLevel.O0,
        typeof(PointerLoopKernels),
        nameof(PointerLoopKernels.MixedPointerLoopKernel),
        StoredLocal)]
    [InlineData(
        BackendType.Metal,
        OptimizationLevel.O0,
        typeof(PointerFieldKernels),
        nameof(PointerFieldKernels.LoadedHolderKernel),
        "points to local memory but is held in a structure field that holds " +
        "generic pointers")]
    [InlineData(
        BackendType.OpenCL,
        OptimizationLevel.O2,
        typeof(PointerFieldKernels),
        nameof(PointerFieldKernels.LoadedHolderKernel),
        "points to local memory but is held in a structure field that holds " +
        "generic pointers")]
    [InlineData(
        BackendType.Metal,
        OptimizationLevel.O1,
        typeof(PointerFieldKernels),
        nameof(PointerFieldKernels.LoadedPointerKernel),
        "can point to global and local memory")]
    [InlineData(
        BackendType.OpenCL,
        OptimizationLevel.O0,
        typeof(PointerFieldKernels),
        nameof(PointerFieldKernels.LoadedPointerKernel),
        "can point to global and local memory")]
    [InlineData(
        BackendType.Metal,
        OptimizationLevel.O0,
        typeof(PointerFieldKernels),
        nameof(PointerFieldKernels.FieldOffsetKernel),
        StoredLocal)]
    [InlineData(
        BackendType.OpenCL,
        OptimizationLevel.O1,
        typeof(PointerFieldKernels),
        nameof(PointerFieldKernels.FieldOffsetKernel),
        StoredLocal)]
    [InlineData(
        BackendType.Metal,
        OptimizationLevel.O0,
        typeof(PointerFieldKernels),
        nameof(PointerFieldKernels.SwapHoldersKernel),
        "points to local memory but is held in a structure field that holds " +
        "generic pointers")]
    [InlineData(
        BackendType.OpenCL,
        OptimizationLevel.O2,
        typeof(PointerFieldKernels),
        nameof(PointerFieldKernels.SwapHoldersKernel),
        "points to local memory but is held in a structure field that holds " +
        "generic pointers")]
    [InlineData(
        BackendType.Metal,
        OptimizationLevel.O0,
        typeof(PointerFieldKernels),
        nameof(PointerFieldKernels.LaterGlobalCounterKernel),
        StoredLocal)]
    [InlineData(
        BackendType.OpenCL,
        OptimizationLevel.O0,
        typeof(PointerFieldKernels),
        nameof(PointerFieldKernels.LaterGlobalCounterKernel),
        StoredLocal)]
    [InlineData(
        BackendType.Metal,
        OptimizationLevel.O0,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.FixedPointerHelperKernel),
        StoredLocal)]
    [InlineData(
        BackendType.Metal,
        OptimizationLevel.O1,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.FixedPointerHelperKernel),
        StoredLocal)]
    [InlineData(
        BackendType.Metal,
        OptimizationLevel.O2,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.FixedPointerHelperKernel),
        StoredLocal)]
    [InlineData(
        BackendType.OpenCL,
        OptimizationLevel.O0,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.FixedPointerHelperKernel),
        StoredLocal)]
    [InlineData(
        BackendType.OpenCL,
        OptimizationLevel.O1,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.FixedPointerHelperKernel),
        StoredLocal)]
    [InlineData(
        BackendType.OpenCL,
        OptimizationLevel.O2,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.FixedPointerHelperKernel),
        StoredLocal)]
    [InlineData(
        BackendType.Metal,
        OptimizationLevel.O0,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.FixedPointerHolderKernel),
        StoredLocal)]
    [InlineData(
        BackendType.Metal,
        OptimizationLevel.O1,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.FixedPointerHolderKernel),
        StoredLocal)]
    [InlineData(
        BackendType.Metal,
        OptimizationLevel.O2,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.FixedPointerHolderKernel),
        StoredLocal)]
    [InlineData(
        BackendType.OpenCL,
        OptimizationLevel.O0,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.FixedPointerHolderKernel),
        StoredLocal)]
    [InlineData(
        BackendType.OpenCL,
        OptimizationLevel.O1,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.FixedPointerHolderKernel),
        StoredLocal)]
    [InlineData(
        BackendType.OpenCL,
        OptimizationLevel.O2,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.FixedPointerHolderKernel),
        StoredLocal)]
    [InlineData(
        BackendType.Metal,
        OptimizationLevel.O0,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.StoredHolderKernel),
        StoredLocal)]
    [InlineData(
        BackendType.Metal,
        OptimizationLevel.O1,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.StoredHolderKernel),
        StoredLocal)]
    [InlineData(
        BackendType.Metal,
        OptimizationLevel.O2,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.StoredHolderKernel),
        StoredLocal)]
    [InlineData(
        BackendType.OpenCL,
        OptimizationLevel.O0,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.StoredHolderKernel),
        StoredLocal)]
    [InlineData(
        BackendType.OpenCL,
        OptimizationLevel.O1,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.StoredHolderKernel),
        StoredLocal)]
    [InlineData(
        BackendType.OpenCL,
        OptimizationLevel.O2,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.StoredHolderKernel),
        StoredLocal)]
    [InlineData(
        BackendType.Metal,
        OptimizationLevel.O0,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.ArrayAndViewRefHelperKernel),
        MixedHelperReference)]
    [InlineData(
        BackendType.OpenCL,
        OptimizationLevel.O1,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.ArrayAndViewRefHelperKernel),
        MixedHelperReference)]
    [InlineData(
        BackendType.Metal,
        OptimizationLevel.O2,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.ArrayAndViewRefHelperKernel),
        MixedHelperReference)]
    [InlineData(
        BackendType.Metal,
        OptimizationLevel.O0,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.ArrayOrViewReturnRefKernel),
        MixedReturnedReference)]
    [InlineData(
        BackendType.OpenCL,
        OptimizationLevel.O1,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.ArrayOrViewReturnRefKernel),
        MixedReturnedReference)]
    [InlineData(
        BackendType.Metal,
        OptimizationLevel.O2,
        typeof(LocalArrayKernels),
        nameof(LocalArrayKernels.ArrayOrViewReturnRefKernel),
        MixedReturnedReference)]
    [MemberData(nameof(MixedSelectCases))]
    public void GenericLocalPointer_ReportsLocatedError(
        BackendType backend,
        OptimizationLevel opt,
        Type kernels,
        string kernelName,
        string reason)
    {
        var kernel = kernels.GetMethod(kernelName)!;
        using var helper = new CompilationHelper(backend);

        var exception = Assert.Throws<KernelCompilationException>(
            () => helper.GenerateBackendCode(
                kernel,
                backend,
                new CompilationProperties { OptimizationLevel = opt }));
        var text = exception.ToString();
        Assert.Equal(KernelDiagnostic.GenericPointerId, exception.Id);
        Assert.Contains(
            $"Kernel '{kernels.Name}.{kernelName}': a pointer or reference " +
            reason,
            text);
        Assert.Contains($"{kernels.Name}.cs', line ", text);
        Assert.Contains(
            $"{backend} does not support generic pointers",
            text);
    }

    /// <summary>
    /// The kernels of pointers and references to locals selected on the IL
    /// stack with pointers to view elements or with null, with the reasons for
    /// which Metal and OpenCL reject them, at every optimization level.
    /// </summary>
    public static TheoryData<BackendType, OptimizationLevel, Type, string, string>
        MixedSelectCases()
    {
        const string Mixed = "can point to global and local memory";
        var kernels = new[]
        {
            (nameof(AddressSpaceKernels.LocalOrElementRefKernel), Mixed),
            (nameof(AddressSpaceKernels.LocalOrElementKernel), Mixed),
            (nameof(AddressSpaceKernels.ElementOrLocalKernel), Mixed),
            (nameof(AddressSpaceKernels.LoadedOrLocalKernel), Mixed),
            (nameof(AddressSpaceKernels.HelperLocalNullSelectKernel),
                "in 'AddressSpaceKernels.SelectOrNull' points to local memory but " +
                "is passed to or returned from a helper method as a generic pointer"),
            (nameof(AddressSpaceKernels.MixedPointerLocalsKernel), Mixed),
            (nameof(AddressSpaceKernels.MixedPointerFieldsKernel), StoredLocal),
            (nameof(AddressSpaceKernels.NestedFieldSelectKernel), StoredLocal),
            (nameof(AddressSpaceKernels.NestedFieldPhiKernel), StoredLocal),
            (nameof(AddressSpaceKernels.MergedGlobalStoreKernel), Mixed),
            (nameof(AddressSpaceKernels.ForeignAllocationSelectKernel), StoredLocal),
            (nameof(AddressSpaceKernels.VoidElementSelectKernel), StoredLocal),
            (nameof(AddressSpaceKernels.ElementFieldSelectKernel), StoredLocal),
        };
        var data =
            new TheoryData<BackendType, OptimizationLevel, Type, string, string>();
        foreach (var backend in new[] { BackendType.Metal, BackendType.OpenCL })
        {
            foreach (var level in new[]
            {
                OptimizationLevel.O0,
                OptimizationLevel.O1,
                OptimizationLevel.O2,
            })
            {
                foreach (var (name, reason) in kernels)
                    data.Add(
                        backend, level, typeof(AddressSpaceKernels), name, reason);
            }
        }
        return data;
    }

    /// <summary>
    /// A reference selected from two elements of the same address space keeps
    /// that address space.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.OpenCL)]
    public void SingleSpaceSelect_Compiles(BackendType backend)
    {
        var kernel = typeof(AddressSpaceKernels).GetMethod(
            nameof(AddressSpaceKernels.SharedRefSelectKernel))!;
        using var helper = new CompilationHelper(backend);

        var source = helper.GenerateBackendCode(kernel, backend).SourceCode;
        Assert.False(string.IsNullOrEmpty(source));
    }

    /// <summary>
    /// A structure that holds the pointer pinned on a local array and that is
    /// passed to a helper by value compiles: address space inference runs for
    /// the structure although the pointer is not an argument itself.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Metal, OptimizationLevel.O0)]
    [InlineData(BackendType.Metal, OptimizationLevel.O2)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O0)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O2)]
    public void HolderArgument_Compiles(BackendType backend, OptimizationLevel opt)
    {
        var kernel = typeof(LocalArrayKernels).GetMethod(
            nameof(LocalArrayKernels.HolderArgumentKernel))!;
        using var helper = new CompilationHelper(backend);

        var source = helper.GenerateBackendCode(
            kernel,
            backend,
            new CompilationProperties { OptimizationLevel = opt }).SourceCode;
        Assert.False(string.IsNullOrEmpty(source));
    }

    /// <summary>
    /// Pointers that provably point into a single address space compile at
    /// every optimization level, including generic pointers left in the method
    /// body when nothing is inlined and pointers to locals or into local arrays
    /// held in a pointer local whose address is taken.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Metal, OptimizationLevel.O0)]
    [InlineData(BackendType.Metal, OptimizationLevel.O1)]
    [InlineData(BackendType.Metal, OptimizationLevel.O2)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O0)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O1)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O2)]
    public void SingleSpacePointers_CompileAtEveryOptimizationLevel(
        BackendType backend,
        OptimizationLevel level)
    {
        var kernels = new[]
        {
            typeof(MatrixMultiplyKernels).GetMethod(
                nameof(MatrixMultiplyKernels.MatrixMultiplyTiledKernel))!,
            typeof(SharedMemoryKernels).GetMethod(
                nameof(SharedMemoryKernels.SharedMemory2DKernel))!,
            typeof(AddressSpaceKernels).GetMethod(
                nameof(AddressSpaceKernels.SharedRefSelectKernel))!,
            typeof(AddressSpaceKernels).GetMethod(
                nameof(AddressSpaceKernels.LocalAddressInLocalPointerKernel))!,
            typeof(LocalArrayKernels).GetMethod(
                nameof(LocalArrayKernels.FixedPointerLocalKernel))!,
            typeof(LocalArrayKernels).GetMethod(
                nameof(LocalArrayKernels.HolderLocalKernel))!,
        };
        var properties = new CompilationProperties(OptimizationLevel: level);
        foreach (var kernel in kernels)
        {
            using var helper = new CompilationHelper(backend);
            var source = helper.GenerateBackendCode(kernel, backend, properties)
                .SourceCode;
            Assert.False(string.IsNullOrEmpty(source));
        }
    }

    /// <summary>
    /// Backends with a generic address space compile the same kernels.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda, nameof(AddressSpaceKernels.MixedSpaceRefKernel))]
    [InlineData(BackendType.Cuda, nameof(AddressSpaceKernels.SharedRefReturnKernel))]
    [InlineData(
        BackendType.Cuda,
        nameof(AddressSpaceKernels.LocalAddressInLocalPointerKernel))]
    [InlineData(BackendType.Cuda, nameof(AddressSpaceKernels.LocalAddressInViewKernel))]
    [InlineData(BackendType.Cuda, nameof(AddressSpaceKernels.SharedAddressInViewKernel))]
    [InlineData(BackendType.ROCm, nameof(AddressSpaceKernels.MixedSpaceRefKernel))]
    [InlineData(BackendType.ROCm, nameof(AddressSpaceKernels.SharedRefReturnKernel))]
    [InlineData(
        BackendType.ROCm,
        nameof(AddressSpaceKernels.LocalAddressInLocalPointerKernel))]
    [InlineData(BackendType.ROCm, nameof(AddressSpaceKernels.LocalAddressInViewKernel))]
    [InlineData(BackendType.ROCm, nameof(AddressSpaceKernels.SharedAddressInViewKernel))]
    public void GenericReference_CompilesWithGenericAddressSpace(
        BackendType backend,
        string kernelName)
    {
        var kernel = typeof(AddressSpaceKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(backend);

        var source = helper.GenerateBackendCode(kernel, backend).SourceCode;
        Assert.False(string.IsNullOrEmpty(source));
    }
}
