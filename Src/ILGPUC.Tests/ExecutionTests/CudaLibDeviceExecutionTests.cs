// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CudaLibDeviceExecutionTests.cs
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
/// CudaLibDevice functions run on a CUDA device and return the values of the CUDA
/// math API. Only the CUDA backend provides them, so the tests of the other backends
/// are skipped.
/// </summary>
public abstract class CudaLibDeviceExecutionTests : ExecutionTestBase
{
    protected CudaLibDeviceExecutionTests(
        ITestOutputHelper output,
        BackendType backend)
        : base(output, backend) { }

    /// <summary>
    /// Atan2 takes y first, Sad returns an unsigned value, Pow takes an integer
    /// exponent, and the out parameters of sincosf, frexp, modff, remquof and
    /// sincospi receive their results, and the half conversions round trip.
    /// </summary>
    [SkippableFact]
    public async Task CudaLibDeviceValues_ProducesCorrectOutput()
    {
        Skip.IfNot(
            Backend == BackendType.Cuda,
            "CudaLibDevice functions exist only on the CUDA backend");
        await VerifyProgramOutputAsync(
            "TestPrograms/CudaLibDevice/CudaLibDeviceValues.cs",
            ["Kernels.CudaLibDeviceValuesKernel"],
            [
                "1571", "0", "1571", "4000000008", "1024000", "250", "125", "841",
                "540", "-750", "4", "250", "3000", "-1000", "4", "1000", "0", "100",
                "1500"
            ]);
    }
}
