// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InterlockedCasExecutionTests.cs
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
/// Covers the <c>System.Threading.Interlocked.CompareExchange</c> spelling,
/// which is remapped onto <c>PlatformSupport.Interlocked.CompareExchange</c>
/// and therefore keeps the CLR argument order (location, newValue,
/// expectedValue) rather than ILGPU's <c>Atomic.CompareExchange</c> order.
/// </summary>
public abstract class InterlockedCasExecutionTests : ExecutionTestBase
{
    protected InterlockedCasExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task InterlockedCompareExchange_ProducesCorrectOutput()
    {
        // The program mixes integer and float compare-exchanges; the float
        // half mirrors the gate in AtomicParityExecutionTests.
        Skip.If(
            Backend == BackendType.OpenCL,
            "Float32 atomics are not implemented by the OpenCL emitter");
        await VerifyProgramOutputAsync(
            "TestPrograms/InterlockedCas/InterlockedCompareExchange.cs",
            ["Kernels.InterlockedCasKernel"],
            ["196", "168", "16", "10"]);
    }
}

// Hand-written per-backend subclasses mirroring the Backends.Generated.cs
// pattern ({Backend}_ prefix), deliberately kept out of the T4 generator list
// so this file stays purely additive.

public sealed class CPU_InterlockedCasExecutionTests : InterlockedCasExecutionTests
{
    public CPU_InterlockedCasExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.CPU) { }
}

public sealed class Metal_InterlockedCasExecutionTests : InterlockedCasExecutionTests
{
    public Metal_InterlockedCasExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.Metal) { }
}

public sealed class Cuda_InterlockedCasExecutionTests : InterlockedCasExecutionTests
{
    public Cuda_InterlockedCasExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.Cuda) { }
}

public sealed class ROCm_InterlockedCasExecutionTests : InterlockedCasExecutionTests
{
    public ROCm_InterlockedCasExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.ROCm) { }
}

public sealed class OpenCL_InterlockedCasExecutionTests : InterlockedCasExecutionTests
{
    public OpenCL_InterlockedCasExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.OpenCL) { }
}
