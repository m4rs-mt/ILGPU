// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MemoryBufferExecutionTests.cs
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

public abstract class MemoryBufferExecutionTests : ExecutionTestBase
{
    protected MemoryBufferExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task Copy_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/MemoryBuffer/Copy.cs",
            ["Kernels.CopyKernel"],
            ["100", "200", "300", "400"]);
    }

    [SkippableFact]
    public async Task Scale_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/MemoryBuffer/Scale.cs",
            ["Kernels.ScaleKernel"],
            ["10", "20", "30", "40"]);
    }

    [SkippableFact]
    public async Task MemSet_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/MemoryBuffer/MemSet.cs",
            ["Kernels.AddIndexKernel"],
            [
                "0 1 2 3 4 5 6 7",
                "16843009 16843010 16843011 16843012 4 5 6 7 8 9 10 11 " +
                    "16843021 16843022 16843023 16843024",
                "127 127 127 128 128 128 128 128 127 127 127 127 127",
            ]);
    }
}
