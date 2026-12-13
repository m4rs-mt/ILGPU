// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ArrayViewExecutionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;
using RoslynOptimizationLevel = Microsoft.CodeAnalysis.OptimizationLevel;

namespace ILGPUC.Tests.ExecutionTests;

public abstract class ArrayViewExecutionTests : ExecutionTestBase
{
    protected ArrayViewExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task LoadStore_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/LoadStore.cs",
            ["Kernels.LoadStoreKernel"],
            ["10", "20", "30", "40"]);
    }

    [SkippableFact]
    public async Task Length_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/Length.cs",
            ["Kernels.LengthKernel"],
            ["8", "8", "8", "8"]);
    }

    [SkippableFact]
    public async Task IsValid_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/IsValid.cs",
            ["Kernels.IsValidKernel"],
            ["1", "1", "1", "1"]);
    }

    [SkippableFact]
    public async Task SubView_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/SubView.cs",
            ["Kernels.SubViewKernel"],
            ["30", "40", "-1", "-1"]);
    }

    /// <summary>
    /// Casting a view between element types of different sizes rescales its
    /// length by sizeof(source) / sizeof(target), for widening, narrowing and
    /// same-size casts, and for views that differ per lane.
    /// </summary>
    [SkippableTheory]
    [MemberData(nameof(TestTypes.OptLevels), MemberType = typeof(TestTypes))]
    public async Task Cast_ProducesCorrectOutput(OptimizationLevel opt)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/Cast.cs",
            ["Kernels.CastKernel", "Kernels.PerLaneCastKernel"],
            ["4", "32", "4", "8", "4", "3", "4", "2", "117835012", "4 2 4 2"],
            new CompilationProperties(OptimizationLevel: opt));
    }

    /// <summary>
    /// The members of the empty view and of a default view are constants:
    /// their lengths are zero and they are not valid, also for sub views and
    /// casts of them.
    /// </summary>
    [SkippableTheory]
    [MemberData(nameof(TestTypes.OptLevels), MemberType = typeof(TestTypes))]
    public async Task EmptyView_ProducesCorrectOutput(OptimizationLevel opt)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/EmptyView.cs",
            [
                "Kernels.EmptyIntLengthKernel",
                "Kernels.EmptyMembersKernel",
                "Kernels.DefaultMembersKernel",
            ],
            [
                "0 0 0 0",
                "0 0 0 0 0 0 0", "0 0 0 0 0 0 0",
                "0 0 0 0 0 0 0", "0 0 0 0 0 0 0",
            ],
            new CompilationProperties(OptimizationLevel: opt));
    }

    [SkippableFact]
    public async Task SubViewSelect_ProducesCorrectOutput()
    {
        // data[i] = 3 * i + 1; thread t selects data[0..32) (even t) or
        // data[32..48) (odd t)
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/SubViewSelect.cs",
            [
                "Kernels.SelectKernel",
                "Kernels.IfElseKernel",
                "Kernels.HelperKernel",
                "Kernels.AtomicKernel",
                "Kernels.ContiguousKernel",
            ],
            [
                "132", "10016", "732", "10616",
                "32001", "16100", "32007", "16106",
                "33", "116", "39", "122",
                "1", "3", "0", "0", "2", "4", "0", "0",
                "132", "732", "10016", "10616",
            ]);
    }

    [SkippableFact]
    public async Task PerLaneViewHelper_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/PerLaneViewHelper.cs",
            ["Kernels.PerLaneViewHelperKernel"],
            ["3 3 11 7", "3 2 3 4 11 6 7 8"]);
    }

    [SkippableFact]
    public async Task PerLaneViewReturn_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/PerLaneViewReturn.cs",
            ["Kernels.PerLaneViewReturnKernel"],
            [
                "0 24 3 27 6 30 9 33",
                "0 3 6 9 100 102 104 106 24 27 30 33 101 103 105 107"
            ]);
    }

    [SkippableFact]
    public async Task PerLaneLocalArrays_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/PerLaneLocalArrays.cs",
            ["Kernels.PerLaneLocalArraysKernel"],
            ["5 28 27 50 49 72 71 94"]);
    }

    [SkippableFact]
    public async Task PerLaneSubViews_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/PerLaneSubViews.cs",
            ["Kernels.PerLaneSubViewsKernel"],
            [
                "0 24 3 27 6 30 9 33",
                "0 3 6 9 100 102 104 106 24 27 30 33 101 103 105 107"
            ]);
    }

    [SkippableFact]
    public async Task PerLaneViewParameters_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/PerLaneViewParameters.cs",
            ["Kernels.PerLaneViewParametersKernel"],
            [
                "0 24 3 27 6 30 9 33",
                "0 3 6 9 100 102 104 106 24 27 30 33 101 103 105 107"
            ]);
    }

    [SkippableFact]
    public async Task PerLaneViewLength_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/PerLaneViewLength.cs",
            ["Kernels.PerLaneViewLengthKernel"],
            ["3303 5508 3303 5508"]);
    }

    [SkippableFact]
    public async Task PerLaneViewAtomic_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/PerLaneViewAtomic.cs",
            ["Kernels.PerLaneViewAtomicKernel"],
            ["0 16 0 20"]);
    }

    [SkippableFact]
    public async Task PerLaneViewLoop_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/PerLaneViewLoop.cs",
            ["Kernels.PerLaneViewLoopKernel"],
            ["801 702 603 504 801 702 603 504"]);
    }

    /// <summary>
    /// Unsafe.AsPointer converts references to a view element and to a local into
    /// pointers to them.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public async Task AsPointer_ProducesCorrectOutput(OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/AsPointer.cs",
            ["Kernels.AsPointerKernel"],
            ["110 121 132 143"],
            new CompilationProperties { OptimizationLevel = level });
    }

    /// <summary>
    /// A reference to a view element is stored through and passed to a helper
    /// after other elements were stored, which keeps the index of the element
    /// in use until the last access through the reference.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public async Task ElementRefStore_ProducesCorrectOutput(OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/ElementRefStore.cs",
            ["Kernels.ElementRefStoreKernel"],
            ["10 30 8", "20 40 8", "10 40 8", "20 30 8"],
            new CompilationProperties { OptimizationLevel = level });
    }

    /// <summary>
    /// A StackedAllocationHelper places each allocation at the next offset after the
    /// previous one that is aligned to the element size, so that values written
    /// through the views land in disjoint parts of the region and nothing is written
    /// past the allocated bytes.
    /// </summary>
    [SkippableFact]
    public async Task StackedAllocation_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/StackedAllocation.cs",
            ["Kernels.StackedAllocationKernel"],
            [
                "28 2 1 3 1 | 10 20 4294967326 40 41 42 50 | 0",
                "28 2 1 3 1 | 11 21 4294967327 41 42 43 51 | 0",
                "28 2 1 3 1 | 12 22 4294967328 42 43 44 52 | 0",
                "28 2 1 3 1 | 13 23 4294967329 43 44 45 53 | 0",
            ]);
    }

    /// <summary>
    /// Zero-length allocations of a StackedAllocationHelper return empty views and
    /// leave the allocated bytes unchanged, also after the region has been filled.
    /// </summary>
    [SkippableFact]
    public async Task StackedAllocationZeroLength_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/StackedAllocationZeroLength.cs",
            ["Kernels.StackedAllocationZeroLengthKernel"],
            ["0 1 1 0 8 8 0 | 1 2", "0 1 1 0 8 8 0 | 2 3"]);
    }

    /// <summary>
    /// AlignTo splits a view into the elements before the first element at an
    /// aligned address and the remaining elements, for views of bytes, ints, shorts,
    /// longs and 12-byte structures, for a view of shared memory, and for views that
    /// differ per thread.
    /// </summary>
    [SkippableTheory]
    [MemberData(nameof(TestTypes.OptLevels), MemberType = typeof(TestTypes))]
    public async Task AlignTo_ProducesCorrectOutput(OptimizationLevel opt)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/AlignTo.cs",
            [
                "Kernels.AlignToKernel",
                "Kernels.SharedAlignToKernel",
                "Kernels.PerLaneAlignToKernel",
            ],
            [
                "1 15 3 4", "11 21 5 16", "0 8 -1 8", "2 0 1 -1",
                "3 3 4 16", "1 7 6 8", "0 3 -1 12", "1 3 8 16", "5 11 3 8",
                "0 7 6 5 4 3 2 1", "24 17 18 19 20 21 22 23",
                "-1 0 0 0 0 0 0 0", "0 7 6 5 4 3 2 1",
            ],
            new CompilationProperties(OptimizationLevel: opt));
    }

    /// <summary>
    /// A StackedAllocationHelper over a region that starts at an odd address places
    /// each allocation at the next address that is aligned to its element size.
    /// </summary>
    [SkippableTheory]
    [MemberData(nameof(TestTypes.OptLevels), MemberType = typeof(TestTypes))]
    public async Task StackedAllocationUnaligned_ProducesCorrectOutput(
        OptimizationLevel opt)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/StackedAllocationUnaligned.cs",
            ["Kernels.StackedAllocationUnalignedKernel"],
            [
                "25 1 2 1 1 | a0 00 00 01 02 03 04 05 06 07 08 00 00 00 00 09 0a 0b " +
                    "0c 0d 0e 0f 10 11 12 00 | 0",
                "23 1 2 1 1 | a1 01 02 03 04 05 06 07 08 00 00 00 00 09 0a 0b 0c 0d " +
                    "0e 0f 10 11 12 00 00 00 | 0",
                "21 1 2 1 1 | a2 00 00 01 02 03 04 05 06 07 08 09 0a 0b 0c 0d 0e 0f " +
                    "10 11 12 00 00 00 00 00 | 0",
                "19 1 2 1 1 | a3 01 02 03 04 05 06 07 08 09 0a 0b 0c 0d 0e 0f 10 11 " +
                    "12 00 00 00 00 00 00 00 | 0",
            ],
            new CompilationProperties(OptimizationLevel: opt));
    }

    /// <summary>
    /// A StackedAllocationHelper returns an empty view for an allocation that does
    /// not fit into its region behind the padding to its aligned address, and keeps
    /// the allocated bytes unchanged, so that nothing is written past the region.
    /// Allocations that fit are placed as before.
    /// </summary>
    [SkippableTheory]
    [MemberData(nameof(TestTypes.OptLevels), MemberType = typeof(TestTypes))]
    public Task StackedAllocationOverflow_ReturnsEmptyViews(OptimizationLevel opt) =>
        VerifyStackedAllocationOverflowAsync(
            new CompilationProperties(OptimizationLevel: opt));

    /// <summary>
    /// The same in Release mode, which drops the assertions of kernels.
    /// </summary>
    [SkippableFact]
    public Task StackedAllocationOverflow_Release_ReturnsEmptyViews() =>
        VerifyStackedAllocationOverflowAsync(
            new CompilationProperties().WithMode(CompilationMode.Release));

    private Task VerifyStackedAllocationOverflowAsync(CompilationProperties props) =>
        VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/StackedAllocationOverflow.cs",
            ["Kernels.StackedAllocationOverflowKernel"],
            [
                "3 1 0 1 0 0 | a0 11 12 00 00 00 00 00 00 00 00 00 | 0",
                "3 1 0 1 0 0 | a1 11 12 00 00 00 00 00 00 00 00 00 | 0",
                "11 1 1 0 0 0 | a2 00 00 09 0a 0b 0c 0d 0e 0f 10 00 | 0",
                "11 1 1 1 0 0 | a3 09 0a 0b 0c 0d 0e 0f 10 11 12 00 | 0",
            ],
            props);

    /// <summary>
    /// nint and nuint values in dense views and an ArrayView&lt;nint&gt; are
    /// computed with as 64-bit integers, also beyond 32 bits, and a view of
    /// nint that the kernel does not use is passed, too. The expected values
    /// are those of .NET.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task NativeIntegerViews_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/NativeIntegerViews.cs",
            ["Kernels.NativeIntegerKernel"],
            [
                "14", "28", "14", "-22",
                "26", "72", "12884901914", "51539607574",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// A helper that is not inlined returns a tuple of views, whose views the
    /// kernel writes through. The runtime layout of tuples of views, which hold
    /// references on the host, was taken for their layout in kernels.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task ViewTuples_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/ViewTuples.cs",
            ["Kernels.SplitKernel"],
            ["0 30 60 91 121 151 181 211 241", "9"],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// AlignTo16 and AlignTo split sub-views at different offsets of a buffer
    /// into a prefix and a main view whose device address is aligned, also views
    /// shorter than their unaligned part, views of 12-byte elements, whose size
    /// does not divide the alignment, and empty views; no backend lowered or
    /// emitted the split. The expected values follow from the alignment of the
    /// allocations (16 bytes) and, for the 12-byte elements, from an address the
    /// kernel aligns to 32 bytes: the number of bytes to the next address whose
    /// bits of the alignment minus one are zero, divided by the element size, at
    /// most the length. The program also compares the views of the first two
    /// kernels with those AlignTo returns on the host, which agree for these
    /// alignments on every backend but OpenCL.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task AlignToSubViews_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        static string Buffer(int offset, int length, int prefix) =>
            string.Join(" ", Enumerable.Range(0, 24).Select(i =>
                i < offset || i >= offset + length ? 0
                : i < offset + prefix ? 100 + i - offset
                : 200 + i - offset - prefix));
        static string Tri(int alignment, int offset, int length)
        {
            int misalignment = offset * 12 & (alignment - 1);
            int prefix = Math.Min(
                (misalignment == 0 ? 0 : alignment - misalignment) / 12,
                length);
            return string.Join(" ", new[] { prefix, length - prefix }.Concat(
                Enumerable.Range(0, length).Select(i =>
                    i < prefix ? 100 + i : 200 + i - prefix)));
        }
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/AlignToSubViews.cs",
            ["Kernels.AlignTo16Kernel", "Kernels.AlignToKernel", "Kernels.TriKernel"],
            [
                "0 16 True", Buffer(0, 16, 0), "0 16 True", Buffer(0, 16, 0),
                "1 15 True", Buffer(3, 16, 1), "1 15 True", Buffer(3, 16, 1),
                "2 14 True", Buffer(6, 16, 2), "0 16 True", Buffer(6, 16, 0),
                "2 0 True", Buffer(1, 2, 2), "1 1 True", Buffer(1, 2, 1),
                Tri(16, 0, 4), Tri(16, 1, 4), Tri(16, 2, 4), Tri(16, 3, 4),
                Tri(16, 3, 0), Tri(16, 1, 0),
                Tri(24, 0, 4), Tri(24, 1, 4), Tri(24, 2, 4), Tri(24, 3, 4),
                Tri(24, 3, 0), Tri(24, 1, 0),
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// AlignTo splits views at the same element in kernels and on the host also
    /// for alignments above the page size: the host aligned the CPU address of
    /// Metal buffers, while kernels align their GPU address. On OpenCL, the
    /// host cannot align views above the base address alignment of buffers.
    /// </summary>
    [SkippableFact]
    public async Task AlignToDevice_ProducesCorrectOutput()
    {
        string line = Backend == BackendType.OpenCL
            ? "unsupported unsupported"
            : "True True";
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/AlignToDevice.cs",
            ["Kernels.AlignToKernel"],
            Enumerable.Repeat(line, 8).ToArray());
    }

    /// <summary>
    /// AsAligned16 and AsAligned return the sub-views they are given unchanged:
    /// aligned sub-views, like they do on the host for the same sub-views, and
    /// sub-views whose device address is not aligned, as kernels do not evaluate
    /// the assertion that checks the alignment (see
    /// <c>ArrayViewIRTests.AsAligned_AssertsAlignment</c>); no backend emitted the
    /// aligned view. Assertions are enabled.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task AsAligned_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/AsAligned.cs",
            ["Kernels.AsAligned16Kernel", "Kernels.AsAlignedKernel"],
            AsAlignedOutput,
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// AsAligned16 and AsAligned return the sub-views they are given unchanged
    /// with assertions disabled, which remove the assertion that checks the
    /// alignment.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public async Task AsAligned_WithoutAssertions_ProducesCorrectOutput(
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/AsAligned.cs",
            ["Kernels.AsAligned16Kernel", "Kernels.AsAlignedKernel"],
            AsAlignedOutput,
            new CompilationProperties
            {
                OptimizationLevel = level,
                EnableAssertions = false,
            });
    }

    /// <summary>
    /// The output of the AsAligned program: 8 elements written through the view at
    /// offsets 0, 4 and 2 of the buffer, which are aligned, and at offsets 1, 2
    /// and 3, which are not.
    /// </summary>
    private static readonly string[] AsAlignedOutput =
    [
        "8 True", AsAlignedBuffer(0), "8 True", AsAlignedBuffer(4),
        "8 True", AsAlignedBuffer(2),
        "8", AsAlignedBuffer(1), "8", AsAlignedBuffer(2), "8", AsAlignedBuffer(3),
    ];

    private static string AsAlignedBuffer(int offset) =>
        string.Join(" ", Enumerable.Range(0, 16).Select(i =>
            i < offset || i >= offset + 8 ? 0 : 100 + i - offset));

    [SkippableTheory]
    [InlineData(OptimizationLevel.O0, RoslynOptimizationLevel.Release)]
    [InlineData(OptimizationLevel.O1, RoslynOptimizationLevel.Release)]
    [InlineData(OptimizationLevel.O2, RoslynOptimizationLevel.Release)]
    [InlineData(OptimizationLevel.O0, RoslynOptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.O1, RoslynOptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.O2, RoslynOptimizationLevel.Debug)]
    public async Task UniformViewLength_ProducesCorrectOutput(
        OptimizationLevel level,
        RoslynOptimizationLevel programOptimization)
    {
        // The lengths, extents and strides of views that are the same in all
        // lanes combined with the lane index, data[i] = i + 1
        await VerifyProgramOutputAsync(
            "TestPrograms/ArrayView/UniformViewLength.cs",
            [
                "Kernels.IntLengthKernel",
                "Kernels.LengthKernel",
                "Kernels.SumViewKernel",
                "Kernels.HelperKernel",
                "Kernels.HelperLengthKernel",
                "Kernels.SubViewKernel",
                "Kernels.View2DKernel",
            ],
            [
                "0 8 16 24",
                "8 16 24 32",
                "36 37 38 39",
                "360 368 376 384",
                "3 11 19 27",
                "500 505 510 515",
                "4240 4242 4244 4246",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }
}
