// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MetalAutoreleasePoolExecutionTests.cs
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
/// Pins that Metal launches release the objects Metal autoreleases while encoding
/// and committing them, instead of leaving them in the autorelease pool of the
/// launching thread until it exits.
/// </summary>
public abstract class MetalAutoreleasePoolExecutionTests : ExecutionTestBase
{
    protected MetalAutoreleasePoolExecutionTests(
        ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    /// <summary>
    /// Launches and the synchronization leave no objects in the autorelease pool of
    /// the calling thread, and a launch that throws while encoding ends its encoder
    /// instead of aborting the process.
    /// </summary>
    [SkippableFact]
    public async Task Launches_LeaveNoAutoreleasedObjects()
    {
        Skip.If(Backend != BackendType.Metal, "Counts Objective-C autoreleased objects");
        await VerifyProgramOutputAsync(
            "TestPrograms/MetalRuntime/AutoreleasePools.cs",
            ["Kernels.IncrementKernel"],
            [
                "first launch 0",
                "launch 0",
                "launches 0",
                "synchronize 0",
                "failing launch threw",
                "result 101 101",
            ]);
    }
}
