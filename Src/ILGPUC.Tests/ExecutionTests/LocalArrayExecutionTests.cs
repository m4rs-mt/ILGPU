// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LocalArrayExecutionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;
using RoslynOptimizationLevel = Microsoft.CodeAnalysis.OptimizationLevel;

namespace ILGPUC.Tests.ExecutionTests;

public abstract class LocalArrayExecutionTests : ExecutionTestBase
{
    protected LocalArrayExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task WriteRead_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/WriteRead.cs",
            ["Kernels.WriteReadKernel"],
            ["10", "20", "30", "40"]);
    }

    /// <summary>
    /// Kernels whose thread storage may start at address 0 still run, on Metal
    /// through a compiled kernel that tells the runtime.
    /// </summary>
    [SkippableFact]
    public async Task WriteReadWithoutNullSafeLocals_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/WriteRead.cs",
            ["Kernels.WriteReadKernel"],
            ["10", "20", "30", "40"],
            new CompilationProperties { EnableMetalNullSafeLocals = false });
    }

    [SkippableFact]
    public async Task Length_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/Length.cs",
            ["Kernels.LengthKernel"],
            ["5", "5", "5", "5"]);
    }

    [SkippableFact]
    public async Task Accumulate_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/Accumulate.cs",
            ["Kernels.AccumulateKernel"],
            ["6", "6", "6", "6"]);
    }

    /// <summary>
    /// The scratch buffer must be private per thread. The other programs in this
    /// family write thread-independent values, so a backend that shares one buffer
    /// across threads (or across the lanes of a vectorized CPU group) still yields
    /// the right answer; this one does not.
    /// </summary>
    [SkippableFact]
    public async Task ThreadVaryingScratch_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/ThreadVaryingScratch.cs",
            ["Kernels.ThreadVaryingScratchKernel"],
            ["0", "11", "22", "33"]);
    }

    /// <summary>
    /// fixed statements on arrays, which test the array for null, compiled in
    /// Debug and in Release. At O0, the pointer to the first element is merged
    /// with the null pointer of an empty array in a phi, also for arrays whose
    /// length is not a constant, also through a void pointer, and the pointer
    /// pinned on an empty array is compared with null.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    public async Task FixedArray_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/FixedArray.cs",
            [
                "Kernels.FixedArrayKernel",
                "Kernels.FixedSelectKernel",
                "Kernels.FixedVoidKernel",
            ],
            [
                "0", "11", "22", "33",
                "6", "46", "86", "126",
                "-2", "-2", "-2", "-2",
                "606", "303", "1414", "707",
                "-7", "-7", "-7", "-7",
                "6", "3", "14", "7",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// A fixed statement on the null array of a default structure and on a
    /// local array, whose pointers flow into two pointer phis of one block with
    /// the null pointer, one uniform and one per thread. At O0, both phis take
    /// the null pointer when the block is entered.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release)]
    [InlineData(RoslynOptimizationLevel.Debug)]
    public async Task FixedNullPointers_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/FixedNullPointers.cs",
            ["Kernels.FixedNullPointersKernel"],
            ["-10", "-9", "-8", "-7"],
            new CompilationProperties { OptimizationLevel = OptimizationLevel.O0 },
            programOptimization);
    }

    [SkippableFact]
    public async Task IndexCompute_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/IndexCompute.cs",
            ["Kernels.IndexComputeKernel"],
            ["100", "200", "300", "400"]);
    }

    [SkippableFact]
    public async Task FloatType_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/FloatType.cs",
            ["Kernels.FloatArrayKernel"],
            ["1.5", "2.5", "3.5", "4.5"]);
    }

    [SkippableFact]
    public async Task AllocateInLoop_ProducesCorrectOutput()
    {
        // A fresh zeroed array per iteration: the elements sum up to i + 3
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/AllocateInLoop.cs",
            ["Kernels.AllocateInLoopKernel"],
            ["1271", "1271", "1271", "1271"]);
    }

    [SkippableFact]
    public async Task AllocateInHelperInLoop_ProducesCorrectOutput()
    {
        // A fresh zeroed array per helper call, also when inlined into a loop
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/AllocateInHelperInLoop.cs",
            ["Kernels.AllocateInHelperInLoopKernel"],
            ["1271", "1271", "1271", "1271"]);
    }

    /// <summary>
    /// Local memory per thread in 1D, 2D and 3D and in a helper that is not
    /// inlined, for several group sizes.
    /// </summary>
    [SkippableFact]
    public async Task LocalMemoryPerThread_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/LocalMemoryPerThread.cs",
            ["Kernels.LocalPerThreadKernel"],
            [
                "local 1D mismatches 0",
                "local helper mismatches 0",
                "local 2D mismatches 0",
                "local 3D mismatches 0",
            ]);
    }

    /// <summary>
    /// References that select one of two elements of a local array per thread,
    /// at constant indices and at an index that is not a constant, and a field
    /// of one of two elements of a local array of structures. At O0, the
    /// element addresses, and the field addresses derived from them, flow into
    /// a phi.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task RefSelect_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/RefSelect.cs",
            [
                "Kernels.RefSelectKernel",
                "Kernels.RefSelectIndexKernel",
                "Kernels.RefFieldSelectKernel",
            ],
            [
                "10", "2", "30", "4",
                "11", "2", "30", "4",
                "10", "2", "30", "4",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// The pointer pinned on a local array stored to a pointer local and to a
    /// structure whose addresses escape to helpers that are not inlined, also
    /// when the array is held in a structure field, and to a view of structures.
    /// These hold generic pointers to local memory, which Metal and OpenCL
    /// reject (see GenericAddressSpaceTests). At O1 and O2, the pointer is
    /// selected by a predicate before it is stored.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task FixedPointerHelpers_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        RequireCapability(Backend, BackendCapability.GenericAddressSpace);
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/FixedPointerHelpers.cs",
            [
                "Kernels.AdvanceKernel",
                "Kernels.AdvanceRefKernel",
                "Kernels.AdvanceReturnKernel",
                "Kernels.FieldArrayKernel",
                "Kernels.HolderKernel",
                "Kernels.StoredHolderKernel",
            ],
            [
                "10", "11", "12", "13",
                "20", "21", "22", "23",
                "30", "31", "32", "33",
                "40", "41", "42", "43",
                "50", "51", "52", "53",
                "60", "61", "62", "63",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// The pointer pinned on a local array stored to a pointer local and to a
    /// structure whose addresses are taken but do not escape, which stay in
    /// local memory on every backend. At O1 and O2, the pointer is selected by
    /// a predicate before it is stored.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task FixedPointerLocal_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/FixedPointerLocal.cs",
            ["Kernels.PointerLocalKernel", "Kernels.HolderLocalKernel"],
            [
                "10", "11", "12", "13",
                "20", "21", "22", "23",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// References to elements of local arrays passed to helpers that are not
    /// inlined: at an index that is not a constant, as an in reference, at a
    /// constant index and forwarded to another helper, to a field of an element
    /// of a local array of structures, elements of two local arrays, and an
    /// element of a local array and a plain local passed to the same helper.
    /// Metal and OpenCL need the helper parameters in local memory, which only
    /// the lowering of the arrays reveals.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task RefHelper_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/RefHelper.cs",
            [
                "Kernels.RefHelperKernel",
                "Kernels.InHelperKernel",
                "Kernels.ConstantRefHelperKernel",
                "Kernels.FieldRefHelperKernel",
                "Kernels.TwoArraysRefHelperKernel",
                "Kernels.ArrayAndLocalRefHelperKernel",
            ],
            [
                "10", "110", "210", "310",
                "10", "12", "14", "16",
                "27", "37", "47", "57",
                "1", "111", "221", "331",
                "202", "1312", "2422", "3532",
                "101", "221", "341", "461",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// References to elements of local arrays returned from helpers that are
    /// not inlined: written through directly and through a ref local, to a
    /// field of an element of a local array of structures, taken and returned
    /// by a helper, also to a field, passed to another helper, and returned
    /// from two local arrays on two paths. Metal and OpenCL need the return
    /// types of the helpers in local memory.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task RefReturn_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/RefReturn.cs",
            [
                "Kernels.ReturnRefKernel",
                "Kernels.FieldReturnRefKernel",
                "Kernels.PassRefKernel",
                "Kernels.TwoArraysReturnRefKernel",
            ],
            [
                "17", "117", "217", "317",
                "3", "113", "223", "333",
                "601", "703", "805", "907",
                "10", "2", "30", "4",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// References to an element of a local array and to an element of a view
    /// pass through the same helper or are returned by one helper on different
    /// paths. Backends without generic pointers reject these kernels.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    public async Task MixedRefHelper_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        RequireCapability(Backend, BackendCapability.GenericAddressSpace);
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/MixedRefHelper.cs",
            [
                "Kernels.ArrayAndViewRefHelperKernel",
                "Kernels.ArrayOrViewReturnRefKernel",
            ],
            ["2", "13", "24", "35", "1", "12", "23", "34"],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Array initializers of primitive types and enums, which the C# compiler
    /// copies from constant data with RuntimeHelpers.InitializeArray, failed
    /// with internal compiler errors. The arrays hold the elements of .NET,
    /// also for enums with byte and ulong underlying types and when they are
    /// written or created in a loop; a two-element initializer is filled with
    /// element stores.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task Initializers_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/Initializers.cs",
            [
                "Kernels.IntegerTablesKernel",
                "Kernels.FloatTableKernel",
                "Kernels.WritesKernel",
            ],
            [
                "1", "200", "3", "255", "5",
                "-1", "2", "-128", "127", "-5",
                "-300", "2", "-32768", "32767", "5",
                "1", "65535", "3", "40000", "5",
                "97", "90", "48", "233", "65535",
                "-1", "100000", "-2147483648", "2147483647", "7",
                "1", "4000000000", "3", "4294967295", "5",
                "-1", "1099511627776", "-9223372036854775808", "9223372036854775807", "9",
                "1", "-1", "3", "-9223372036854775808", "5",
                "1", "0", "0", "1", "1",
                "1", "0", "6", "5", "2",
                "200", "1", "200", "200", "1",
                "-1", "0", "1099511627776", "-1", "0",
                "1.5", "-2.25", "3E+38", "0.1", "1024",
                "80", "110", "160", "230", "120",
                "1490", "2090", "1490", "1290", "1490",
                "3", "4", "3", "4", "3",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// An array initializer of doubles holds the elements of .NET.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task InitializerDouble_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        RequireCapability(Backend, BackendCapability.Float64);
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/InitializerDouble.cs",
            ["Kernels.DoubleTableKernel"],
            ["0.1", "-2.5", "1E+300", "3", "-0.5"],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// A 2048-byte array initializer holds the elements of .NET, and an
    /// initializer of 1100 ints in a loop, whose array is not cleared in every
    /// iteration, starts from its initial elements in every iteration.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task InitializerLarge_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/InitializerLarge.cs",
            ["Kernels.LargeTableKernel", "Kernels.LargeLoopTableKernel"],
            [
                "3", "4", "5", "6", "6",
                "214893", "214893", "214893", "214893", "214893",
                "243096", "246096", "249096", "252096", "255096",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Spans over a local variable, created from its address or a reference to
    /// it, are read and written at constant indices, and the lengths of empty
    /// spans are read, while spans over arrays are rejected.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task PointerSpans_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/PointerSpans.cs",
            ["Kernels.PointerSpansKernel"],
            [
                "6", "7", "8", "9",
                "7", "8", "9", "10",
                "1", "1", "1", "1",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Loops copy the elements of a local array of structures holding arrays, and
    /// the structures nested in these elements, into locals, in helpers that are
    /// not inlined and in the kernel. Their sums flow into the phis of the loop
    /// headers, whose lowering rewrote the loads of the elements before the
    /// addresses of the elements were lowered, which failed with an internal
    /// compiler error. The expected values are those of .NET.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task StructElementCopies_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LocalArray/StructElementCopies.cs",
            ["Kernels.StructElementCopyKernel"],
            [
                "14 618 8",
                "34 638 14",
                "54 658 20",
                "74 678 26",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Constant stores into a local array in a loop, a pattern for which some
    /// versions of Apple's GPU compiler fail to create the Metal pipeline with
    /// an internal compiler error. The Metal runtime then compiles the source
    /// embedded next to the binary again without optimizations, so the kernel
    /// runs on every version: where the GPU compiler has no such error, the
    /// first attempt succeeds. The program loads the kernel on two
    /// accelerators: where the first one compiled it again, the second one
    /// compiles it without optimizations right away.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public async Task ConstantStores_ProducesCorrectOutput(OptimizationLevel level)
    {
        var result = await RunProgramAsync(
            "TestPrograms/LocalArray/ConstantStores.cs",
            ["Kernels.ConstantStoresKernel"],
            new CompilationProperties
            {
                OptimizationLevel = level,
                EmbedKernelSource = true,
            });

        Assert.False(result.TimedOut, "Test program timed out");
        Assert.Equal(0, result.ExitCode);
        OutputVerifier.Verify(
            result.StdOutLines,
            ["28718", "28719", "28720", "28721", "28718", "28719", "28720", "28721"]);

        // A crash of the compiler service may come and go, so only internal
        // compiler errors make the second load unoptimized
        int retries = CountTraceMessages(
            result.StdErr,
            "compiling it again without optimizations");
        int unoptimizedLoads = CountTraceMessages(
            result.StdErr,
            "without optimizations right away");
        if (!result.StdErr.Contains("GPU compiler crashed", StringComparison.Ordinal))
        {
            Assert.InRange(retries, 0, 1);
            Assert.Equal(retries, unoptimizedLoads);
        }
    }

    private static int CountTraceMessages(string output, string message)
    {
        int count = 0;
        for (
            int index = output.IndexOf(message, StringComparison.Ordinal);
            index >= 0;
            index = output.IndexOf(message, index + 1, StringComparison.Ordinal))
        {
            ++count;
        }
        return count;
    }
}
