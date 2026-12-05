// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ValueTupleExecutionTests.cs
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

public abstract class ValueTupleExecutionTests : ExecutionTestBase
{
    protected ValueTupleExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task TupleCreate_ProducesCorrectOutput()
    {
        // index 0: int=0, float=0; index 1: int=2, float=3;
        // index 2: int=4, float=6; index 3: int=6, float=9
        await VerifyProgramOutputAsync(
            "TestPrograms/ValueTuple/TupleCreate.cs",
            ["Kernels.TupleCreateKernel"],
            ["0", "0", "2", "3", "4", "6", "6", "9"]);
    }

    [SkippableFact]
    public async Task TuplePass_ProducesCorrectOutput()
    {
        // CreateTuple(i, (float)i) = (i+1, i+1.0f), interleaved
        await VerifyProgramOutputAsync(
            "TestPrograms/ValueTuple/TuplePass.cs",
            ["Kernels.TuplePassKernel"],
            ["1", "1", "2", "2", "3", "3", "4", "4"]);
    }

    /// <summary>
    /// Fields of nested tuples, of a 30-element tuple, which C# nests in Rest
    /// fields, and of nested tuples of mixed field sizes are read, written and
    /// referenced. The runtime pads these nested tuples, and the fields of a
    /// nested tuple were taken without its padding, which failed with internal
    /// compiler errors. The expected values are those of .NET.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task NestedTuples_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ValueTuple/NestedTuples.cs",
            [
                "Kernels.NestedTupleKernel",
                "Kernels.LongTupleKernel",
                "Kernels.MixedTupleKernel",
            ],
            [
                "42", "2822", "200", "298", "14128", "105",
                "53", "9933", "1334", "308", "45128", "8589935817",
                "64", "17044", "2468", "318", "76128", "17179871529",
                "75", "24155", "3602", "328", "107128", "25769807241",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Tuples and structures holding tuples in buffers that the host wrote and
    /// reads back, in kernel parameters and in static readonly fields are read
    /// and written at the offsets of the host, and their sizes and field offsets
    /// are those of the host. The runtime aligns tuples beyond the alignments of
    /// their fields, at which kernels laid them out, and static readonly tuples
    /// with padding failed with internal compiler errors. The expected values
    /// are those of .NET.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task HostTuples_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ValueTuple/HostTuples.cs",
            [
                "Kernels.NestedTupleKernel",
                "Kernels.LongTupleKernel",
                "Kernels.MixedTupleKernel",
                "Kernels.FloatTupleKernel",
                "Kernels.LayoutKernel",
            ],
            [
                "11 12 13 14 15 16 17 3 6 7",
                "(111, (112, 113)) (14, (15, 1016)) 2017",
                "11 17 18 19 13 14",
                "(11, 12, 13, 14, 15, 16, 17, 118, 219) 21 (32, 43) 54",
                "11 103079215104 13 14 15 137438953472 18",
                "(12, (103079215106, 16)) 14 (15, (137438953472, 21)) 23",
                "11 13 8 309237645312 10 765 4321",
                "(22, 36, 52)",
                "21 22 23 24 25 26 27 3 6 7",
                "(121, (122, 123)) (24, (25, 1026)) 2027",
                "21 27 28 29 23 24",
                "(21, 22, 23, 24, 25, 26, 27, 128, 229) 31 (42, 53) 64",
                "21 188978561024 23 24 25 223338299392 28",
                "(22, (188978561026, 26)) 24 (25, (223338299392, 31)) 33",
                "21 23 8 309237645312 10 766 4321",
                "(42, 66, 92)",
                "31 32 33 34 35 36 37 3 6 7",
                "(131, (132, 133)) (34, (35, 1036)) 2037",
                "31 37 38 39 33 34",
                "(31, 32, 33, 34, 35, 36, 37, 138, 239) 41 (52, 63) 74",
                "31 274877906944 33 34 35 309237645312 38",
                "(32, (274877906946, 36)) 34 (35, (309237645312, 41)) 43",
                "31 33 8 309237645312 10 767 4321",
                "(62, 96, 132)",
                "16 24 40 24 24 40 8 16 32 8 16 0 8 8 32 16 24 16 10 0",
                "16 24 40 24 24 40 8 16 32 8 16 0 8 8 32 16 24 16 10 0",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// The expected output of <c>TestPrograms/ValueTuple/TupleParameters.cs</c>,
    /// the values .NET computes.
    /// </summary>
    private static readonly string[] TupleParametersOutput =
    [
        "11 13194139533312 13 14 515396075520 16 17 23 1649267441664 25 26 27 " +
            "3848290697216 29 32 33 34 35 36 43 44 45 352187318272 46 47 " +
            "26388279066624 49 50",
        "386 387",
        "26388279071124 26388279071125",
    ];

    /// <summary>
    /// The kernels of <c>TestPrograms/ValueTuple/TupleParameters.cs</c>.
    /// </summary>
    private static readonly string[] TupleParametersKernels =
        ["Kernels.ParameterKernel", "Kernels.ViewWriteKernel"];

    /// <summary>
    /// Kernel parameters of tuples whose fields the runtime reorders by size,
    /// such as (int, long), of structures holding them and of structures
    /// holding views next to padded and reordered tuples are read as the host
    /// passed them. Launchers that marshal parameters field by field paired the
    /// fields in declaration order with the fields of the kernel in runtime
    /// order and dropped the small fields of structures holding views. The
    /// expected values are those of .NET.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task TupleParameters_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ValueTuple/TupleParameters.cs",
            TupleParametersKernels,
            TupleParametersOutput,
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// The program of <see cref="TupleParameters_ProducesCorrectOutput"/>
    /// builds with the native compiler of the backend also without a device:
    /// the launchers that pass structures holding views field by field named
    /// the padding fields of their tuples by their kernel names, which the user
    /// structures do not have.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O2)]
    public async Task TupleParameters_BuildsLaunchers(OptimizationLevel level)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(Backend),
            $"Native compiler for {Backend} is not available on this machine");

        using var builder = new ProgramBuilder(Backend);
        builder.BuildExecutable(
            [GetTestProgramPath("TestPrograms/ValueTuple/TupleParameters.cs")],
            TupleParametersKernels,
            new CompilationProperties { OptimizationLevel = level });
    }

