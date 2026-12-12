// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ReduceAlgorithmExecutionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.ExecutionTests;

/// <summary>
/// Runs the ILGPU algorithm Reduce, which ILGPUC compiles at each call of the
/// program.
/// </summary>
public abstract class ReduceAlgorithmExecutionTests : ExecutionTestBase
{
    protected ReduceAlgorithmExecutionTests(
        ITestOutputHelper output,
        BackendType backend)
        : base(output, backend) { }

    /// <summary>
    /// The lengths of the input views of the programs: lengths that end inside a
    /// warp, at its end and inside a group, and long inputs.
    /// </summary>
    private static readonly int[] Lengths = [1, 31, 32, 33, 1000, 1_048_579];

    /// <summary>
    /// Returns the expected lines "n &lt;n&gt; mismatches 0" of every length.
    /// </summary>
    private static string[] LengthLines(params string[] extra) =>
        [.. Lengths.Select(n => $"n {n} mismatches 0"), .. extra];

    /// <summary>
    /// Reduce with int sums, float Math.Max, uint xor and a static method group on
    /// dense and strided views, with both overload kinds, without and with planned
    /// temporary buffers.
    /// </summary>
    [SkippableFact]
    public async Task ReduceAlgorithms_ProducesCorrectOutput() =>
        await VerifyProgramOutputAsync(
            "TestPrograms/Algorithms/Reduce/ReduceAlgorithms.cs",
            [],
            LengthLines("planned mismatches 0"));

    /// <summary>
    /// Reduce with long Math.Min and double sums, with both overload kinds.
    /// </summary>
    [SkippableFact]
    public async Task Reduce64Bit_ProducesCorrectOutput()
    {
        RequireCapability(
            Backend,
            BackendCapability.Float64 |
                BackendCapability.Float64Atomics |
                BackendCapability.Int64AtomicMinMax);
        await VerifyProgramOutputAsync(
            "TestPrograms/Algorithms/Reduce/Reduce64Bit.cs",
            [],
            LengthLines());
    }

    /// <summary>
    /// CPU: Reduce on a device with groups of two threads
    /// (<c>CPUDevice.Emulated(2)</c>) launches with groups that fit and gives correct
    /// results for every type.
    /// </summary>
    [SkippableFact]
    public async Task ReduceEmulatedCpu_ProducesCorrectOutput()
    {
        Skip.If(Backend != BackendType.CPU, "Emulates a CPU device with two lanes");
        CpuSimdWidth = AlgorithmTestSupport.EmulatedWarpSize;
        await VerifyProgramOutputAsync(
            "TestPrograms/Algorithms/Reduce/ReduceEmulatedCpu.cs",
            [],
            ["group 2", .. LengthLines()]);
    }

    /// <summary>
    /// Metal: every algorithm kernel of the program is loaded again with a limit of
    /// 96 threads per group (three warps); the reductions launch with groups that fit
    /// and give correct results.
    /// </summary>
    [SkippableFact]
    public async Task ReduceKernelLimits_ProducesCorrectOutput()
    {
        Skip.If(Backend != BackendType.Metal, "Loads Metal compute pipelines");
        await VerifyProgramOutputAsync(
            [
                "TestPrograms/Algorithms/Reduce/ReduceKernelLimits.cs",
                AlgorithmTestSupport.KernelLimitsSource,
            ],
            [],
            ["max 96 auto 96", .. LengthLines()]);
    }
}
