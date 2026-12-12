// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AtomicExecutionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;
using RoslynOptimizationLevel = Microsoft.CodeAnalysis.OptimizationLevel;

namespace ILGPUC.Tests.ExecutionTests;

public abstract class AtomicExecutionTests : ExecutionTestBase
{
    protected AtomicExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task AtomicAdd_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/AtomicAdd.cs",
            ["Kernels.AtomicAddKernel"],
            ["4"]);
    }

    [SkippableFact]
    public async Task AtomicMax_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/AtomicMax.cs",
            ["Kernels.AtomicMaxKernel"],
            ["99"]);
    }

    [SkippableFact]
    public async Task AtomicMin_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/AtomicMin.cs",
            ["Kernels.AtomicMinKernel"],
            ["5"]);
    }

    [SkippableFact]
    public async Task AtomicMinMaxLong_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Int64AtomicMinMax);
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/AtomicMinMaxLong.cs",
            ["Kernels.AtomicMinMaxLongKernel"],
            ["-2000", "1000"]);
    }

    [SkippableFact]
    public async Task AtomicExchange_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/AtomicExchange.cs",
            ["Kernels.AtomicExchangeKernel"],
            ["42"]);
    }

    /// <summary>
    /// Unsigned and float atomics, mapped to native atomics where the target
    /// has them and to compare-and-swap loops otherwise.
    /// </summary>
    [SkippableFact]
    public async Task AtomicUnsignedFloat_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/AtomicUnsignedFloat.cs",
            ["Kernels.AtomicUnsignedFloatKernel"],
            [
                "10", "2147483651", "2147483648", "4294967280", "4026531840",
                "15", "3735928559", "2415919104",
                "5", "2.5", "-2", "7.25", "3.5", "4", "4.5",
            ]);
    }

    /// <summary>
    /// Interlocked.CompareExchange takes the value before the comparand, the
    /// reverse of Atomic.CompareExchange: a location that equals the comparand
    /// is replaced, one that only equals the value is kept.
    /// </summary>
    [SkippableFact]
    public async Task InterlockedCompareExchange_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/InterlockedCompareExchange.cs",
            ["Kernels.InterlockedCompareExchangeKernel"],
            [
                "5", "3", "7", "3",
                "2684354560", "2952790016", "2415919104", "2952790016",
                "5.5", "3.25", "7.5", "3.25",
            ]);
    }

    /// <summary>
    /// Interlocked.CompareExchange of long, ulong, double, nint and nuint values.
    /// The library implements the nint and nuint overloads with the long one.
    /// </summary>
    [SkippableFact]
    public async Task InterlockedCompareExchange64_ProducesCorrectOutput()
    {
        RequireCapability(
            Backend,
            BackendCapability.Int64Atomics | BackendCapability.Float64);
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/InterlockedCompareExchange64.cs",
            ["Kernels.InterlockedCompareExchange64Kernel"],
            [
                "8589934597", "12884901891", "4294967303", "12884901891",
                "11529215046068469760", "12682136550675316736",
                "10376293541461622784", "12682136550675316736",
                "5.5", "3.25", "7.5", "3.25",
                "5", "3", "7", "3",
                "2", "4", "6", "4",
            ]);
    }

    /// <summary>
    /// Interlocked.CompareExchange and Interlocked.Exchange of byte, sbyte, short
    /// and ushort values at the positions of their 32-bit words that the program
    /// names (see its header). The other values of the words are kept.
    /// </summary>
    [SkippableFact]
    public async Task InterlockedSmallCompareExchange_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/InterlockedSmallCompareExchange.cs",
            ["Kernels.InterlockedSmallCompareExchangeKernel"],
            [
                "1", "2", "3", "4", "5", "6", "8",
                "-1", "-128", "4",
                "1000", "-1", "-32768", "7",
                "65535", "40000", "4",
                "10 20 3 255 128 6 7 254",
                "5 2 -128 -7",
                "-1 -5 12345 7",
                "1 2 40000 60000",
            ]);
    }

    /// <summary>
    /// Compare-exchange loops of many threads on byte and ushort counters that
    /// share 32-bit words, and exchanges of neighboring values: no update is lost.
    /// </summary>
    [SkippableFact]
    public async Task InterlockedSmallCompareExchangeLoop_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/InterlockedSmallCompareExchangeLoop.cs",
            ["Kernels.InterlockedSmallCompareExchangeLoopKernel"],
            [
                "32", "32", "32", "32", "32", "32", "32", "32",
                "64", "64", "64", "64",
                "256", "256",
            ]);
    }

    /// <summary>
    /// Compare-exchange loops and exchanges of the threads of each group on byte
    /// and ushort values in shared memory.
    /// </summary>
    [SkippableFact]
    public async Task InterlockedSmallShared_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/InterlockedSmallShared.cs",
            ["Kernels.InterlockedSmallSharedKernel"],
            ["mismatches 0"]);
    }

    /// <summary>
    /// Interlocked.Read of long and ulong values is an atomic 64-bit load that
    /// keeps the values.
    /// </summary>
    [SkippableFact]
    public async Task InterlockedRead_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Int64Atomics);
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/InterlockedRead.cs",
            ["Kernels.InterlockedReadKernel"],
            [
                "4294967303", "-8589934590", "4294967303", "-8589934590",
                "18446744069414584321", "4294967296",
                "18446744069414584321", "4294967296",
            ]);
    }

    [SkippableFact]
    public async Task AtomicAddInLoop_ProducesCorrectOutput()
    {
        // Three increments per thread: the last returns 2, the counter ends at 3
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/AtomicAddInLoop.cs",
            ["Kernels.AtomicAddInLoopKernel"],
            ["23", "23", "23", "23"]);
    }

    /// <summary>
    /// A float atomic max in a branch whose result flows into the join of an
    /// if/else, lowered to a compare-and-swap loop where the target has no native
    /// float max.
    /// </summary>
    [SkippableFact]
    public async Task AtomicMaxJoin_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/AtomicMaxJoin.cs",
            ["Kernels.AtomicMaxJoinKernel"],
            ["2", "1"]);
    }

    /// <summary>
    /// A custom atomic built with Atomic.MakeAtomic in a branch whose result flows
    /// into the join of an if/else.
    /// </summary>
    [SkippableFact]
    public async Task MakeAtomicJoin_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/MakeAtomicJoin.cs",
            ["Kernels.MakeAtomicJoinKernel"],
            ["2", "1", "5"]);
    }

    /// <summary>
    /// The target of a float atomic max, read after the atomic and passed to a
    /// second atomic max in a branch, holds the value the first atomic stored where
    /// both are lowered to compare-and-swap loops.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public async Task AtomicMaxReadBack_ProducesCorrectOutput(OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/AtomicMaxReadBack.cs",
            ["Kernels.AtomicMaxReadBackKernel"],
            ["5", "5", "5"],
            new CompilationProperties { OptimizationLevel = level });
    }

    /// <summary>
    /// The target of a custom atomic built with Atomic.MakeAtomic, read after the
    /// atomic and passed to a second custom atomic in a branch, holds the value the
    /// first atomic stored.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public async Task MakeAtomicReadBack_ProducesCorrectOutput(OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/MakeAtomicReadBack.cs",
            ["Kernels.MakeAtomicReadBackKernel"],
            ["5", "5", "5"],
            new CompilationProperties { OptimizationLevel = level });
    }

    /// <summary>
    /// Atomics on the elements of a thread-local array, which only their thread can
    /// access: Metal has no atomics in the thread address space, so they run as plain
    /// accesses of the thread-private memory.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public async Task AtomicLocal_ProducesCorrectOutput(OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/AtomicLocal.cs",
            ["Kernels.AtomicLocalKernel"],
            ["5 2 8 9 7 6 1 6 9", "5 2 8 9 7 6 1 6 9"],
            new CompilationProperties { OptimizationLevel = level });
    }

    /// <summary>
    /// A compare-exchange on a float in thread-local memory compares bits like the
    /// one on global memory: a NaN matches itself and -0.0 does not match +0.0.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public async Task AtomicLocalFloat_ComparesBits(OptimizationLevel level)
    {
        const string line = "2147483647 -2147483648 0 1065353216 -2147483648 1077936128";
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/AtomicLocalFloat.cs",
            ["Kernels.AtomicLocalFloatKernel"],
            [line, line],
            new CompilationProperties { OptimizationLevel = level });
    }

    /// <summary>
    /// Custom atomics built with Atomic.MakeAtomic whose operations capture a kernel
    /// parameter, locals, a struct, a view or several variables.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public async Task MakeAtomicCaptures_ProducesCorrectOutput(OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/MakeAtomicCaptures.cs",
            [
                "Kernels.MakeAtomicCaptureParameterKernel",
                "Kernels.MakeAtomicCaptureLocalKernel",
                "Kernels.MakeAtomicCaptureStructKernel",
                "Kernels.MakeAtomicCaptureViewKernel",
                "Kernels.MakeAtomicCapturePerThreadKernel",
                "Kernels.MakeAtomicCaptureSeveralKernel",
            ],
            ["25", "33", "29", "41", "57", "11", "49"],
            new CompilationProperties { OptimizationLevel = level });
    }

    /// <summary>
    /// Custom atomics built with Atomic.MakeAtomic whose capturing operations are
    /// passed to helpers or created in them, are local functions, capture a
    /// variable of a nested scope, are applied twice, are created in a branch, or
    /// work on floats.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public async Task MakeAtomicCaptureHelpers_ProducesCorrectOutput(
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/MakeAtomicCaptureHelpers.cs",
            [
                "Kernels.MakeAtomicCaptureHelperKernel",
                "Kernels.MakeAtomicCaptureLocalFunctionKernel",
                "Kernels.MakeAtomicCaptureCompareExchangeKernel",
                "Kernels.MakeAtomicCaptureBranchKernel",
                "Kernels.MakeAtomicCaptureFloatKernel",
            ],
            ["25", "25", "37", "25", "25", "25", "13", "7"],
            new CompilationProperties { OptimizationLevel = level });
    }

    /// <summary>
    /// Custom atomics built with Atomic.MakeAtomic whose compare-exchange operation
    /// is Atomic.CompareExchange, as a method group (also passed through a helper), a
    /// lambda or local function returning it, or a method forwarding to it, on int,
    /// uint and float values.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public async Task MakeAtomicCompareExchange_ProducesCorrectOutput(
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/MakeAtomicCompareExchange.cs",
            [
                "Kernels.MakeAtomicCompareExchangeKernel",
                "Kernels.MakeAtomicCompareExchangeFloatKernel",
            ],
            ["5", "9", "13", "17", "21", "25", "29", "3", "7"],
            new CompilationProperties { OptimizationLevel = level });
    }

    /// <summary>
    /// Custom atomics built with Atomic.MakeAtomic whose compare-exchange operation
    /// is Atomic.CompareExchange, as a method group and as a lambda returning it, on
    /// long and double values.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public async Task MakeAtomicCompareExchange64_ProducesCorrectOutput(
        OptimizationLevel level)
    {
        RequireCapability(Backend, BackendCapability.Int64Atomics);
        RequireCapability(Backend, BackendCapability.Float64Atomics);
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/MakeAtomicCompareExchange64.cs",
            [
                "Kernels.MakeAtomicCompareExchangeInt64Kernel",
                "Kernels.MakeAtomicCompareExchangeFloat64Kernel",
            ],
            ["13", "17", "2", "4"],
            new CompilationProperties { OptimizationLevel = level });
    }

    /// <summary>
    /// Every atomic operation on int, uint and float view elements addressed by a
    /// 64-bit and by a 32-bit element index that differs per thread, and by a
    /// uniform index, compiled in Release and in Debug.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release)]
    [InlineData(RoslynOptimizationLevel.Debug)]
    public async Task AtomicElementIndex32_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/AtomicElementIndex32.cs",
            [
                "Kernels.AtomicLongIndexIntKernel",
                "Kernels.AtomicIntIndexIntKernel",
                "Kernels.AtomicLongIndexUIntKernel",
                "Kernels.AtomicIntIndexUIntKernel",
                "Kernels.AtomicLongIndexFloatKernel",
                "Kernels.AtomicIntIndexFloatKernel",
            ],
            [
                "int long Add: 1 12 23 34 45",
                "int long Add old: 0 10 20 30 40",
                "int long Sub: 9 18 27 36 45",
                "int long Sub old: 10 20 30 40 50",
                "int long Min: -5 -3 -1 0 0",
                "int long Min old: 0 0 0 0 0",
                "int long Max: 0 0 0 1 3",
                "int long Max old: 0 0 0 0 0",
                "int long And: 14 13 11 7 15",
                "int long And old: 15 15 15 15 15",
                "int long Or: 16 17 18 19 20",
                "int long Or old: 16 16 16 16 16",
                "int long Xor: 6 7 4 5 2",
                "int long Xor old: 6 6 6 6 6",
                "int long Exchange: 0 7 14 21 28",
                "int long Exchange old: 100 101 102 103 104",
                "int long CompareExchange: 1000 50 1002 50 1004",
                "int long CompareExchange old: 0 50 2 50 4",
                "int long uniform: 5",
                "int int Add: 1 12 23 34 45",
                "int int Add old: 0 10 20 30 40",
                "int int Sub: 9 18 27 36 45",
                "int int Sub old: 10 20 30 40 50",
                "int int Min: -5 -3 -1 0 0",
                "int int Min old: 0 0 0 0 0",
                "int int Max: 0 0 0 1 3",
                "int int Max old: 0 0 0 0 0",
                "int int And: 14 13 11 7 15",
                "int int And old: 15 15 15 15 15",
                "int int Or: 16 17 18 19 20",
                "int int Or old: 16 16 16 16 16",
                "int int Xor: 6 7 4 5 2",
                "int int Xor old: 6 6 6 6 6",
                "int int Exchange: 0 7 14 21 28",
                "int int Exchange old: 100 101 102 103 104",
                "int int CompareExchange: 1000 50 1002 50 1004",
                "int int CompareExchange old: 0 50 2 50 4",
                "int int uniform: 5",
                "uint long Add: 1 12 23 34 45",
                "uint long Add old: 0 10 20 30 40",
                "uint long Sub: 9 18 27 36 45",
                "uint long Sub old: 10 20 30 40 50",
                "uint long Min: 2147483648 2147483649 2147483650 2147483650 2147483650",
                "uint long Min old: 2147483650 2147483650 2147483650 2147483650 " +
                    "2147483650",
                "uint long Max: 2147483650 2147483650 2147483650 2147483651 2147483652",
                "uint long Max old: 2147483650 2147483650 2147483650 2147483650 " +
                    "2147483650",
                "uint long And: 14 13 11 7 15",
                "uint long And old: 15 15 15 15 15",
                "uint long Or: 16 17 18 19 20",
                "uint long Or old: 16 16 16 16 16",
                "uint long Xor: 6 7 4 5 2",
                "uint long Xor old: 6 6 6 6 6",
                "uint long Exchange: 0 7 14 21 28",
                "uint long Exchange old: 100 101 102 103 104",
                "uint long CompareExchange: 1000 50 1002 50 1004",
                "uint long CompareExchange old: 0 50 2 50 4",
                "uint long uniform: 5",
                "uint int Add: 1 12 23 34 45",
                "uint int Add old: 0 10 20 30 40",
                "uint int Sub: 9 18 27 36 45",
                "uint int Sub old: 10 20 30 40 50",
                "uint int Min: 2147483648 2147483649 2147483650 2147483650 2147483650",
                "uint int Min old: 2147483650 2147483650 2147483650 2147483650 " +
                    "2147483650",
                "uint int Max: 2147483650 2147483650 2147483650 2147483651 2147483652",
                "uint int Max old: 2147483650 2147483650 2147483650 2147483650 " +
                    "2147483650",
                "uint int And: 14 13 11 7 15",
                "uint int And old: 15 15 15 15 15",
                "uint int Or: 16 17 18 19 20",
                "uint int Or old: 16 16 16 16 16",
                "uint int Xor: 6 7 4 5 2",
                "uint int Xor old: 6 6 6 6 6",
                "uint int Exchange: 0 7 14 21 28",
                "uint int Exchange old: 100 101 102 103 104",
                "uint int CompareExchange: 1000 50 1002 50 1004",
                "uint int CompareExchange old: 0 50 2 50 4",
                "uint int uniform: 5",
                "float long Add: 0.5 1.25 2 2.75 3.5",
                "float long Add old: 0 0.25 0.5 0.75 1",
                "float long Sub: 9.5 9.25 9 8.75 8.5",
                "float long Sub old: 10 10.25 10.5 10.75 11",
                "float long Min: -2.5 -1 0 0 0",
                "float long Min old: 0 0 0 0 0",
                "float long Max: 0 0 0.5 2 3.5",
                "float long Max old: 0 0 0 0 0",
                "float long Exchange: 0 0.5 1 1.5 2",
                "float long Exchange old: 100 101 102 103 104",
                "float long CompareExchange: 1000.5 50 1002.5 50 1004.5",
                "float long CompareExchange old: 0 50 2 50 4",
                "float long uniform: 2.5",
                "float int Add: 0.5 1.25 2 2.75 3.5",
                "float int Add old: 0 0.25 0.5 0.75 1",
                "float int Sub: 9.5 9.25 9 8.75 8.5",
                "float int Sub old: 10 10.25 10.5 10.75 11",
                "float int Min: -2.5 -1 0 0 0",
                "float int Min old: 0 0 0 0 0",
                "float int Max: 0 0 0.5 2 3.5",
                "float int Max old: 0 0 0 0 0",
                "float int Exchange: 0 0.5 1 1.5 2",
                "float int Exchange old: 100 101 102 103 104",
                "float int CompareExchange: 1000.5 50 1002.5 50 1004.5",
                "float int CompareExchange old: 0 50 2 50 4",
                "float int uniform: 2.5",
            ],
            programOptimization: programOptimization);
    }

    /// <summary>
    /// Every atomic operation on long, ulong and double view elements addressed by
    /// a 64-bit and by a 32-bit element index that differs per thread, and by a
    /// uniform index, compiled in Release and in Debug.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release)]
    [InlineData(RoslynOptimizationLevel.Debug)]
    public async Task AtomicElementIndex64_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization)
    {
        RequireCapability(
            Backend,
            BackendCapability.Int64Atomics
                | BackendCapability.Int64AtomicMinMax
                | BackendCapability.Float64Atomics);
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/AtomicElementIndex64.cs",
            [
                "Kernels.AtomicLongIndexLongKernel",
                "Kernels.AtomicIntIndexLongKernel",
                "Kernels.AtomicLongIndexULongKernel",
                "Kernels.AtomicIntIndexULongKernel",
                "Kernels.AtomicLongIndexDoubleKernel",
                "Kernels.AtomicIntIndexDoubleKernel",
            ],
            [
                "long long Add: 1 12 23 34 45",
                "long long Add old: 0 10 20 30 40",
                "long long Sub: 9 18 27 36 45",
                "long long Sub old: 10 20 30 40 50",
                "long long Min: -5 -3 -1 0 0",
                "long long Min old: 0 0 0 0 0",
                "long long Max: 0 0 0 1 3",
                "long long Max old: 0 0 0 0 0",
                "long long And: 14 13 11 7 15",
                "long long And old: 15 15 15 15 15",
                "long long Or: 16 17 18 19 20",
                "long long Or old: 16 16 16 16 16",
                "long long Xor: 6 7 4 5 2",
                "long long Xor old: 6 6 6 6 6",
                "long long Exchange: 0 7 14 21 28",
                "long long Exchange old: 100 101 102 103 104",
                "long long CompareExchange: 1000 50 1002 50 1004",
                "long long CompareExchange old: 0 50 2 50 4",
                "long long uniform: 5",
                "long int Add: 1 12 23 34 45",
                "long int Add old: 0 10 20 30 40",
                "long int Sub: 9 18 27 36 45",
                "long int Sub old: 10 20 30 40 50",
                "long int Min: -5 -3 -1 0 0",
                "long int Min old: 0 0 0 0 0",
                "long int Max: 0 0 0 1 3",
                "long int Max old: 0 0 0 0 0",
                "long int And: 14 13 11 7 15",
                "long int And old: 15 15 15 15 15",
                "long int Or: 16 17 18 19 20",
                "long int Or old: 16 16 16 16 16",
                "long int Xor: 6 7 4 5 2",
                "long int Xor old: 6 6 6 6 6",
                "long int Exchange: 0 7 14 21 28",
                "long int Exchange old: 100 101 102 103 104",
                "long int CompareExchange: 1000 50 1002 50 1004",
                "long int CompareExchange old: 0 50 2 50 4",
                "long int uniform: 5",
                "ulong long Add: 1 12 23 34 45",
                "ulong long Add old: 0 10 20 30 40",
                "ulong long Sub: 9 18 27 36 45",
                "ulong long Sub old: 10 20 30 40 50",
                "ulong long Min: 9223372036854775808 9223372036854775809 " +
                    "9223372036854775810 9223372036854775810 9223372036854775810",
                "ulong long Min old: 9223372036854775810 9223372036854775810 " +
                    "9223372036854775810 9223372036854775810 9223372036854775810",
                "ulong long Max: 9223372036854775810 9223372036854775810 " +
                    "9223372036854775810 9223372036854775811 9223372036854775812",
                "ulong long Max old: 9223372036854775810 9223372036854775810 " +
                    "9223372036854775810 9223372036854775810 9223372036854775810",
                "ulong long And: 14 13 11 7 15",
                "ulong long And old: 15 15 15 15 15",
                "ulong long Or: 16 17 18 19 20",
                "ulong long Or old: 16 16 16 16 16",
                "ulong long Xor: 6 7 4 5 2",
                "ulong long Xor old: 6 6 6 6 6",
                "ulong long Exchange: 0 7 14 21 28",
                "ulong long Exchange old: 100 101 102 103 104",
                "ulong long CompareExchange: 1000 50 1002 50 1004",
                "ulong long CompareExchange old: 0 50 2 50 4",
                "ulong long uniform: 5",
                "ulong int Add: 1 12 23 34 45",
                "ulong int Add old: 0 10 20 30 40",
                "ulong int Sub: 9 18 27 36 45",
                "ulong int Sub old: 10 20 30 40 50",
                "ulong int Min: 9223372036854775808 9223372036854775809 " +
                    "9223372036854775810 9223372036854775810 9223372036854775810",
                "ulong int Min old: 9223372036854775810 9223372036854775810 " +
                    "9223372036854775810 9223372036854775810 9223372036854775810",
                "ulong int Max: 9223372036854775810 9223372036854775810 " +
                    "9223372036854775810 9223372036854775811 9223372036854775812",
                "ulong int Max old: 9223372036854775810 9223372036854775810 " +
                    "9223372036854775810 9223372036854775810 9223372036854775810",
                "ulong int And: 14 13 11 7 15",
                "ulong int And old: 15 15 15 15 15",
                "ulong int Or: 16 17 18 19 20",
                "ulong int Or old: 16 16 16 16 16",
                "ulong int Xor: 6 7 4 5 2",
                "ulong int Xor old: 6 6 6 6 6",
                "ulong int Exchange: 0 7 14 21 28",
                "ulong int Exchange old: 100 101 102 103 104",
                "ulong int CompareExchange: 1000 50 1002 50 1004",
                "ulong int CompareExchange old: 0 50 2 50 4",
                "ulong int uniform: 5",
                "double long Add: 0.5 1.25 2 2.75 3.5",
                "double long Add old: 0 0.25 0.5 0.75 1",
                "double long Sub: 9.5 9.25 9 8.75 8.5",
                "double long Sub old: 10 10.25 10.5 10.75 11",
                "double long Min: -2.5 -1 0 0 0",
                "double long Min old: 0 0 0 0 0",
                "double long Max: 0 0 0.5 2 3.5",
                "double long Max old: 0 0 0 0 0",
                "double long Exchange: 0 0.5 1 1.5 2",
                "double long Exchange old: 100 101 102 103 104",
                "double long CompareExchange: 1000.5 50 1002.5 50 1004.5",
                "double long CompareExchange old: 0 50 2 50 4",
                "double long uniform: 2.5",
                "double int Add: 0.5 1.25 2 2.75 3.5",
                "double int Add old: 0 0.25 0.5 0.75 1",
                "double int Sub: 9.5 9.25 9 8.75 8.5",
                "double int Sub old: 10 10.25 10.5 10.75 11",
                "double int Min: -2.5 -1 0 0 0",
                "double int Min old: 0 0 0 0 0",
                "double int Max: 0 0 0.5 2 3.5",
                "double int Max old: 0 0 0 0 0",
                "double int Exchange: 0 0.5 1 1.5 2",
                "double int Exchange old: 100 101 102 103 104",
                "double int CompareExchange: 1000.5 50 1002.5 50 1004.5",
                "double int CompareExchange old: 0 50 2 50 4",
                "double int uniform: 2.5",
            ],
            programOptimization: programOptimization);
    }

    /// <summary>
    /// Every atomic operation on local memory private to every thread: add,
    /// exchange, compare-exchange, min, max, and, or and xor on 32-bit and 64-bit
    /// integers, unsigned integers and floats. No accelerator has atomic
    /// instructions on such memory (nvcc compiles them to a trap, and Metal
    /// rejects them), so the compiler replaces them by plain read-modify-write
    /// operations, which also need no 64-bit atomics.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release)]
    [InlineData(RoslynOptimizationLevel.Debug)]
    public async Task AtomicLocalOperations_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/AtomicLocalOperations.cs",
            [
                "Kernels.IntKernel",
                "Kernels.UIntKernel",
                "Kernels.LongKernel",
                "Kernels.RefKernel",
                "Kernels.FloatKernel",
                "Kernels.WrapKernel",
            ],
            [
                "int 0: 12 17 40 7 7 3 20 4 7 2",
                "int 1: 112 117 40 7 7 3 20 4 7 2",
                "int 2: 212 217 40 7 7 3 20 4 7 2",
                "uint 0: 4294967280 5 2147483648 1 4294967295 17",
                "uint 1: 4294967280 5 2147483648 1 4294967295 17",
                "uint 2: 4294967280 5 2147483648 1 4294967295 17",
                "long 0: -5 1099511627771 -7 -7 77 178 176 2199023255728",
                "long 1: -5 1099511627771 -7 -7 77 178 176 2199023255728",
                "long 2: -5 1099511627771 -7 -7 77 178 176 2199023255728",
                "ref 0: 10 110 20 110 210",
                "ref 1: 21 11 121 11 111",
                "ref 2: 12 112 22 112 212",
                "float 0: 1.5 3.75 8.5 -2 -2 -4 6 NaN 5 -0 -0",
                "float 1: 1.5 3.75 8.5 -2 -2 -4 6 NaN 5 -0 -0",
                "float 2: 1.5 3.75 8.5 -2 -2 -4 6 NaN 5 -0 -0",
                "wrap 0: 2147483647 -2147483647 9223372036854775807 " +
                    "-9223372036854775807",
                "wrap 1: 2147483646 -2147483647 9223372036854775806 " +
                    "-9223372036854775807",
                "wrap 2: 2147483645 -2147483647 9223372036854775805 " +
                    "-9223372036854775807",
            ],
            programOptimization: programOptimization);
    }

    /// <summary>
    /// Atomics on local memory private to every thread at a 64-bit and at a 32-bit
    /// element index, both one that differs per thread and a uniform one.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release)]
    [InlineData(RoslynOptimizationLevel.Debug)]
    public async Task AtomicLocalElementIndex_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Atomics/AtomicLocalElementIndex.cs",
            ["Kernels.AtomicLocalLongIndexKernel", "Kernels.AtomicLocalIntIndexKernel"],
            [
                "long 0: 3002111000 1 11",
                "long 1: 3012101000 2 1",
                "long 2: 13002101000 3 1",
                "long 3: 3002101010 0 1",
                "long 4: 3002111000 1 11",
                "int 0: 3002111000 1 11",
                "int 1: 3012101000 2 1",
                "int 2: 13002101000 3 1",
                "int 3: 3002101010 0 1",
                "int 4: 3002111000 1 11",
            ],
            programOptimization: programOptimization);
    }
}