    /// <summary>
    /// Structure parameters holding views next to a nested tuple store the
    /// nested tuple and the whole tuple as values into views. The address-space
    /// inference rebuilt the types of these structures from their flattened
    /// fields, which aligned the nested tuple to 4 instead of 8 bytes and failed
    /// with internal compiler errors on the stores.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task ViewHolderTuples_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ValueTuple/ViewHolderTuples.cs",
            ["Kernels.NestedKernel", "Kernels.PairKernel", "Kernels.WholeKernel"],
            [
                "(2, 3) (2, 3)",
                "1 2",
                "(5, 6) (5, 6)",
                "(1, (2, 3)) (1, (2, 3))",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// A structure parameter holding a view next to tuples with 35 bytes of
    /// padding is passed on Metal, which has 31 buffers for arguments. Metal and
    /// OpenCL passed every padding byte of these structures as an argument of its
    /// own, and the kernel did not compile on Metal. The expected values are
    /// those of .NET.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task PaddedViewHolders_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ValueTuple/PaddedViewHolders.cs",
            ["Kernels.PaddedKernel"],
            ["300647710845 300647710846"],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// The kernels of <c>TestPrograms/ValueTuple/NullableTuples.cs</c>.
    /// </summary>
    private static readonly string[] NullableTuplesKernels =
        [
            "Kernels.BufferKernel",
            "Kernels.LocalKernel",
            "Kernels.ArrayKernel",
            "Kernels.WideKernel",
            "Kernels.NestedBufferKernel",
            "Kernels.LayoutKernel",
        ];

    /// <summary>
    /// Tuples holding Nullable&lt;T&gt; values, such as (byte, int?), and
    /// structures holding them in buffers that the host wrote and reads back, as
    /// locals and in static readonly fields are read and written at the offsets
    /// of the host, and their sizes and field offsets are those of the host,
    /// also for Int128? values, which the runtime places at an offset of 16.
    /// The offsets of these tuples were measured with type arguments that the
    /// runtime does not accept for Nullable&lt;T&gt;, and static readonly
    /// Nullable&lt;T&gt; values were read as their underlying values or as null,
    /// which both failed with internal compiler errors. Static readonly arrays of
    /// Nullable&lt;T&gt; elements, also in tuples and structures, hold their
    /// values and missing values. The expected values are those of .NET.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task NullableTuples_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ValueTuple/NullableTuples.cs",
            NullableTuplesKernels,
            [
                "11 12 13 -2 15 584115552256 18 19 20",
                "12 null 13 1099511627776 17 0 257698037760 18 null 120",
                "21 -1 23 206158430208 25 927712935936 28 -4 30",
                "22 210 23 206158430209 27 1 429496729600 28 null 130",
                "31 32 33 292057776128 35 -3 38 39 40",
                "32 null 33 292057776129 37 2 601295421440 38 null 140",
                "1 0 -2 0 -4 43 -39 -60 68719476736 16",
                "2 -1 1 8589934592 377957122049 43 -39 -60 68719476736 16",
                "3 20 2 17179869184 -2 43 -39 -60 68719476736 16",
                "1 4 5 4 17179869184 6 11 -9",
                "-1 6 -2 9 -3 6 11 -8",
                "3 7 8 14 240518168576 6 11 -7",
                "11 12 111669149696",
                "12 null null",
                "21 -1 -2",
                "22 1 1099511627776",
                "31 32 283467841536",
                "32 null null",
                "11 1 14 1 21 221360928884514619405 " +
                    "19014759003423441022450548080630 7083549724304467820551",
                "12 19014759003423441022450548080630 14 221360928884514619405 116",
                "21 0 24 1 31 0 31691265005705735037417580134380 " +
                    "7083549724304467820551",
                "22 31691265005705735037417580134380 24 null 126",
                "31 1 34 0 41 590295810358705651745 0 7083549724304467820551",
                "32 null 34 590295810358705651745 136",
                "16 0 4 24 8 32 8 16 8 32 8 24 48 16 64 16 48",
                "16 0 4 24 8 32 8 16 8 32 8 24 48 16 64 16 48",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// The kernels of <c>TestPrograms/ValueTuple/NullableTupleParameters.cs</c>.
    /// </summary>
    private static readonly string[] NullableTupleParametersKernels =
        ["Kernels.ParameterKernel"];

    /// <summary>
    /// Kernel parameters of tuples holding Nullable&lt;T&gt; values, also from
    /// tuple literals of int values, and of a structure holding one are read as
    /// the host passed them. The CPU launcher passes structures field by field
    /// and cannot reach the private fields of Nullable&lt;T&gt;, which it
    /// reports with ILGPU1200 naming the parameter.
    /// The expected values are those of .NET.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task NullableTupleParameters_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        const string Program = "TestPrograms/ValueTuple/NullableTupleParameters.cs";
        var props = new CompilationProperties { OptimizationLevel = level };
        if (Backend == BackendType.CPU)
        {
            var exception = await Assert.ThrowsAsync<KernelCompilationException>(
                () => RunProgramAsync(
                    Program,
                    NullableTupleParametersKernels,
                    props,
                    programOptimization));
            Assert.Equal("ILGPU1200", exception.Id);
            Assert.Contains(
                "kernel parameter 'small' of type 'ValueTuple<byte, Nullable<int>>'",
                exception.Message);
            return;
        }

        await VerifyProgramOutputAsync(
            Program,
            NullableTupleParametersKernels,
            [
                "11 12 13 -2 15 584115552256 18 163208757248 20",
                "21 -1 23 412316860416 25 -3 28 -4 30",
                "31 32 33 34 35 -3 38 39 40",
            ],
            props,
            programOptimization);
    }

    /// <summary>
    /// The programs of <see cref="NullableTuples_ProducesCorrectOutput"/> and
    /// <see cref="NullableTupleParameters_ProducesCorrectOutput"/> build with the
    /// native compiler of the backend also without a device.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O2)]
    public async Task NullableTuples_BuildsLaunchers(OptimizationLevel level)
    {
        Skip.If(
            Backend == BackendType.CPU,
            "The CPU rejects the parameters and runs the other program");
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(Backend),
            $"Native compiler for {Backend} is not available on this machine");

        var props = new CompilationProperties { OptimizationLevel = level };
        using (var builder = new ProgramBuilder(Backend))
        {
            builder.BuildExecutable(
                [GetTestProgramPath("TestPrograms/ValueTuple/NullableTuples.cs")],
                NullableTuplesKernels,
                props);
        }
        using (var builder = new ProgramBuilder(Backend))
        {
            builder.BuildExecutable(
                [GetTestProgramPath(
                    "TestPrograms/ValueTuple/NullableTupleParameters.cs")],
                NullableTupleParametersKernels,
                props);
        }
    }

