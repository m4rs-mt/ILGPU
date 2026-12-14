// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InterlockedBitwiseExecutionTests.cs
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
/// Covers the <c>System.Threading.Interlocked.And</c> and
/// <c>Interlocked.Or</c> spellings, which are remapped onto the corresponding
/// <c>PlatformSupport.Interlocked</c> shims and then intercepted by the
/// <c>Intrinsics.Interlocked_And</c>/<c>_Or</c> generators, so the contract is
/// carried by the frontend handlers rather than by the shim bodies. Unlike
/// Add/Increment/Decrement, these two return the ORIGINAL value per the CLR
/// contract, so the handlers must hand the atomic result back unrecombined.
/// </summary>
public abstract class InterlockedBitwiseExecutionTests : ExecutionTestBase
{
    protected InterlockedBitwiseExecutionTests(
        ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task InterlockedBitwiseInt_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/InterlockedCas/InterlockedBitwiseInt.cs",
            ["Kernels.InterlockedBitwiseIntKernel"],
            ["80", "52"]);
    }
}

// Hand-written per-backend subclasses mirroring the Backends.Generated.cs
// pattern ({Backend}_ prefix), deliberately kept out of the T4 generator list
// so this file stays purely additive.

public sealed class CPU_InterlockedBitwiseExecutionTests
    : InterlockedBitwiseExecutionTests
{
    public CPU_InterlockedBitwiseExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.CPU) { }
}

public sealed class Metal_InterlockedBitwiseExecutionTests
    : InterlockedBitwiseExecutionTests
{
    public Metal_InterlockedBitwiseExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.Metal) { }
}

public sealed class Cuda_InterlockedBitwiseExecutionTests
    : InterlockedBitwiseExecutionTests
{
    public Cuda_InterlockedBitwiseExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.Cuda) { }
}

public sealed class ROCm_InterlockedBitwiseExecutionTests
    : InterlockedBitwiseExecutionTests
{
    public ROCm_InterlockedBitwiseExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.ROCm) { }
}

public sealed class OpenCL_InterlockedBitwiseExecutionTests
    : InterlockedBitwiseExecutionTests
{
    public OpenCL_InterlockedBitwiseExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.OpenCL) { }
}
