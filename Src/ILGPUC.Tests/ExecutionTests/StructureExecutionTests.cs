// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StructureExecutionTests.cs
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

public abstract class StructureExecutionTests : ExecutionTestBase
{
    protected StructureExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    /// <summary>
    /// Struct parameters of 1 KB, 4 KB, 5 KB, 16 KB and 32 KB are passed to the
    /// kernel unchanged. Metal sets at most 4 KB of data directly in a command
    /// encoder: the launcher passes larger parameters in temporary buffers
    /// instead of aborting the process. The other backends have smaller,
    /// device-dependent limits (CUDA up to 32,764 bytes on newer GPUs), so that
    /// these parameters are limited to the CPU and Metal; the 1 KB parameter runs
    /// on every backend in <see cref="SmallParameters_ProducesCorrectOutput"/>.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task LargeParameters_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        Skip.IfNot(
            Backend is BackendType.CPU or BackendType.Metal,
            $"{Backend} does not take parameters of 32 KB");
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/LargeParameters.cs",
            [
                "Kernels.Kernel1K",
                "Kernels.Kernel4K",
                "Kernels.Kernel5K",
                "Kernels.Kernel16K",
                "Kernels.Kernel32K",
            ],
            ["1K ok", "4K ok", "5K ok", "16K ok", "32K ok"],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    [SkippableFact]
    public async Task StructFieldAccess_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/StructFieldAccess.cs",
            ["Kernels.StructFieldAccessKernel"],
            ["142", "142", "142", "142"]);
    }

    /// <summary>
    /// Structures that wrap a single unsigned byte, ushort or char, also nested,
    /// are zero-extended when they are loaded and widened, while the wrapper of a
    /// signed byte stays sign-extended.
    /// </summary>
    [SkippableFact]
    public async Task ByteWrapperLoads_ZeroExtendUnsignedWrappers()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/ByteWrapperLoads.cs",
            ["Kernels.WrapperKernel"],
            ["mismatches 0"]);
    }

    /// <summary>
    /// Int128, UInt128 and decimal values, and structures holding them, are
    /// copied unchanged through views, locals, fields, parameters and helpers.
    /// </summary>
    [SkippableFact]
    public async Task WideValueCopies_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/WideValueCopies.cs",
            ["Kernels.CopyKernel", "Kernels.BuildKernel", "Kernels.StructKernel"],
            ["True", "True", "True"]);
    }

    /// <summary>
    /// Structures holding views next to Int128 and UInt128 values failed with
    /// internal compiler errors on stores of these values, since the types of
    /// structures whose views changed their address spaces or were lowered were
    /// rebuilt from their flattened fields, which aligned the values to 8 instead
    /// of 16 bytes. Their values, and decimal and long-and-byte values next to
    /// views, are stored and loaded unchanged.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0, RoslynOptimizationLevel.Release)]
    [InlineData(OptimizationLevel.O1, RoslynOptimizationLevel.Release)]
    [InlineData(OptimizationLevel.O2, RoslynOptimizationLevel.Release)]
    [InlineData(OptimizationLevel.O0, RoslynOptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.O2, RoslynOptimizationLevel.Debug)]
    public async Task WideViewHolders_ProducesCorrectOutput(
        OptimizationLevel level,
        RoslynOptimizationLevel programOptimization)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/WideViewHolders.cs",
            [
                "Kernels.ChooseKernel",
                "Kernels.LoopKernel",
                "Kernels.HelperKernel",
                "Kernels.OuterKernel",
                "Kernels.SharedKernel",
            ],
            ["True", "True", "True", "True", "True"],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Static readonly Int128 and UInt128 values, and structures holding them,
    /// failed with internal compiler errors, since their values were built
    /// from type information without fields. Their values and those of decimal
    /// fields are inlined with all their bits.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0, RoslynOptimizationLevel.Release)]
    [InlineData(OptimizationLevel.O2, RoslynOptimizationLevel.Release)]
    [InlineData(OptimizationLevel.O1, RoslynOptimizationLevel.Debug)]
    public async Task StaticWideValues_ProducesCorrectOutput(
        OptimizationLevel level,
        RoslynOptimizationLevel programOptimization)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/StaticWideValues.cs",
            ["Kernels.ValueKernel", "Kernels.StructKernel", "Kernels.TableKernel"],
            ["True", "True", "True"],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    [SkippableFact]
    public async Task StructPassByValue_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/StructPassByValue.cs",
            ["Kernels.StructPassByValueKernel"],
            ["1253", "1253", "1253", "1253"]);
    }

    /// <summary>
    /// Struct parameters with signed byte and unsigned fields are passed by value.
    /// </summary>
    [SkippableFact]
    public async Task StructPassByValueFields_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/StructPassByValueFields.cs",
            ["Kernels.StructPassByValueFieldsKernel"],
            ["8000059693", "8000059694", "8000059695", "8000059696"]);
    }

    /// <summary>
    /// Struct parameters that contain an explicitly sized struct are passed by
    /// value with the host offsets of the fields behind the nested struct.
    /// </summary>
    [SkippableFact]
    public async Task StructPassByValueSized_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/StructPassByValueSized.cs",
            ["Kernels.StructPassByValueSizedKernel"],
            ["6543", "6544", "6545", "6546"]);
    }

    /// <summary>
    /// Tests local struct construction with per-field writes.
    /// Exercises LoadFieldAddress on local alloca — the vectorized LFA
    /// path on CPU. GPU backends handle this through the shared code generator.
    /// </summary>
    [SkippableFact]
    public async Task StructLocalBuild_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/StructLocalBuild.cs",
            ["Kernels.StructLocalBuildKernel"],
            ["10", "10", "10", "10"]);
    }

    /// <summary>
    /// In-place updates of struct fields stored in a buffer go through the
    /// field address, which must use the field's byte offset.
    /// </summary>
    [SkippableFact]
    public async Task StructFieldAddress_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/StructFieldAddress.cs",
            ["Kernels.StructFieldAddressKernel"],
            ["0", "1", "13", "1", "2", "23", "2", "3", "33", "3", "4", "43"]);
    }

    /// <summary>
    /// In-place updates of struct fields behind alignment padding go through
    /// field addresses that include the padding.
    /// </summary>
    [SkippableFact]
    public async Task StructFieldAddressPadding_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/StructFieldAddressPadding.cs",
            ["Kernels.StructFieldAddressPaddingKernel"],
            ["11 3000 18 130", "12 3003 19 131", "13 3006 20 132", "14 3009 21 133"]);
    }

    /// <summary>
    /// A nested struct keeps its alignment within the flattened outer struct
    /// so that device and host layouts agree.
    /// </summary>
    [SkippableFact]
    public async Task NestedStructLayout_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/NestedStructLayout.cs",
            ["Kernels.NestedStructLayoutKernel"],
            ["7", "1", "2", "3", "9", "7", "2", "4", "6", "9"]);
    }

    /// <summary>
    /// Structures whose packing and explicit sizes keep all fields at their
    /// natural alignments have the host layout on the device, in views and as
    /// by-value parameters.
    /// </summary>
    [SkippableFact]
    public async Task PackedStructLayout_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/PackedStructLayout.cs",
            [
                "Kernels.Pack4NaturalKernel",
                "Kernels.Pack1BytesKernel",
                "Kernels.Pack8Kernel",
                "Kernels.WithPack1IntsKernel",
                "Kernels.WithSizedKernel",
                "Kernels.FieldAddressKernel",
                "Kernels.ByValueKernel",
            ],
            [
                "12 4 24 12 32",
                "Pack4NaturalKernel ok",
                "Pack1BytesKernel ok",
                "Pack8Kernel ok",
                "WithPack1IntsKernel ok",
                "WithSizedKernel ok",
                "FieldAddressKernel ok",
                "ByValueKernel ok",
            ]);
    }

    /// <summary>
    /// Instance methods on a readonly record struct in a kernel local receive
    /// their receiver by reference from local memory.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public async Task RecordStructInstanceCall_ProducesCorrectOutput(
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/RecordStructInstanceCall.cs",
            ["Kernels.PackKernel", "Kernels.DistanceKernel"],
            [
                "16909060", "33752069", "50595078", "67438087",
                "16909060", "84281112", "16909060", "84281112",
            ],
            new CompilationProperties { OptimizationLevel = level });
    }

    /// <summary>
    /// ==, != and Equals of KernelIndex, KernelSize and XMath.IntegerParts compare
    /// their fields, also through IEquatable{T}, for negative values and for long
    /// fields that differ only in their upper 32 bits. GetHashCode returns the hash
    /// code a record generates.
    /// </summary>
    [SkippableFact]
    public async Task RecordStructEquality_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/RecordStructEquality.cs",
            ["Kernels.RecordStructEqualityKernel"],
            [
                "29", "29", "29", "-1521134293", "-1521134293", "-1521134295",
                "2", "2", "29", "-1521134293", "-1521134293", "-1521134295",
                "2", "2", "2", "-1521134293", "-1521134293", "-1521134295",
                "2", "2", "2", "0", "0", "0",
                "29", "29", "29", "-1", "-1", "1521134294",
                "18", "18", "2", "0", "0", "-626349354",
                "2", "2", "2", "984263124", "984263124", "984263117",
                "18", "18", "2", "-268435580", "-268435580", "1252698707",
            ]);
    }

    /// <summary>
    /// A struct whose only field is a pointer or reference has the IR type of that
    /// pointer, and a read of its field from a struct value gives the pointer itself
    /// instead of dereferencing the value as the address of the struct.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0, RoslynOptimizationLevel.Release)]
    [InlineData(OptimizationLevel.O1, RoslynOptimizationLevel.Release)]
    [InlineData(OptimizationLevel.O2, RoslynOptimizationLevel.Release)]
    [InlineData(OptimizationLevel.O1, RoslynOptimizationLevel.Debug)]
    public async Task PointerStructValue_ProducesCorrectOutput(
        OptimizationLevel level,
        RoslynOptimizationLevel programOptimization)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/PointerStructValue.cs",
            ["Kernels.HelperKernel", "Kernels.RefKernel", "Kernels.RefHelperKernel"],
            ["1 8 15 22", "1 8 15 22", "1 8 15 22"],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Views of structs holding a pointer and views of nint addresses: every thread
    /// stores the address of an input element into the view and reads the element
    /// back through it.
    /// </summary>
    [SkippableFact]
    public async Task PointerStructView_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/PointerStructView.cs",
            [
                "Kernels.HolderKernel",
                "Kernels.TaggedHolderKernel",
                "Kernels.AddressKernel",
            ],
            ["8 15 22 1", "8 16 24 4", "8 15 22 1"]);
    }

    /// <summary>
    /// A struct holds the address of a local or of a field of a local struct, and
    /// the kernel reads the local through it: the stored address keeps the local in
    /// memory, also when the pointer or reference is the only field of the struct.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0, RoslynOptimizationLevel.Release)]
    [InlineData(OptimizationLevel.O1, RoslynOptimizationLevel.Release)]
    [InlineData(OptimizationLevel.O2, RoslynOptimizationLevel.Release)]
    [InlineData(OptimizationLevel.O1, RoslynOptimizationLevel.Debug)]
    public async Task LocalAddressInStruct_ProducesCorrectOutput(
        OptimizationLevel level,
        RoslynOptimizationLevel programOptimization)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/LocalAddressInStruct.cs",
            [
                "Kernels.ConstructorKernel",
                "Kernels.InitializerKernel",
                "Kernels.HelperKernel",
                "Kernels.PaddedKernel",
                "Kernels.RefKernel",
                "Kernels.StructFieldKernel",
                "Kernels.FieldAddressKernel",
            ],
            [
                "1 8 15 22",
                "1 8 15 22",
                "1 8 15 22",
                "1 8 15 22",
                "1 8 15 22",
                "1 8 15 22",
                "1 8 15 22",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// A struct with a pointer field and a second field is carried through a loop
    /// that assigns the address of a local to its pointer field.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O1, RoslynOptimizationLevel.Release)]
    [InlineData(OptimizationLevel.O2, RoslynOptimizationLevel.Release)]
    [InlineData(OptimizationLevel.O1, RoslynOptimizationLevel.Debug)]
    public async Task PointerFieldLoop_ProducesCorrectOutput(
        OptimizationLevel level,
        RoslynOptimizationLevel programOptimization)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/PointerFieldLoop.cs",
            ["Kernels.AssignKernel", "Kernels.SelectKernel"],
            ["1 12 23 34 45 56 67 78", "1 12 16 28 35 48 58 72"],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Fields of structs are padded to their alignment, such as in structs holding
    /// a pointer and an int or ints and longs, and the fields of the second of two
    /// such structs in a local struct are read through a pointer to the first one.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public async Task PointerFieldPadding_ProducesCorrectOutput(OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/PointerFieldPadding.cs",
            ["Kernels.HelperKernel", "Kernels.LocalKernel", "Kernels.IntLongKernel"],
            ["7 8 9 10", "7 8 9 10", "7 8 9 10"],
            new CompilationProperties { OptimizationLevel = level });
    }

    /// <summary>
    /// Structs point to their own type, directly or through another struct, and
    /// kernels follow these pointers to locals, also from struct values and
    /// through a struct whose only field points to itself.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0, RoslynOptimizationLevel.Release)]
    [InlineData(OptimizationLevel.O1, RoslynOptimizationLevel.Release)]
    [InlineData(OptimizationLevel.O2, RoslynOptimizationLevel.Release)]
    [InlineData(OptimizationLevel.O1, RoslynOptimizationLevel.Debug)]
    public async Task SelfReferentialPointer_ProducesCorrectOutput(
        OptimizationLevel level,
        RoslynOptimizationLevel programOptimization)
    {
        RequireCapability(Backend, BackendCapability.GenericAddressSpace);
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/SelfReferentialPointer.cs",
            [
                "Kernels.ListKernel",
                "Kernels.ValueKernel",
                "Kernels.SelfKernel",
                "Kernels.MutualKernel",
            ],
            ["111 112 113 114", "7 8 9 10", "0 2 4 6", "100 101 102 103"],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// A struct parameter of 1 KB is passed to the kernel unchanged on every
    /// backend.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    public async Task SmallParameters_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/SmallParameters.cs",
            ["Kernels.Kernel1K"],
            ["1K ok"],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Fields of a structure nested four times are read, written, referenced
    /// and copied. GPU backends emitted a field of a field of a nested structure
    /// as a field of a primitive field, which failed to compile natively. The
    /// expected values are those of .NET.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task DeepNestedStructs_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/DeepNestedStructs.cs",
            ["Kernels.DeepNestedKernel"],
            ["4030", "14013", "5231", "15573", "6432", "17133", "7633", "18693"],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// The leaf fields of struct parameters that nest structures several levels
    /// deep, also built as nested halves, are read from copies, calls and
    /// references at their flat positions. The loads of the fields of nested
    /// structures counted the managed fields of the nested types instead of the
    /// fields of the IR and loaded fields of primitive fields.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task NestedParameterFields_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/NestedParameterFields.cs",
            [
                "Kernels.SmallKernel",
                "Kernels.MediumKernel",
                "Kernels.LargeKernel",
                "Kernels.HelperKernel",
                "Kernels.HalvesKernel",
            ],
            ["small ok", "medium ok", "large ok", "helper ok", "halves ok"],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Interop.OffsetOf of fields that follow nested structures with explicit
    /// sizes or nested tuples gives the offsets of the host, and loads at these
    /// offsets read the fields. The offsets counted the padding fields of the
    /// nested structures as fields and pointed into the padding. The sizes of
    /// structures holding nested tuples, which the runtime aligns to 8 bytes,
    /// and the stride of their buffers are those of the host, too.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task FieldOffsets_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/FieldOffsets.cs",
            ["Kernels.FieldOffsetKernel"],
            [
                "16 16 2 2 2",
                "20 20 3 3 3",
                "12 12 7 7 7",
                "16 16 11 11 11",
                "40 40 21 21 21",
                "24 24 16 16 24 24 48 48",
                "25 25 25",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// A structure parameter holding views of structures, of tuples and of
    /// integers behind other fields reads and writes the elements of the views.
    /// The CPU launcher wrote views of structures over the first field of the
    /// structure, which crashed with a NullReferenceException. The expected
    /// values are those of .NET.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task ViewFieldParameters_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/ViewFieldParameters.cs",
            ["Kernels.ViewFieldKernel"],
            [
                "13 2 2 14 2 5 2 9 15",
                "11 17",
                "13 19",
                "118 119",
                "(14, (24, 23)) (20, (33, 26))",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Static readonly values whose kernel types hold padding fields keep their
    /// data: the elements of a fixed buffer behind its first element, which the
    /// kernel type holds as padding fields, and the fields of tuples that the
    /// runtime pads, of an explicitly sized structure and of a generic structure
    /// holding a tuple. Filling the padding fields of all structures with zeros
    /// replaced the elements of fixed buffers with zeros. The expected values
    /// are those of .NET.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task StaticPaddedValues_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/StaticPaddedValues.cs",
            ["Kernels.StaticKernel"],
            ["1 2 3 4 9 1 2 4 1 6 120 7 8 9 10 12"],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Static readonly inline arrays, of integers, of structures with padding, of
    /// inline arrays and of a generic element type, and a structure holding them
    /// keep the values of all of their elements.
    /// Inline arrays repeat their element field in the kernel type, and every
    /// element of their constants was read from this field, which holds the first
    /// element. The expected values are those of .NET.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task StaticInlineArrays_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/StaticInlineArrays.cs",
            ["Kernels.StaticKernel"],
            [
                "10 11 12 13",
                "7 1 2 3 4 9",
                "20 30 21 31 22 32",
                "10 11 12 13",
                "60 61 62 63 70 71 72 73",
                "40 50 41 51",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Structure parameters holding views of tuples and of structures that no
    /// value of the kernel uses compile and launch, whether the kernel leaves them
    /// unused or reads only the fields next to the views. The element types of
    /// these views were not declared in the generated source, which failed to
    /// compile on the CPU. The expected values are those of .NET.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task UnusedViewParameters_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/UnusedViewParameters.cs",
            [
                "Kernels.UnusedKernel",
                "Kernels.FieldKernel",
            ],
            [
                "6 7 8 9",
                "345 346 347 348",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Elements of inline arrays are read through read-only references: static
    /// readonly fields, ref readonly locals and in parameters, with constant and
    /// dynamic indices, through read-only spans and with foreach loops, and written
    /// through spans and references of a local inline array and through the
    /// references <c>Unsafe.AsRef</c> returns, also fields of structures with
    /// padding through a span of them. The read-only paths call
    /// <c>Unsafe.AsRef</c>, and dynamic indices go through span indexers, whose
    /// bounds checks failed as exceptions in kernels. The expected values are those
    /// of .NET.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task InlineArrayReads_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Structure/InlineArrayReads.cs",
            ["Kernels.ReadKernel", "Kernels.WriteKernel", "Kernels.PairWriteKernel"],
            [
                "12 10 51 11 13 10 23 26 104 92 4646 1955",
                "12 11 52 21 22 21 44 25 114 172 8646 1955",
                "12 12 53 31 31 32 65 24 124 252 12646 1955",
                "12 13 51 41 40 43 86 23 134 332 16646 1955",
                "1010 11 12 113",
                "31 1021 122 23",
                "52 131 1032 33",
                "173 41 42 1043",
                "20 1030 42 31 22 32",
                "20 30 21 1030 45 32",
                "42 28 21 31 22 1032",
                "20 1030 45 31 22 29",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }
}
