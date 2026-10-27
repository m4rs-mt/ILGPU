// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CompiledKernelRegistrationExecutionTests.cs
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

public abstract class CompiledKernelRegistrationExecutionTests : ExecutionTestBase
{
    protected CompiledKernelRegistrationExecutionTests(
        ITestOutputHelper output,
        BackendType backend)
        : base(output, backend) { }

    /// <summary>
    /// The kernels of a compiled program are counted once each, the preferred
    /// device is a device of the accelerator type they were compiled for, and
    /// the warp dimension they were compiled for is the warp size of the
    /// accelerator.
    /// </summary>
    [SkippableFact]
    public async Task CompiledKernels_AreRegisteredAndSelectTheirDevice()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/CompiledKernels/CompiledKernelRegistration.cs",
            [
                "Kernels.FirstKernel",
                "Kernels.SecondKernel",
                "Kernels.ThirdKernel",
            ],
            [
                "registered kernels 3",
                "registered kernels per type 3",
                $"preferred device {Backend}",
                "warp dimension matches True",
            ]);
    }
}