    /// <summary>
    /// The kernels of <c>TestPrograms/ValueTuple/LaunchSiteConversions.cs</c>.
    /// </summary>
    private static readonly string[] LaunchSiteConversionsKernels =
        ["Kernels.ConversionKernel"];

    /// <summary>
    /// Kernel parameters whose arguments in launch lambdas C# converts to the
    /// parameter types, such as the tuple literal (11, 12) of type (int, int)
    /// for a (byte, long) parameter, an int literal and a captured int for long
    /// parameters, a default literal and a buffer for a view, are read as the
    /// host passed them. The launchers took the types of the arguments instead
    /// of the types of the parameters, which the host-layout check rejected at
    /// the launch. The expected values are those of .NET.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task LaunchSiteConversions_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ValueTuple/LaunchSiteConversions.cs",
            LaunchSiteConversionsKernels,
            [
                "11 12 13 481036337152 15 16 0 0 32",
                "200 -22 23 -1649267441664 -25 -2147483648 0 0 32",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// The program of <see cref="LaunchSiteConversions_ProducesCorrectOutput"/>
    /// builds with the native compiler of the backend also without a device.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O2)]
    public async Task LaunchSiteConversions_BuildsLaunchers(OptimizationLevel level)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(Backend),
            $"Native compiler for {Backend} is not available on this machine");

