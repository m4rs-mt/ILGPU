// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: PointerArithmeticExecutionTests.cs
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

/// <summary>
/// Pointer arithmetic in Debug and Release IL: Release IL converts pointers to
/// untyped native integers (conv.u) before moving them by byte offsets.
/// </summary>
public abstract class PointerArithmeticExecutionTests : ExecutionTestBase
{
    protected PointerArithmeticExecutionTests(
        ITestOutputHelper output,
        BackendType backend)
        : base(output, backend) { }

    // Pointers to locals move by elements and untyped addresses by bytes,
    // also when a condition selects between them and when they move backward,
    // as in p -= 2, p-- and p - (nint)2. Pointers moved by bytes keep their
    // pointer types, so that a condition can select them together with other
    // pointers. The uint indices stay below 2^31, and byte offsets that are
    // products of 32-bit integers wrap in 32 bits.
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    public async Task LocalPointers_ProduceCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/PointerArithmetic/LocalPointers.cs",
            [
                "Kernels.LocalOffsetsKernel",
                "Kernels.IndexKernel",
                "Kernels.MoveKernel",
                "Kernels.IntBackKernel",
                "Kernels.DifferenceKernel",
                "Kernels.SelectOffsetKernel",
                "Kernels.WrappedOffsetKernel",
            ],
            [
                "49", "89", "129", "169",
                "26", "160", "66", "86",
                "3510", "6740", "9930", "13180",
                "123", "112", "131", "123",
                "192", "202", "212", "222",
                "104222", "33333", "304222", "33333",
                "10", "20", "30", "40",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    // (byte*)p + 1 on an int pointer read the first byte, as the byte offset 1
    // was divided by the size of int. Pointers to padded structures move by
    // elements, and byte offsets such as (nint)i * 4 of byte pointers must not
    // overflow on 32 bits, and neither must b - int.MinValue, also when the
    // offset is a native integer made from an integer.
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    public async Task TypedPointers_ProduceCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/PointerArithmetic/TypedPointers.cs",
            [
                "Kernels.BytesKernel",
                "Kernels.ElementTypesKernel",
                "Kernels.StructElementsKernel",
                "Kernels.HelperKernel",
                "Kernels.NativeIntOffsetKernel",
                "Kernels.LargeOffsetsKernel",
                "Kernels.NegativeOffsetsKernel",
                "Kernels.NativeBytesKernel",
                "Kernels.StructOffsetsKernel",
            ],
            [
                "40240", "33250", "32260", "31270",
                "52", "96", "248", "172",
                "15", "94", "35", "134",
                "23", "43", "63", "83",
                "10", "40", "3", "40",
                "4294967296", "17179869200", "4294967304", "4294967270",
                "2147483648", "2147483648", "2147483648", "2147483647",
                "21474836481", "21474836482", "21474836473", "21474836474",
                "2110", "13331", "4330", "15551",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    // Unsafe.AsRef of a readonly reference failed to compile, as its library
    // body only throws, and so did Unsafe.Subtract. Subtracting int.MinValue
    // elements moves a reference forward.
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    public async Task UnsafeReferences_ProduceCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/PointerArithmetic/UnsafeReferences.cs",
            [
                "Kernels.AsRefKernel",
                "Kernels.AsRefPointerKernel",
                "Kernels.SubtractKernel",
                "Kernels.SubtractMinValueKernel",
            ],
            [
                "160", "260", "360", "460",
                "21", "41", "61", "81",
                "13451", "23452", "33453", "43454",
                "22145", "43245", "64345", "85445",
                "17179869184", "17179869184", "17179869176", "17179869176",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    // Unsafe.Add of an untyped pointer moved it by bytes instead of elements of
    // its type argument.
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release)]
    [InlineData(RoslynOptimizationLevel.Debug)]
    public async Task UntypedPointerOffsets_ProduceCorrectOutput(
        RoslynOptimizationLevel programOptimization)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/PointerArithmetic/UntypedPointerOffsets.cs",
            ["Kernels.AddKernel"],
            ["102", "203", "304", "405"],
            programOptimization: programOptimization);
    }

    // Unsafe.AddByteOffset, Unsafe.SubtractByteOffset, Unsafe.AreSame and
    // Unsafe.SkipInit were rejected as not supported, as their library bodies
    // only throw. Byte offsets also move references into the halves of an int and
    // keep the address space of shared memory and of locals.
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    public async Task UnsafeMembers_ProduceCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/PointerArithmetic/UnsafeMembers.cs",
            [
                "Kernels.ByteOffsetKernel",
                "Kernels.HalfWordKernel",
                "Kernels.AreSameKernel",
                "Kernels.SkipInitKernel",
                "Kernels.SharedByteOffsetKernel",
                "Kernels.LocalByteOffsetKernel",
                "Kernels.LocalHalfWordKernel",
            ],
            [
                "54321", "65432", "76543", "87654",
                "17", "27", "37", "47",
                "131079", "196615", "262151", "327687",
                "13", "5", "13", "5",
                "10", "23", "36", "49",
                "11", "22", "33", "44",
                "9900200", "9901211", "9902222", "9903233",
                "65541", "131077", "196613", "262149",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }
}
