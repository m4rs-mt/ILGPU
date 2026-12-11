// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ShortCircuitExecutionTests.cs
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
/// Truth-table sweeps for the short-circuit kernels folded by the
/// IfConditionConversion pass. Every program encodes the full truth table of
/// its condition terms in the thread index, so any partition violation in the
/// folded branch ladder (impossible-path terms, dropped disjuncts) shows up as
/// a wrong output line. The DivGuard programs include a ZERO divisor: if the
/// pass ever speculates the guarded division, the CPU backend throws and the
/// test fails loudly.
/// </summary>
public abstract class ShortCircuitExecutionTests : ExecutionTestBase
{
    protected ShortCircuitExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task AndChain_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ShortCircuit/AndChain.cs",
            ["Kernels.AndChainKernel"],
            ["0", "0", "0", "0", "0", "0", "0", "1"]);
    }

    [SkippableFact]
    public async Task OrChain_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ShortCircuit/OrChain.cs",
            ["Kernels.OrChainKernel"],
            ["0", "1", "1", "1", "1", "1", "1", "1"]);
    }

    [SkippableFact]
    public async Task MixedNesting1_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ShortCircuit/MixedNesting1.cs",
            ["Kernels.MixedNesting1Kernel"],
            ["0", "0", "0", "0", "0", "1", "1", "1"]);
    }

    [SkippableFact]
    public async Task MixedNesting2_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ShortCircuit/MixedNesting2.cs",
            ["Kernels.MixedNesting2Kernel"],
            ["0", "0", "0", "1", "0", "1", "0", "1"]);
    }

    [SkippableFact]
    public async Task NegatedChain_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ShortCircuit/NegatedChain.cs",
            ["Kernels.NegatedChainKernel"],
            ["1", "1", "1", "0"]);
    }

    [SkippableFact]
    public async Task DeepMixed_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ShortCircuit/DeepMixed.cs",
            ["Kernels.DeepMixedKernel"],
            [
                "0", "0", "0", "1", "0", "1", "0", "1",
                "0", "0", "0", "1", "0", "1", "0", "1",
                "0", "0", "0", "1", "0", "1", "0", "1",
                "1", "1", "1", "1", "1", "1", "1", "1",
            ]);
    }

    [SkippableFact]
    public async Task ThreeWayChain_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ShortCircuit/ThreeWayChain.cs",
            ["Kernels.ThreeWayChainKernel"],
            ["30", "10", "10", "10", "20", "10", "10", "10"]);
    }

    [SkippableFact]
    public async Task DiamondFeedChain_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ShortCircuit/DiamondFeedChain.cs",
            ["Kernels.DiamondFeedChainKernel"],
            [
                "0", "0", "0", "0", "0", "0", "0", "0",
                "0", "0", "0", "1", "1", "0", "1", "1",
            ]);
    }

    [SkippableFact]
    public async Task SelectMerge_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ShortCircuit/SelectMerge.cs",
            ["Kernels.SelectMergeKernel"],
            ["9", "9", "9", "7"]);
    }

    [SkippableFact]
    public async Task MultiExitPhi_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ShortCircuit/MultiExitPhi.cs",
            ["Kernels.MultiExitPhiKernel"],
            ["7", "5", "6", "5"]);
    }

    [SkippableFact]
    public async Task DeepChain_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ShortCircuit/DeepChain.cs",
            ["Kernels.DeepChainKernel"],
            ["0", "0", "0", "0", "0", "0", "0", "0", "0", "0", "1"]);
    }

    [SkippableFact]
    public async Task DivGuard_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ShortCircuit/DivGuard.cs",
            ["Kernels.DivGuardKernel"],
            ["0", "0", "1", "1"]);
    }

    [SkippableFact]
    public async Task DivGuardPhi_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ShortCircuit/DivGuardPhi.cs",
            ["Kernels.DivGuardPhiKernel"],
            ["-10", "0", "10", "5"]);
    }

    /// <summary>
    /// Signed divisions and remainders by -1 behind a guard that excludes the
    /// minimum value, for which they overflow.
    /// </summary>
    [SkippableFact]
    public async Task DivGuardMinusOne_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ShortCircuit/DivGuardMinusOne.cs",
            [
                "Kernels.DivMinusOneKernel",
                "Kernels.RemMinusOneKernel",
                "Kernels.DivMinusOneLongKernel",
                "Kernels.RemMinusOneLongKernel",
                "Kernels.DivInlinedMinusOneKernel",
            ],
            [
                "-2147483648 -2147483648 -6 -8",
                "-2147483648 -2147483648 0 0",
                "-9223372036854775808 -9223372036854775808 -6 -8",
                "-9223372036854775808 -9223372036854775808 0 0",
                "-2147483648 -2147483648 -6 -8",
            ]);
    }

    /// <summary>
    /// A zero guard around a conditional division that keeps its branch.
    /// </summary>
    [SkippableFact]
    public async Task NestedDivGuard_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ShortCircuit/NestedDivGuard.cs",
            ["Kernels.NestedDivGuardKernel"],
            ["-9", "1", "11", "6"]);
    }

    /// <summary>
    /// A zero guard around a conditional whose condition divides.
    /// </summary>
    [SkippableFact]
    public async Task NestedDivGuardCondition_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ShortCircuit/NestedDivGuardCondition.cs",
            ["Kernels.NestedDivGuardConditionKernel"],
            ["8", "1", "-240544589", "-240544589"]);
    }

    /// <summary>
    /// Nested and sequential diamonds that become predicates, whose outer
    /// predicates read the phis of the inner ones.
    /// </summary>
    [SkippableFact]
    public async Task NestedDiamondPredicates_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ShortCircuit/NestedDiamondPredicates.cs",
            [
                "Kernels.NestedKernel",
                "Kernels.SequentialKernel",
                "Kernels.NestedPredicateKernel",
            ],
            [
                "-6 -1 21 36 63",
                "-6 -1 9 15 24",
                "-6 -1 6 36 63",
            ]);
    }

    [SkippableFact]
    public async Task GuardedLoad_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ShortCircuit/GuardedLoad.cs",
            ["Kernels.GuardedLoadKernel"],
            ["7", "0", "0", "0"]);
    }

    [SkippableFact]
    public async Task GuardedAtomic_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ShortCircuit/GuardedAtomic.cs",
            ["Kernels.GuardedAtomicKernel"],
            ["0", "0", "1", "1", "2"]);
    }

    /// <summary>
    /// Eight chained short-circuit predicates whose if-converted conditions
    /// share their operations.
    /// </summary>
    [SkippableFact]
    public async Task PredicateChain_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ShortCircuit/PredicateChain.cs",
            ["Kernels.PredicateChainKernel"],
            [
                "170", "87", "81", "92", "170", "113", "29",
                "197", "170", "21", "213", "85", "170", "85", "85", "85"
            ]);
    }

    /// <summary>
    /// Host reference of the LogicSimplification kernel.
    /// </summary>
    private static int GetLogicReference(int t)
    {
        bool x = (t & 1) != 0;
        bool y = (t & 2) != 0;
        int result = 0;
        if ((x & y) | !x) result |= 1 << 0;
        if ((x | y) & !x) result |= 1 << 1;
        if ((x & y) | x) result |= 1 << 2;
        if ((x | y) & x) result |= 1 << 3;
        if ((x & y) & !x) result |= 1 << 4;
        if ((x | y) | !x) result |= 1 << 5;
        if ((x & y) | (x & !y)) result |= 1 << 6;
        if ((x | y) & (x | !y)) result |= 1 << 7;
        if ((x & y) | !x | !y) result |= 1 << 8;
        if ((x | y) & !x & !y) result |= 1 << 9;
        if ((x & y) | (!x & !y)) result |= 1 << 10;
        if (x != y & (x | y)) result |= 1 << 11;
        return result;
    }

    /// <summary>
    /// Host reference of the FloatLogicSimplification kernel.
    /// </summary>
    private static int GetFloatLogicReference(float a, float b)
    {
        bool p = a < b;
        bool c = a > 0.0f;
        int result = 0;
        if (p || !p) result |= 1 << 0;
        if (p && !p) result |= 1 << 1;
        if (a < b || a >= b) result |= 1 << 2;
        if (!(a < b) && !(a >= b)) result |= 1 << 3;
        if (a < b || b <= a) result |= 1 << 4;
        if (a < b || !(b <= a)) result |= 1 << 5;
        if (a == b || a != b) result |= 1 << 6;
        if (a == b && a != b) result |= 1 << 7;
        if ((p & c) | !p) result |= 1 << 8;
        if ((p | c) & !p) result |= 1 << 9;
        if ((p | c) & (a >= b)) result |= 1 << 10;
        if ((p & c) | (a >= b)) result |= 1 << 11;
        if (a < b && a >= b) result |= 1 << 12;
        return result;
    }

    /// <summary>
    /// Logical combinations of equivalent and complementary operands that the
    /// IR builder simplifies must keep their truth tables.
    /// </summary>
    [SkippableFact]
    public async Task LogicSimplification_ProducesCorrectOutput()
    {
        var expected = new string[4];
        for (int i = 0; i < expected.Length; ++i)
            expected[i] = GetLogicReference(i).ToString();
        await VerifyProgramOutputAsync(
            "TestPrograms/ShortCircuit/LogicSimplification.cs",
            ["Kernels.LogicKernel"],
            expected);
    }

    /// <summary>
    /// Logical combinations of float comparisons must keep their IEEE
    /// semantics for NaN operands: a &lt; b and a &gt;= b are not complementary.
    /// </summary>
    [SkippableFact]
    public async Task FloatLogicSimplification_ProducesCorrectOutput()
    {
        float[] first = [1.0f, 2.0f, 1.0f, float.NaN, 1.0f, float.NaN, -1.0f];
        float[] second = [2.0f, 1.0f, 1.0f, 1.0f, float.NaN, float.NaN, 0.5f];
        var expected = new string[first.Length];
        for (int i = 0; i < expected.Length; ++i)
            expected[i] = GetFloatLogicReference(first[i], second[i]).ToString();
        await VerifyProgramOutputAsync(
            "TestPrograms/ShortCircuit/FloatLogicSimplification.cs",
            ["Kernels.FloatLogicKernel"],
            expected);
    }
}
