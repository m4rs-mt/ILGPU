// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ViewChecksExecutionTests.cs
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
/// Pins that the argument checks of views and random number generators, which throw
/// on the host, compile in kernels (the kernel compiler remaps them to debug
/// assertions, see <c>ArgumentChecks.xml</c>) and accept valid arguments. Covers the
/// 32-bit and 64-bit indexers of 2D and 3D views, their sub views and all XorShift
/// generators.
/// </summary>
public abstract class ViewChecksExecutionTests : ExecutionTestBase
{
    protected ViewChecksExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task KernelChecks_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ViewChecks/KernelChecks.cs",
            ["Kernels.ChecksKernel"],
            [
                "view2D:14",
                "view3D:18",
                "subView2D:7",
                "subView3D:7",
                "xorShift32:True",
                "xorShift64Star:True",
                "xorShift128:True",
                "xorShift128Plus:True",
            ]);
    }
}
