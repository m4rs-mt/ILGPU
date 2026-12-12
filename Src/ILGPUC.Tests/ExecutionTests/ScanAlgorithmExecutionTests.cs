// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ScanAlgorithmExecutionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using Xunit.Abstractions;

namespace ILGPUC.Tests.ExecutionTests;

/// <summary>
/// Runs the ILGPU algorithm InclusiveScan and ExclusiveScan, which ILGPUC compiles at
/// each call of the program. The tests are added when the algorithm is ported.
/// </summary>
public abstract class ScanAlgorithmExecutionTests : ExecutionTestBase
{
    protected ScanAlgorithmExecutionTests(
        ITestOutputHelper output,
        BackendType backend)
        : base(output, backend) { }
}
