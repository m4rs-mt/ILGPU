// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RadixSortAlgorithmExecutionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using Xunit.Abstractions;

namespace ILGPUC.Tests.ExecutionTests;

/// <summary>
/// Runs the ILGPU algorithm RadixSort and RadixSortPairs, which ILGPUC compiles at each
/// call of the program. The tests are added when the algorithm is ported.
/// </summary>
public abstract class RadixSortAlgorithmExecutionTests : ExecutionTestBase
{
    protected RadixSortAlgorithmExecutionTests(
        ITestOutputHelper output,
        BackendType backend)
        : base(output, backend) { }
}