        using var builder = new ProgramBuilder(Backend);
        builder.BuildExecutable(
            [GetTestProgramPath("TestPrograms/ValueTuple/LaunchSiteConversions.cs")],
            LaunchSiteConversionsKernels,
            new CompilationProperties { OptimizationLevel = level });
    }

    /// <summary>
    /// The kernels of <c>TestPrograms/ValueTuple/NullableParameters.cs</c>.
    /// </summary>
    private static readonly string[] NullableParametersKernels =
        ["Kernels.ParameterKernel"];

    /// <summary>
    /// Nullable&lt;T&gt; kernel parameters, such as int?, long? and the
    /// nullable value of a structure, are read as the host passed them, also
    /// from literals that C# converts to them. The launchers of Metal and OpenCL
    /// set these arguments with methods for unmanaged types, which
    /// Nullable&lt;T&gt; values are not, and did not compile. The CPU launcher
    /// cannot reach the private fields of Nullable&lt;T&gt;, which it reports
    /// with ILGPU1200 naming the parameter. The expected values are those of
    /// .NET.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task NullableParameters_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        const string Program = "TestPrograms/ValueTuple/NullableParameters.cs";
        var props = new CompilationProperties { OptimizationLevel = level };
        if (Backend == BackendType.CPU)
        {
            var exception = await Assert.ThrowsAsync<KernelCompilationException>(
                () => RunProgramAsync(
                    Program,
                    NullableParametersKernels,
                    props,
                    programOptimization));
            Assert.Equal("ILGPU1200", exception.Id);
            Assert.Contains(
                "kernel parameter 'small' of type 'Nullable<int>'",
                exception.Message);
            return;
        }

        await VerifyProgramOutputAsync(
            Program,
            NullableParametersKernels,
            [
                "11 412316860416 13 120259084288 15",
                "-1 -2 -3 -4 -5",
                "21 -2 23 -24 25",
            ],
            props,
            programOptimization);
    }

    /// <summary>
    /// The program of <see cref="NullableParameters_ProducesCorrectOutput"/>
    /// builds with the native compiler of the backend also without a device.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O2)]
    public async Task NullableParameters_BuildsLaunchers(OptimizationLevel level)
    {
        Skip.If(
            Backend == BackendType.CPU,
            "The CPU rejects the parameters");
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(Backend),
            $"Native compiler for {Backend} is not available on this machine");

        using var builder = new ProgramBuilder(Backend);
        builder.BuildExecutable(
            [GetTestProgramPath("TestPrograms/ValueTuple/NullableParameters.cs")],
            NullableParametersKernels,
            new CompilationProperties { OptimizationLevel = level });
    }
}
