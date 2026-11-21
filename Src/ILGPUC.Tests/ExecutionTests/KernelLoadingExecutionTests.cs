// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelLoadingExecutionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.ExecutionTests;

/// <summary>
/// Pins when and for which accelerator compiled kernels are loaded: every
/// accelerator launches the kernels it loaded itself.
/// </summary>
public abstract class KernelLoadingExecutionTests : ExecutionTestBase
{
    protected KernelLoadingExecutionTests(
        ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    /// <summary>
    /// Launches on an accelerator still run after another accelerator of the same
    /// device that loaded the same kernel was disposed.
    /// </summary>
    [SkippableFact]
    public async Task DisposedAccelerator_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/KernelLoading/DisposedAccelerator.cs",
            ["Kernels.ScaleKernel"],
            [
                "first 0 3 6 9",
                "second 0 3 6 9",
                "first after dispose 0 3 6 9",
                "third 0 3 6 9",
                "third after dispose 0 3 6 9",
            ]);
    }
}
