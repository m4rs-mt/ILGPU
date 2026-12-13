// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LocalPointerBackendTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Compiles kernels whose pointers into local or shared memory are compared
/// with null or select elements of local arrays, or fields of them, or that
/// pass references to elements of local arrays, or fields of them, to helpers
/// or return them from helpers, with the native compilers at O0 and O2. At O0,
/// the pointers are compared before any folding, also as phis of the null
/// pointer, and the element addresses of local arrays, and the field addresses
/// derived from them, flow into phis, which Metal and OpenCL need in local
/// memory, like the parameters and return types of the helpers. Pointer locals
/// whose addresses meet in phis and selects hold pointers into local or shared
/// memory. Each backend has a class of its own, whose trait selects the CI job
/// with its native compiler.
/// </summary>
public static class LocalPointerBackendTests
{
    private static readonly (Type Type, string Name)[] Kernels =
    [
        (typeof(AddressSpaceKernels), nameof(AddressSpaceKernels.LocalAddressNullKernel)),
        (typeof(AddressSpaceKernels), nameof(AddressSpaceKernels.NullPointerPhiKernel)),
        (typeof(AddressSpaceKernels), nameof(AddressSpaceKernels.NullPointerPhisKernel)),
        (typeof(AddressSpaceKernels),
            nameof(AddressSpaceKernels.SharedNullPointerKernel)),
        (typeof(LocalArrayKernels), nameof(LocalArrayKernels.RefSelectKernel)),
        (typeof(LocalArrayKernels), nameof(LocalArrayKernels.RefSelectIndexKernel)),
        (typeof(LocalArrayKernels), nameof(LocalArrayKernels.RefFieldSelectKernel)),
        (typeof(PointerFieldKernels), nameof(PointerFieldKernels.NestedLocalNullKernel)),
        (typeof(PointerFieldKernels),
            nameof(PointerFieldKernels.MergedPointerLocalsKernel)),
        (typeof(PointerFieldKernels),
            nameof(PointerFieldKernels.MergedPointerStoreKernel)),
        (typeof(PointerFieldKernels),
            nameof(PointerFieldKernels.MergedPointerLoopKernel)),
        (typeof(PointerFieldKernels),
            nameof(PointerFieldKernels.SharedPointerLocalKernel)),
        (typeof(PointerFieldKernels), nameof(PointerFieldKernels.MergedHolderKernel)),
        (typeof(PointerFieldKernels),
            nameof(PointerFieldKernels.NestedPointerFieldKernel)),
        (typeof(PointerFieldKernels),
            nameof(PointerFieldKernels.MergedPointerSwapKernel)),
        (typeof(LocalArrayKernels), nameof(LocalArrayKernels.RefHelperKernel)),
        (typeof(LocalArrayKernels), nameof(LocalArrayKernels.InHelperKernel)),
        (typeof(LocalArrayKernels), nameof(LocalArrayKernels.ConstantRefHelperKernel)),
        (typeof(LocalArrayKernels), nameof(LocalArrayKernels.FieldRefHelperKernel)),
        (typeof(LocalArrayKernels), nameof(LocalArrayKernels.TwoArraysRefHelperKernel)),
        (typeof(LocalArrayKernels),
            nameof(LocalArrayKernels.ArrayAndLocalRefHelperKernel)),
        (typeof(LocalArrayKernels), nameof(LocalArrayKernels.ReturnRefKernel)),
        (typeof(LocalArrayKernels), nameof(LocalArrayKernels.FieldReturnRefKernel)),
        (typeof(LocalArrayKernels), nameof(LocalArrayKernels.PassRefKernel)),
        (typeof(LocalArrayKernels),
            nameof(LocalArrayKernels.TwoArraysReturnRefKernel)),
    ];

    public static TheoryData<OptimizationLevel, string> KernelCases()
    {
        var data = new TheoryData<OptimizationLevel, string>();
        foreach (var level in new[] { OptimizationLevel.O0, OptimizationLevel.O2 })
        {
            foreach (var (type, name) in Kernels)
                data.Add(level, $"{type.Name}.{name}");
        }
        return data;
    }

    public abstract class Base(BackendType backend)
    {
        [SkippableTheory]
        [MemberData(
            nameof(KernelCases),
            MemberType = typeof(LocalPointerBackendTests))]
        public async Task LocalPointer_CompilesNatively(
            OptimizationLevel level,
            string kernelName)
        {
            Skip.IfNot(
                await Availability.IsCompilerAvailableAsync(backend),
                $"Native compiler for {backend} is not available");

            var (type, name) = Array.Find(
                Kernels,
                kernel => $"{kernel.Type.Name}.{kernel.Name}" == kernelName);
            var kernel = type.GetMethod(name)!;
            using var helper = new CompilationHelper(backend);
            var result = await helper.CompileToNativeAsync(
                kernel,
                backend,
                new CompilationProperties { OptimizationLevel = level });

            Assert.NotNull(result);
            Assert.True(
                result!.Success,
                $"Native compilation failed: {result.StdErr}");
        }
    }

    [Trait("Backend", "Metal")]
    public sealed class Metal() : Base(BackendType.Metal);

    [Trait("Backend", "Cuda")]
    public sealed class Cuda() : Base(BackendType.Cuda);

    [Trait("Backend", "ROCm")]
    public sealed class ROCm() : Base(BackendType.ROCm);

    [Trait("Backend", "OpenCL")]
    public sealed class OpenCL() : Base(BackendType.OpenCL);
}
