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
}
