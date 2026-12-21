// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LocalStorageSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that thread-local arrays and allocations start one element into a longer
/// array on CUDA, ROCm and OpenCL, as they do on Metal. The first thread-private
/// object of a kernel is at address 0 there, where a pointer to it compares equal to
/// null: nvcc infers the local address space of such a pointer, and private memory
/// of OpenCL may start at 0. ROCm and OpenCL are checked on the source only: ROCm was
/// compiled but not run on a device, and OpenCL has no SPIR-V toolchain on the test
/// machines.
/// </summary>
public sealed class LocalStorageSourceTests
{
    private static MethodInfo GetKernel() =>
        LocalStorageKernels.Get(nameof(LocalStorageKernels.LocalStorageKernel));

    private static MethodInfo GetNarrowKernel() =>
        LocalStorageKernels.Get(nameof(LocalStorageKernels.NarrowLocalStorageKernel));

    /// <summary>
    /// The offset is one element, whatever its size: arrays of one-byte and
    /// two-byte elements are one element longer and start at index 1.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    public void NarrowLocalStorage_StartsOneElementAfterAddressZero(
        BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var source = helper.GenerateBackendCode(GetNarrowKernel(), backend)
            .SourceCode;
        var space = backend == BackendType.OpenCL ? "private " : string.Empty;

        Assert.Matches(
            space + @"(?:signed )?char (\w+)_storage\[5\] = \{0\};",
            source);
        Assert.Matches(
            space + @"(?:signed )?char\* (\w+) = \1_storage \+ 1;",
            source);
        Assert.Matches(space + @"short (\w+)_storage\[5\] = \{0\};", source);
        Assert.Matches(space + @"short\* (\w+) = \1_storage \+ 1;", source);
    }

    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    public void LocalStorage_StartsAfterAddressZero(BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var source = helper.GenerateBackendCode(GetKernel(), backend).SourceCode;

        Assert.Matches(@"int (\w+)_storage\[5\] = \{0\};", source);
        Assert.Matches(@"int\* (\w+) = \1_storage \+ 1;", source);
        Assert.Matches(@"\w+ (\w+)_storage_base\[2\] = \{\};", source);
        Assert.Matches(@"\w+\* (\w+)_storage = \1_storage_base \+ 1;", source);
    }

    [Fact]
    public void OpenCLLocalStorage_StartsAfterAddressZero()
    {
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var source = helper.GenerateBackendCode(GetKernel(), BackendType.OpenCL)
            .SourceCode;

        Assert.Matches(@"private int (\w+)_storage\[5\] = \{0\};", source);
        Assert.Matches(@"private int\* (\w+) = \1_storage \+ 1;", source);
        Assert.Matches(@"private \w+ (\w+)_storage_base\[2\] = \{\};", source);
        Assert.Matches(
            @"private \w+\* (\w+)_storage = \1_storage_base \+ 1;",
            source);
    }

    /// <summary>
    /// <c>EnableMetalNullSafeLocals</c> keeps its name but selects the behavior of
    /// all backends: turning it off removes the offset on CUDA, ROCm and OpenCL as
    /// well.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    public void LocalStorage_WithoutNullSafeLocals_StartsAtAddressZero(
        BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var source = helper.GenerateBackendCode(
            GetKernel(),
            backend,
            new CompilationProperties(EnableMetalNullSafeLocals: false)).SourceCode;

        Assert.Matches(@"int \w+\[4\] = \{0\}\s*;", source);
        Assert.Matches(@"\w+ \w+_storage\[1\];", source);
        Assert.DoesNotContain("_storage_base", source);
        Assert.DoesNotContain(" + 1;", source);
    }
}
