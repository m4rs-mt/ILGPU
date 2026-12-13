// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FixedArrayBackendTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Compiles fixed statements on local arrays with the native compilers at
/// O0 and O2. At O0, the pointer to the first element of an array whose
/// length is not a constant is merged with the null pointer in a phi, also
/// when it is cast to a void pointer, which Metal and OpenCL need in local
/// memory. The pointer is also stored to a pointer local whose address is
/// taken or held in a structure, and to a pointer local and a structure whose
/// addresses escape to helpers or to a structure stored to global memory, as
/// generic pointers that only CUDA and ROCm support. Each backend
/// has a class of its own, whose trait selects the CI job with its native
/// compiler.
/// </summary>
public static class FixedArrayBackendTests
{
    public static TheoryData<OptimizationLevel, string> KernelCases()
    {
        var data = new TheoryData<OptimizationLevel, string>();
        var kernels = new[]
        {
            nameof(LocalArrayKernels.FixedKernel),
            nameof(LocalArrayKernels.FixedNullKernel),
            nameof(LocalArrayKernels.FixedSelectKernel),
            nameof(LocalArrayKernels.FixedVoidKernel),
            nameof(LocalArrayKernels.FixedPointerLocalKernel),
            nameof(LocalArrayKernels.HolderLocalKernel),
        };
        foreach (var level in new[] { OptimizationLevel.O0, OptimizationLevel.O2 })
        {
            foreach (var kernel in kernels)
                data.Add(level, kernel);
        }
        return data;
    }

    /// <summary>
    /// The kernels whose pointers are generic pointers into local memory, which
    /// only CUDA and ROCm support.
    /// </summary>
    public static TheoryData<OptimizationLevel, string> GenericKernelCases()
    {
        var data = new TheoryData<OptimizationLevel, string>();
        var kernels = new[]
        {
            nameof(LocalArrayKernels.FixedPointerHelperKernel),
            nameof(LocalArrayKernels.FixedPointerHolderKernel),
            nameof(LocalArrayKernels.StoredHolderKernel),
        };
        foreach (var level in new[] { OptimizationLevel.O0, OptimizationLevel.O2 })
        {
            foreach (var kernel in kernels)
                data.Add(level, kernel);
        }
        return data;
    }

    public abstract class Base(BackendType backend)
    {
        [SkippableTheory]
        [MemberData(nameof(KernelCases), MemberType = typeof(FixedArrayBackendTests))]
        public Task FixedArray_CompilesNatively(
            OptimizationLevel level,
            string kernelName) =>
            CompileNativelyAsync(level, kernelName);

        /// <summary>
        /// Compiles the given kernel with the native compiler of the backend.
        /// </summary>
        protected async Task CompileNativelyAsync(
            OptimizationLevel level,
            string kernelName)
        {
            Skip.IfNot(
                await Availability.IsCompilerAvailableAsync(backend),
                $"Native compiler for {backend} is not available");

            var kernel = typeof(LocalArrayKernels).GetMethod(kernelName)!;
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

    public abstract class GenericBase(BackendType backend) : Base(backend)
    {
        [SkippableTheory]
        [MemberData(
            nameof(GenericKernelCases),
            MemberType = typeof(FixedArrayBackendTests))]
        public Task GenericFixedArray_CompilesNatively(
            OptimizationLevel level,
            string kernelName) =>
            CompileNativelyAsync(level, kernelName);
    }

    [Trait("Backend", "Metal")]
    public sealed class Metal() : Base(BackendType.Metal);

    [Trait("Backend", "Cuda")]
    public sealed class Cuda() : GenericBase(BackendType.Cuda);

    [Trait("Backend", "ROCm")]
    public sealed class ROCm() : GenericBase(BackendType.ROCm);

    [Trait("Backend", "OpenCL")]
    public sealed class OpenCL() : Base(BackendType.OpenCL);
}
