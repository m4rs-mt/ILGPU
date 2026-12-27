// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: DecrementIncrementExecutionTests.cs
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
/// Covers the <c>System.Threading.Interlocked.Decrement</c>,
/// <c>Interlocked.Increment</c> and <c>Interlocked.Add</c> spellings, which
/// are remapped onto the corresponding <c>PlatformSupport.Interlocked</c>
/// shims and must return the NEW (updated) value per the CLR contract.
/// </summary>
public abstract class DecrementIncrementExecutionTests : ExecutionTestBase
{
    protected DecrementIncrementExecutionTests(
        ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task InterlockedDecrementIncrementInt_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/InterlockedCas/InterlockedDecrementIncrementInt.cs",
            ["Kernels.InterlockedDecrementIncrementIntKernel"],
            ["68", "76", "40"]);
    }

    [SkippableFact]
    public async Task InterlockedDecrementIncrementLong_ProducesCorrectOutput()
    {
        // The 64-bit specialization lowers to an atomic add on Int64, which
        // the Metal emitter rejects: MSL offers atomic_int/uint/bool/float
        // only, with no 64-bit integer atomic equivalents.
        Skip.If(
            Backend == BackendType.Metal,
            "Metal has no 64-bit integer atomics (MSL atomic_* gap)");
        await VerifyProgramOutputAsync(
            "TestPrograms/InterlockedCas/InterlockedDecrementIncrementLong.cs",
            ["Kernels.InterlockedDecrementIncrementLongKernel"],
            ["7988", "7996", "4000"]);
    }

    [SkippableFact]
    public async Task InterlockedAddInt_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/InterlockedCas/InterlockedAddInt.cs",
            ["Kernels.InterlockedAddIntKernel"],
            ["148", "116", "240", "72"]);
    }

    [SkippableFact]
    public async Task InterlockedAddLong_ProducesCorrectOutput()
    {
        // Same MSL gap as the Decrement/Increment long test: no 64-bit
        // integer atomics in Metal.
        Skip.If(
            Backend == BackendType.Metal,
            "Metal has no 64-bit integer atomics (MSL atomic_* gap)");
        await VerifyProgramOutputAsync(
            "TestPrograms/InterlockedCas/InterlockedAddLong.cs",
            ["Kernels.InterlockedAddLongKernel"],
            ["14800", "17588", "39168", "10392"]);
    }

    [SkippableFact]
    public async Task InterlockedAddUint_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/InterlockedCas/InterlockedAddUint.cs",
            ["Kernels.InterlockedAddUintKernel"],
            ["148", "164", "400", "112"]);
    }

    [SkippableFact]
    public async Task InterlockedAddUlong_ProducesCorrectOutput()
    {
        // Same MSL gap as the Decrement/Increment long test: no 64-bit
        // integer atomics in Metal.
        Skip.If(
            Backend == BackendType.Metal,
            "Metal has no 64-bit integer atomics (MSL atomic_* gap)");
        await VerifyProgramOutputAsync(
            "TestPrograms/InterlockedCas/InterlockedAddUlong.cs",
            ["Kernels.InterlockedAddUlongKernel"],
            ["14800", "17588", "39168", "10392"]);
    }
}

// Hand-written per-backend subclasses mirroring the Backends.Generated.cs
// pattern ({Backend}_ prefix), deliberately kept out of the T4 generator list
// so this file stays purely additive.

public sealed class CPU_DecrementIncrementExecutionTests
    : DecrementIncrementExecutionTests
{
    public CPU_DecrementIncrementExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.CPU) { }
}

public sealed class Metal_DecrementIncrementExecutionTests
    : DecrementIncrementExecutionTests
{
    public Metal_DecrementIncrementExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.Metal) { }
}

public sealed class Cuda_DecrementIncrementExecutionTests
    : DecrementIncrementExecutionTests
{
    public Cuda_DecrementIncrementExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.Cuda) { }
}

public sealed class ROCm_DecrementIncrementExecutionTests
    : DecrementIncrementExecutionTests
{
    public ROCm_DecrementIncrementExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.ROCm) { }
}

public sealed class OpenCL_DecrementIncrementExecutionTests
    : DecrementIncrementExecutionTests
{
    public OpenCL_DecrementIncrementExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.OpenCL) { }
}
