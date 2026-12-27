// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: DivAliasExecutionTests.cs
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
/// Guards against the CPU backend's divide-by-zero guard scribbling its
/// filler values into the shared divisor array: a divisor SSA value read
/// again after a guarded division must yield the real quotients.
/// </summary>
public abstract class DivAliasExecutionTests : ExecutionTestBase
{
    protected DivAliasExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task DivAliasedGuards_SecondDivisionSeesRealDivisor()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/DivAlias/DivAliasedGuards.cs",
            ["Kernels.DivAliasedGuardKernel"],
            ["60", "161"]);
    }
}

// Hand-written per-backend subclasses mirroring the Backends.Generated.cs
// pattern ({Backend}_ prefix), deliberately kept out of the T4 generator list
// so this file stays purely additive.

public sealed class CPU_DivAliasExecutionTests : DivAliasExecutionTests
{
    public CPU_DivAliasExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.CPU) { }
}

public sealed class Metal_DivAliasExecutionTests : DivAliasExecutionTests
{
    public Metal_DivAliasExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.Metal) { }
}

public sealed class Cuda_DivAliasExecutionTests : DivAliasExecutionTests
{
    public Cuda_DivAliasExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.Cuda) { }
}

public sealed class ROCm_DivAliasExecutionTests : DivAliasExecutionTests
{
    public ROCm_DivAliasExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.ROCm) { }
}

public sealed class OpenCL_DivAliasExecutionTests : DivAliasExecutionTests
{
    public OpenCL_DivAliasExecutionTests(ITestOutputHelper output)
        : base(output, BackendType.OpenCL) { }
}
