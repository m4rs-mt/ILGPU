// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BasicCallExecutionTests.cs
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

public abstract class BasicCallExecutionTests : ExecutionTestBase
{
    protected BasicCallExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task SimpleCall_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicCall/SimpleCall.cs",
            ["Kernels.SimpleCallKernel"],
            ["0", "2", "4", "6"]);
    }

    [SkippableFact]
    public async Task NestedCall_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicCall/NestedCall.cs",
            ["Kernels.NestedCallKernel"],
            ["20", "20", "20", "20"]);
    }

    [SkippableFact]
    public async Task CallWithOut_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicCall/CallWithOut.cs",
            ["Kernels.CallWithOutKernel"],
            ["30", "30", "30", "30"]);
    }

    [SkippableFact]
    public async Task CallWithRef_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicCall/CallWithRef.cs",
            ["Kernels.CallWithRefKernel"],
            ["14", "14", "14", "14"]);
    }

    /// <summary>
    /// An address-taken local written, passed to an inlined call and read back
    /// inside a loop that gives SimplifyControlFlow chains to merge (see
    /// <c>IRTests/InlinedAllocaIRTests</c>).
    /// </summary>
    [SkippableFact]
    public async Task MergedAllocaChain_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/InlinedAlloca/MergedAllocaChain.cs",
            ["Kernels.MergedAllocaChainKernel"],
            ["96", "96", "96", "96"]);
    }

    [SkippableFact]
    public async Task ChainCall_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicCall/ChainCall.cs",
            ["Kernels.ChainCallKernel"],
            ["22", "22", "22", "22"]);
    }

    [SkippableFact]
    public async Task HelperUniformArgument_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicCall/HelperUniformArgument.cs",
            ["Kernels.HelperUniformArgumentKernel"],
            ["1", "11", "21", "31", "41", "51", "61", "71", "81", "1", "11", "21"]);
    }

    [SkippableFact]
    public async Task HelperSwitchReturns_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicCall/HelperSwitchReturns.cs",
            ["Kernels.HelperSwitchReturnsKernel"],
            ["5", "-1", "14", "-3", "28", "-5", "-6", "-7", "-8", "5", "-1", "14"]);
    }

    [SkippableFact]
    public async Task HelperInactiveLanes_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicCall/HelperInactiveLanes.cs",
            ["Kernels.HelperInactiveLanesKernel"],
            ["100", "0", "0", "103", "0", "0", "106", "0", "0", "109", "0", "0"]);
    }

    /// <summary>
    /// A value read before a store and passed to an inlined helper after the store
    /// keeps the value read.
    /// </summary>
    [SkippableFact]
    public async Task CallArgumentLoadBeforeStore_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicCall/CallArgumentLoadBeforeStore.cs",
            ["Kernels.CallArgumentLoadBeforeStoreKernel"],
            ["1", "2", "3", "4"]);
    }

    /// <summary>
    /// A value read before an inlined helper that overwrites it and passed to a
    /// second inlined helper keeps the value read.
    /// </summary>
    [SkippableFact]
    public async Task CallArgumentLoadBeforeInlinedStore_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicCall/CallArgumentLoadBeforeInlinedStore.cs",
            ["Kernels.CallArgumentLoadBeforeInlinedStoreKernel"],
            ["1", "2", "3", "4"]);
    }

    /// <summary>
    /// A helper whose loop carries the result of an atomic, inlined twice into one
    /// kernel.
    /// </summary>
    [SkippableFact]
    public async Task LoopHelperCalledTwice_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicCall/LoopHelperCalledTwice.cs",
            ["Kernels.LoopHelperCalledTwiceKernel"],
            ["2", "5", "6"]);
    }

    private static readonly string[] LoopHelperInBranchesKernels =
    [
        "Kernels.ElseArmKernel",
        "Kernels.ThenArmKernel",
        "Kernels.SameHelperKernel",
        "Kernels.TwoHelpersKernel",
        "Kernels.NestedBranchesKernel",
    ];

    private static readonly string[] LoopHelperInBranchesOutput =
    [
        "20", "30", "7", "7", "7", "7", "7", "7",
        "5", "5", "3", "9", "18", "30", "45", "63",
        "20", "30", "8", "10", "13", "17", "22", "28",
        "20", "30", "10", "14", "20", "28", "38", "50",
        "5", "9", "14", "7", "13", "21", "15", "21",
    ];

    /// <summary>
    /// Helpers with a loop inlined into the arms of if/else branches that merge a
    /// value, which if-conversion must keep as branches.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public async Task LoopHelperInBranches_ProducesCorrectOutput(OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicCall/LoopHelperInBranches.cs",
            LoopHelperInBranchesKernels,
            LoopHelperInBranchesOutput,
            new CompilationProperties { OptimizationLevel = level });
    }

    private static readonly string[] HelperReturnBetweenLoopsKernels =
    [
        "Kernels.BetweenLoopsKernel",
        "Kernels.BeforeLoopKernel",
        "Kernels.AfterLoopKernel",
        "Kernels.BetweenLoopsArmKernel",
        "Kernels.ReturnsBothArmsKernel",
    ];

    private static readonly string[] HelperReturnBetweenLoopsOutput =
    [
        "3", "9", "18", "30", "45", "21", "28", "36",
        "0", "1", "3", "6", "10", "15", "60", "70",
        "1", "1", "2", "4", "7", "11", "30", "42",
        "3", "9", "18", "30", "1", "1", "1", "1",
        "2", "4", "7", "11", "14", "59", "69", "79",
    ];

    /// <summary>
    /// Helpers with an early return between two loops, before a loop and after a
    /// loop, inlined once and into the arms of if/else branches.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public async Task HelperReturnBetweenLoops_ProducesCorrectOutput(
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicCall/HelperReturnBetweenLoops.cs",
            HelperReturnBetweenLoopsKernels,
            HelperReturnBetweenLoopsOutput,
            new CompilationProperties { OptimizationLevel = level });
    }

    /// <summary>
    /// Helpers that return references and pointers to parameters passed by reference,
    /// to fields of structures passed by reference, to memory behind a pointer passed
    /// in, to view elements and to shared memory, written through by the kernel.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public async Task ReturnedReferences_ProducesCorrectOutput(OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicCall/ReturnedReferences.cs",
            ["Kernels.ReturnedReferencesKernel"],
            ["1118", "1121", "1124", "1127"],
            new CompilationProperties { OptimizationLevel = level });
    }
}
