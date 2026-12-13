// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CudaLargeParameterExecutionTests.cs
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
/// CUDA kernels with more than 4 KB of parameters run on devices of compute
/// capability 7.0 or later with a driver of CUDA 12.1 or later. Only the CUDA
/// backend limits the parameters this way, so the tests of the other backends are
/// skipped.
/// </summary>
public abstract class CudaLargeParameterExecutionTests : ExecutionTestBase
{
    protected CudaLargeParameterExecutionTests(
        ITestOutputHelper output,
        BackendType backend)
        : base(output, backend) { }

    /// <summary>
    /// A kernel with 8 KB of parameters compiles with warning ILGPU1219 and runs.
    /// </summary>
    [SkippableFact]
    public async Task EightKilobyteParameters_ProducesCorrectOutput()
    {
        Skip.IfNot(
            Backend == BackendType.Cuda,
            "Only CUDA kernels take 8 KB of parameters on every device");
        await VerifyProgramOutputAsync(
            "TestPrograms/CudaLargeParameters/LargeParameters.cs",
            ["Kernels.LargeParametersKernel"],
            ["42", "43", "44", "45"]);
    }
}
