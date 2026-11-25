// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OpenCLCVersionSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Backends.OpenCL;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that OpenCL kernels require the OpenCL C version they are compiled for.
/// </summary>
public sealed class OpenCLCVersionSourceTests
{
    /// <summary>
    /// The OpenCL C versions of the tests: OpenCL C 1.2 and the OpenCL C 2.0 of the
    /// test backend.
    /// </summary>
    public static TheoryData<int, int> Versions => new() { { 1, 2 }, { 2, 0 } };

    private static Backend CreateBackend(int major, int minor) =>
        major >= 2
            ? CompilationHelper.CreateBackend(BackendType.OpenCL)
            : new OpenCLBackend(major, minor);

    /// <summary>
    /// The generated kernel class requires the OpenCL C version of the target, which
    /// the accelerator builds the kernel with, so devices of older OpenCL C versions
    /// do not load it.
    /// </summary>
    [Theory]
    [MemberData(nameof(Versions))]
    public void Wrapper_RequiresTheOpenCLCVersionOfTheTarget(int major, int minor)
    {
        var kernel = typeof(MemoryBufferKernels)
            .GetMethod(nameof(MemoryBufferKernels.ScaleKernel))!;
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var (_, wrapper) = helper.GenerateLauncher(
            kernel,
            BackendType.OpenCL,
            backendInstance: CreateBackend(major, minor));

        Assert.Matches(
            @"RequiredCapabilities =>\s*new CLAcceleratorCapabilities " +
            $@"\{{ CVersion = new CLCVersion\({major}, {minor}\) \}};",
            wrapper);
    }
}
