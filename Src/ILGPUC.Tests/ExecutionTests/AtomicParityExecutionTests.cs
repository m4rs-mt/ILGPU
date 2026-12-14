// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AtomicParityExecutionTests.cs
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
/// Atomic parity coverage for the element types the Metal backend can
/// express in MSL: <c>atomic_int</c>, <c>atomic_uint</c>, and
/// <c>atomic&lt;float&gt;</c>, plus a barrier/fence smoke test pairing
/// shared-memory atomics with <c>Group.Barrier()</c>.
///
/// Skip-gates: the CUDA, OpenCL and HIP intrinsic emitters have no UInt32 atomic
/// support (and OpenCL has no float atomic add), so those rows skip with an
/// explicit reason rather than relying on the <see cref="BackendCapability"/>
/// matrix, which predates these element types. The int and barrier tests run
/// ungated everywhere, mirroring <c>AtomicExecutionTests</c>.
/// </summary>
public abstract class AtomicParityExecutionTests : ExecutionTestBase
{
    protected AtomicParityExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task AtomicParityInt_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/AtomicParity/AtomicParityInt.cs",
            ["Kernels.AtomicParityIntKernel"],
            ["36", "ok", "1", "1", "8"]);
    }

    [SkippableFact]
    public async Task AtomicParityUint_ProducesCorrectOutput()
    {
        // The CUDA, OpenCL and HIP emitters throw for UInt32 atomics (no
        // UInt32 arm in their atomic type switches); Metal (atomic_uint) and
        // CPU cover the uint parity paths.
        Skip.If(
            Backend is BackendType.Cuda or BackendType.OpenCL or BackendType.ROCm,
            "UInt32 atomics are not implemented by the CUDA/OpenCL/HIP emitters");
        await VerifyProgramOutputAsync(
            "TestPrograms/AtomicParity/AtomicParityUint.cs",
            ["Kernels.AtomicParityAddUintKernel"],
            ["3600", "100", "800"]);
    }

    [SkippableFact]
    public async Task AtomicParityFloat_ProducesCorrectOutput()
    {
        // OpenCL offers atomic_xchg for Float32 but no float atomic add.
        Skip.If(
            Backend == BackendType.OpenCL,
            "Float32 atomic add is not implemented by the OpenCL emitter");
        await VerifyProgramOutputAsync(
            "TestPrograms/AtomicParity/AtomicParityFloat.cs",
            ["Kernels.AtomicParityAddFloatKernel"],
            ["2"]);
    }

    [SkippableFact]
    public async Task AtomicParityBarrier_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/AtomicParity/AtomicParityBarrier.cs",
            ["Kernels.AtomicParityBarrierKernel"],
            ["36"]);
    }
}

// Hand-written per-backend subclasses mirroring the Backends.Generated.cs
// pattern ({Backend}_ prefix). Deliberately kept out of the T4 generator
// list so this file stays purely additive; folding these into
// Backends.Generated.tt later is a one-line-per-backend change.

public sealed class CPU_AtomicParityExecutionTests : AtomicParityExecutionTests
{
    public CPU_AtomicParityExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.CPU) { }
}

public sealed class Metal_AtomicParityExecutionTests : AtomicParityExecutionTests
{
    public Metal_AtomicParityExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.Metal) { }
}

public sealed class Cuda_AtomicParityExecutionTests : AtomicParityExecutionTests
{
    public Cuda_AtomicParityExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.Cuda) { }
}

public sealed class ROCm_AtomicParityExecutionTests : AtomicParityExecutionTests
{
    public ROCm_AtomicParityExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.ROCm) { }
}

public sealed class OpenCL_AtomicParityExecutionTests : AtomicParityExecutionTests
{
    public OpenCL_AtomicParityExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.OpenCL) { }
}
