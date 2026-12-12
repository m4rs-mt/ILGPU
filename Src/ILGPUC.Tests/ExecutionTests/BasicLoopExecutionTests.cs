// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BasicLoopExecutionTests.cs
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

public abstract class BasicLoopExecutionTests : ExecutionTestBase
{
    protected BasicLoopExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task WhileLoop_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicLoop/WhileLoop.cs",
            ["Kernels.WhileLoopKernel"],
            ["45", "45", "45", "45"]);
    }

    [SkippableFact]
    public async Task ForLoop_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicLoop/ForLoop.cs",
            ["Kernels.ForLoopKernel"],
            ["15", "15", "15", "15"]);
    }

    [SkippableFact]
    public async Task DoWhileLoop_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicLoop/DoWhileLoop.cs",
            ["Kernels.DoWhileLoopKernel"],
            ["5", "5", "5", "5"]);
    }

    [SkippableFact]
    public async Task NestedLoop_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicLoop/NestedLoop.cs",
            ["Kernels.NestedLoopKernel"],
            ["120", "120", "120", "120"]);
    }

    [SkippableTheory]
    [MemberData(nameof(TestTypes.CompilationModes), MemberType = typeof(TestTypes))]
    public async Task LoopHeaderReads_ProducesCorrectOutput(CompilationMode mode)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicLoop/LoopHeaderReads.cs",
            ["Kernels.GroupReduceCondition"],
            [
                "GroupReduceCondition: 6,6,6,6,6,6,6,6",
                "WarpReduceCondition: 6,6,6,6,6,6,6,6",
                "HeaderCallAfterLoop: 600,11,202,218,409,1205,11,807",
                "LoadBeforeLoop: 0,201,402,603,804,1005,1206,1407",
                "AtomicBeforeLoop: 0,3,6,9,12,15,18,21",
                "AtomicBeforeLoop.Counters: 0,0,0,0,0,0,0,0",
                "StoreCondition: 4,3,2,1,0,0,0,0",
                "StoreCondition.Counters: 5,5,5,5,5,6,7,8",
            ],
            new CompilationProperties().WithMode(mode));
    }

    [SkippableTheory]
    [MemberData(nameof(TestTypes.CompilationModes), MemberType = typeof(TestTypes))]
    public async Task LoopHeaderEffects_ProducesCorrectOutput(CompilationMode mode)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicLoop/LoopHeaderEffects.cs",
            ["Kernels.AtomicCondition"],
            [
                "AtomicCondition: 5,4,3,2,1,0,0,0",
                "AtomicCondition.Counters: 6,6,6,6,6,6,7,8",
                "AtomicBreakAtTop: 5,4,3,2,1,0,0,0",
                "AtomicBreakAtTop.Counters: 6,6,6,6,6,6,7,8",
                "CallCondition: 5,4,3,2,1,0,0,0",
                "CallCondition.Counters: 6,6,6,6,6,6,7,8",
                "HeaderLoadAfterLoop: 300,501,502,0,500,201,200,503",
                "HeaderBranchAfterLoop: 2,1,1,2,1,2,2,1",
            ],
            new CompilationProperties().WithMode(mode));
    }

    [SkippableTheory]
    [MemberData(nameof(TestTypes.CompilationModes), MemberType = typeof(TestTypes))]
    public async Task LoopExitPolarity_ProducesCorrectOutput(CompilationMode mode)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicLoop/LoopExitPolarity.cs",
            ["Kernels.PhiBreakAtTop"],
            [
                "PhiBreakAtTop: 3105,3104,2303,3103,3903,2302,2702,3102",
                "PhiBreakNoCounter: 31,31,23,31,39,23,27,31",
                "GotoLoop: 3105,3104,2303,3103,3903,2302,2702,3102",
                "LoadBreakAtTop: 903,100,200,902,701,500,901,700",
                "LoadEqualBreak: 0,1,2,3,4,5,6,7",
                "CallBreakAtTop: 404,403,402,401,400,601,600,1306",
                "BoolCallBreak: 103,900,501,1100,302,1300,701,1500",
            ],
            new CompilationProperties().WithMode(mode));
    }

    [SkippableTheory]
    [MemberData(nameof(TestTypes.CompilationModes), MemberType = typeof(TestTypes))]
    public async Task LoopExitPolarityDivergent_ProducesCorrectOutput(
        CompilationMode mode)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicLoop/LoopExitPolarityDivergent.cs",
            ["Kernels.ForBreak"],
            [
                "ForBreak: 5,4,3,2,1,0,0,0",
                "CompoundBreak: 6306,6305,501,6304,7904,500,1301,6303",
            ],
            new CompilationProperties().WithMode(mode));
    }

    [SkippableFact]
    public async Task DivergentLoop_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicLoop/DivergentLoop.cs",
            ["Kernels.DivergentLoopKernel"],
            ["0", "1", "3", "6"]);
    }

    [SkippableFact]
    public async Task LoopWithBreak_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicLoop/LoopWithBreak.cs",
            ["Kernels.LoopWithBreakKernel"],
            ["15", "15", "15", "15"]);
    }

    [SkippableFact]
    public async Task LoopWithContinue_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicLoop/LoopWithContinue.cs",
            ["Kernels.LoopWithContinueKernel"],
            ["25", "25", "25", "25"]);
    }

    [SkippableFact]
    public async Task DivergentBreak_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicLoop/DivergentBreak.cs",
            ["Kernels.DivergentBreakKernel"],
            ["1", "6", "10", "10", "15", "21", "21", "28"]);
    }

    [SkippableFact]
    public async Task CountedReduction_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicLoop/CountedReduction.cs",
            ["Kernels.CountedReductionKernel"],
            [
                "74973", "75091", "74973", "75023", "74973", "75091", "74973", "75023",
                "74973", "75091", "74973", "75023"
            ]);
    }

    [SkippableFact]
    public async Task ConstantNest_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicLoop/ConstantNest.cs",
            ["Kernels.ConstantNestKernel"],
            [
                "224", "2240", "4256", "6272", "8288", "10304", "12320", "14336",
                "16352", "224", "2240", "4256"
            ]);
    }

    [SkippableFact]
    public async Task DoWhileDigits_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicLoop/DoWhileDigits.cs",
            ["Kernels.DoWhileDigitsKernel"],
            [
                "701", "1305", "2805", "1605", "3105", "1905", "2505", "2205", "3705",
                "701", "1305", "2805"
            ]);
    }

    [SkippableFact]
    public async Task WhileLoadSearch_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicLoop/WhileLoadSearch.cs",
            ["Kernels.WhileLoadSearchKernel"],
            ["0", "14", "28", "42", "56", "70", "84", "98", "11", "25", "39", "53"]);
    }

    [SkippableFact]
    public async Task WhileExitRecompute_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicLoop/WhileExitRecompute.cs",
            ["Kernels.WhileExitRecomputeKernel"],
            [
                "11003", "8012", "5026", "2045", "30069", "15013", "12027", "9046",
                "6070", "3099", "19023", "16042"
            ]);
    }

    [SkippableFact]
    public async Task WhileExitReload_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicLoop/WhileExitReload.cs",
            ["Kernels.WhileExitReloadKernel"],
            [
                "21130", "29301", "37542", "4853", "13234", "21135", "29306", "37547",
                "4858", "13239", "21140", "29311"
            ]);
    }

    [SkippableFact]
    public async Task DoWhileLiveOutStore_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BasicLoop/DoWhileLiveOutStore.cs",
            ["Kernels.SumKernel"],
            [
                "29,30,31,32,33,34,35,36",
                "217,218,219,220,221,222,223,224",
                "29,27,31,29,33,31,35,33",
                "29,41,32,34,42,49,37,44",
                "1,1,1,1,1,1,1,1",
                "3,12,9,0,5,14,2,10,7,11,1,8,13,29,15,6",
            ]);
    }
}
