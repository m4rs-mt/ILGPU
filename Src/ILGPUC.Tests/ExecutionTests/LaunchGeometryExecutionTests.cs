// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LaunchGeometryExecutionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.ExecutionTests;

/// <summary>
/// Pins how launches map onto grids and groups: explicitly grouped launches
/// with and without a KernelIndex parameter, and implicitly grouped launches
/// whose extents are not multiples of the group size.
/// </summary>
public abstract class LaunchGeometryExecutionTests : ExecutionTestBase
{
    protected LaunchGeometryExecutionTests(
        ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task GroupedImplicitIndex_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/GroupedImplicitIndex.cs",
            ["Kernels.GroupedImplicitIndexKernel"],
            [
                "config 4x64", "grid 4 group 64", "mismatches 0",
                "config 8x256", "grid 8 group 256", "mismatches 0",
            ]);
    }

    /// <summary>
    /// Grouped kernels without an index parameter whose first parameter has
    /// the type of an index keep it as a kernel argument.
    /// </summary>
    [SkippableFact]
    public async Task GroupedScalarFirstParameter_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/GroupedScalarFirstParameter.cs",
            [
                "Kernels.IntFirstKernel",
                "Kernels.StructFirstKernel",
                "Kernels.WideStructFirstKernel",
                "Kernels.TripleStructFirstKernel",
                "Kernels.LongStructFirstKernel",
                "Kernels.LongTripleStructFirstKernel",
            ],
            [
                "1000 1003 1006 1009 1100 1103 1106 1109",
                "2000 2005 2010 2015 2100 2105 2110 2115",
                "3000 3007 3014 3021 3100 3107 3114 3121",
                "4000 4002 4004 4006 4300 4302 4304 4306",
                "5000 5011 5022 5033 5100 5111 5122 5133",
                "6000 6013 6026 6039 6400 6413 6426 6439",
            ]);
    }

    [SkippableFact]
    public async Task GroupedKernelIndex_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/GroupedKernelIndex.cs",
            ["Kernels.GroupedKernelIndexKernel"],
            [
                "config 4x64", "mismatches 0", "disagreements 0",
                "config 8x256", "mismatches 0", "disagreements 0",
            ]);
    }

    [SkippableFact]
    public async Task GroupedKernelIndexHelper_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/GroupedKernelIndexHelper.cs",
            ["Kernels.KernelIndexHelperKernel"],
            ["0 1 2 3 1000 1001 1002 1003 2000 2001 2002 2003"]);
    }

    /// <summary>
    /// An emulated CPU device with 32 threads per group (wider than the default
    /// vector width of 8) runs kernels compiled for 32 SIMD lanes with full groups and
    /// rejects groups wider than its limit.
    /// </summary>
    [SkippableFact]
    public async Task GroupedWideGroups_ProducesCorrectOutput()
    {
        Skip.If(
            Backend != BackendType.CPU,
            "Emulates a CPU device with wide groups");
        // The program emulates a 32 lane CPU device, so its kernels must be
        // compiled for 32 lanes as well.
        CpuSimdWidth = 32;
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/GroupedWideGroups.cs",
            ["Kernels.WideGroupKernel", "Kernels.WideBarrierKernel"],
            [
                "group 32 mismatches 0",
                "group 20 mismatches 0",
                "barrier count 32",
                "oversized group rejected True",
            ]);
    }

    [SkippableFact]
    public async Task Implicit1DBounds_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/Implicit1DBounds.cs",
            ["Kernels.Implicit1DBoundsKernel"],
            ["mismatches 0", "clobbered 0"]);
    }

    /// <summary>
    /// Implicitly grouped launches over <c>LongIndex1D</c>, <c>LongIndex2D</c>
    /// and <c>LongIndex3D</c> extents give every thread its own index.
    /// </summary>
    [SkippableFact]
    public async Task LongIndexLaunches_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/LongIndexLaunches.cs",
            [
                "Kernels.Long1DKernel",
                "Kernels.Long1DCopyKernel",
                "Kernels.Long2DKernel",
                "Kernels.Long3DKernel",
            ],
            [
                "7 10 13 16 19 22 25 28 31 34 37 40 43 46 49 52 55 58 61",
                "0 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16 17 18",
                "0 1 2 3 4 100 101 102 103 104 200 201 202 203 204",
                "0 1 2 3 4 100 101 102 103 104 200 201 202 203 204 " +
                    "10000 10001 10002 10003 10004 10100 10101 10102 10103 10104 " +
                    "10200 10201 10202 10203 10204",
            ]);
    }

    /// <summary>
    /// Launches split into chunks of at most eight threads give every thread
    /// its own index: implicitly grouped launches over int and long 1D, long 2D
    /// and long 3D extents, and a grouped launch with a <c>KernelIndex</c>.
    /// <c>Grid.Index</c> and <c>Grid.Dimension</c> describe the whole launch in
    /// implicitly grouped and grouped launches and grid-stride loops.
    /// </summary>
    [SkippableFact]
    public async Task ChunkedLaunches_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/ChunkedLaunches.cs",
            [
                "Kernels.Int1DKernel",
                "Kernels.Long1DKernel",
                "Kernels.Long2DKernel",
                "Kernels.Long3DKernel",
                "Kernels.GroupedKernel",
                "Kernels.ImplicitGridKernel",
                "Kernels.GroupedGridKernel",
                "Kernels.GridStrideKernel",
            ],
            [
                "7 10 13 16 19 22 25 28 31 34 37 40 43 46 49 52 55 58 61",
                "7 10 13 16 19 22 25 28 31 34 37 40 43 46 49 52 55 58 61",
                "0 1 2 3 4 100 101 102 103 104 200 201 202 203 204",
                "0 1 2 3 4 100 101 102 103 104 200 201 202 203 204 " +
                    "10000 10001 10002 10003 10004 10100 10101 10102 10103 10104 " +
                    "10200 10201 10202 10203 10204",
                "0 1 2 3 100 101 102 103 200 201 202 203 300 301 302 303 " +
                    "400 401 402 403",
                "0 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16 17 18",
                "mismatches 0",
                "0 1 2 3 100 101 102 103 200 201 202 203 300 301 302 303 " +
                    "400 401 402 403",
                "5 5 5 5 5 5 5 5 5 5 5 5 5 5 5 5 5 5 5 5",
                string.Join(" ", Enumerable.Range(0, 36).Select(i => i * 2)),
            ]);
    }

    /// <summary>
    /// A <c>LongIndex1D</c> launch beyond the range of int and of uint reaches
    /// its last indices. Opt-in (<c>ILGPU_RUN_HUGE=1</c>): it runs for minutes
    /// on the CPU.
    /// </summary>
    [SkippableFact]
    public async Task HugeLongIndex1D_ProducesCorrectOutput()
    {
        SkipUnlessHuge();
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/HugeLongIndex1D.cs",
            ["Kernels.HugeTailKernel"],
            ["mismatches 0 negative 0"]);
    }

    /// <summary>
    /// <c>LongIndex2D</c> launches whose size exceeds the range of int reach
    /// their last indices. Opt-in like
    /// <see cref="HugeLongIndex1D_ProducesCorrectOutput"/>.
    /// </summary>
    [SkippableFact]
    public async Task HugeLongIndex2D_ProducesCorrectOutput()
    {
        SkipUnlessHuge();
        Skip.If(
            Backend == BackendType.CPU,
            "Runs longer than the hang timeout on the CPU");
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/HugeLongIndex2D.cs",
            ["Kernels.HugeTail2DKernel"],
            ["mismatches 0 negative 0"]);
    }

    /// <summary>
    /// Skips the launches beyond the range of int unless they are requested,
    /// and gives their programs the time the CPU needs.
    /// </summary>
    private void SkipUnlessHuge()
    {
        Skip.IfNot(
            System.Environment.GetEnvironmentVariable("ILGPU_RUN_HUGE") == "1",
            "Set ILGPU_RUN_HUGE=1 to run launches beyond the range of int");
        ProgramTimeout = System.TimeSpan.FromMinutes(10);
    }

    /// <summary>
    /// Kernels compiled with 32-bit launch indices run every launch once and
    /// reject launches beyond the threads of a single launch.
    /// </summary>
    [SkippableFact]
    public async Task ThirtyTwoBitLaunches_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/ThirtyTwoBitLaunches.cs",
            [
                "Kernels.Int1DKernel",
                "Kernels.Long2DKernel",
                "Kernels.GroupedGridKernel",
            ],
            [
                "7 10 13 16 19 22 25 28 31 34 37 40 43 46 49 52 55 58 61",
                "0 1 2 3 4 100 101 102 103 104 200 201 202 203 204",
                "0 1 2 3 100 101 102 103 200 201 202 203 300 301 302 303 " +
                    "400 401 402 403",
                "implicit rejected True",
                "grouped rejected True",
            ],
            new CompilationProperties(LaunchIndexBits: 32));
    }

    [SkippableFact]
    public async Task Implicit2DBounds_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/Implicit2DBounds.cs",
            ["Kernels.Implicit2DBoundsKernel"],
            ["mismatches 0", "clobbered 0"]);
    }

    /// <summary>
    /// Implicitly grouped 2D and 3D launches run as a 1D grid: the groups, grid
    /// and warps of the threads are those of a 1D launch of the same number of
    /// threads, in row-major order (X fastest), and every thread gets its own
    /// index.
    /// </summary>
    [SkippableFact]
    public async Task ImplicitLinearGroups_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/ImplicitLinearGroups.cs",
            [
                "Kernels.Linear1DKernel",
                "Kernels.Linear2DKernel",
                "Kernels.Linear3DKernel",
            ],
            [
                "10x7 linear groups",
                "3x100 linear groups",
                "17x17 linear groups",
                "10x7x3 linear groups",
                "100x30 linear groups",
                "1025x1000 linear groups",
                "5x7x40 linear groups",
            ]);
    }

    /// <summary>
    /// Implicitly grouped 2D and 3D Metal launches with more threads than a 1D
    /// grid can hold (2^32 - 1) are rejected instead of running.
    /// </summary>
    [SkippableFact]
    public async Task ImplicitLinearGridLimit_ProducesCorrectOutput()
    {
        Skip.If(
            Backend != BackendType.Metal,
            "The other backends hold these extents in a 1D grid");
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/ImplicitLinearGridLimit.cs",
            ["Kernels.Mark2DKernel", "Kernels.Last2DKernel", "Kernels.Mark3DKernel"],
            [
                "2D rejected extent 4295032832",
                "3D rejected extent 4299161600",
                "2D within the limit 1 1",
            ]);
    }

    /// <summary>
    /// Grouped launches whose configuration has no group size let the
    /// accelerator choose it and run all requested threads in whole groups.
    /// </summary>
    [SkippableFact]
    public async Task GroupedAutoGroupSize_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/GroupedAutoGroupSize.cs",
            [
                "Kernels.AutoKernelIndexKernel",
                "Kernels.AutoNoIndexKernel",
                "Kernels.AutoBarrierKernel",
            ],
            [
                "kernelIndex 1D written 64/64 groups ok",
                "kernelIndex 1D odd written 1001/1001 groups ok",
                "noIndex 1D written 64/64 groups ok",
                "noIndex 1D odd written 1001/1001 groups ok",
                "barrier 1D odd written 1001/1001 groups ok",
                "kernelIndex 2D written 117/117 groups ok",
                "noIndex 2D written 117/117 groups ok",
                "kernelIndex 3D written 210/210 groups ok",
                "barrier 3D written 210/210 groups ok",
                "noIndex long written 333/333 groups ok",
            ]);
    }

    /// <summary>
    /// Grouped launches with a negative group size are rejected without running
    /// a thread, on every launch form; group size 0 stays automatic, and group
    /// sizes from 1 to the maximum run as given. 2D and 3D groups with a
    /// negative component are rejected when the configuration is created, also
    /// when the product of their components is positive; groups with a
    /// component of 0 are automatic. Negative grid sizes of 1D configurations
    /// are rejected as well, and the exceptions of all launches name the
    /// parameter kernelConfig and carry the offending size, on the CPU as on the
    /// other accelerators.
    /// </summary>
    [SkippableFact]
    public async Task GroupedNegativeGroupSize_IsRejected()
    {
        string Rejected(string label, string type = "ArgumentOutOfRangeException") =>
            type == "ArgumentOutOfRangeException"
                ? $"{label} rejected {type} names size True " +
                    "param kernelConfig actual True threads 0"
                : $"{label} rejected {type} names size True threads 0";
        string GridRejected(string label) =>
            $"{label} rejected ArgumentOutOfRangeException names grid True " +
            "param kernelConfig actual True threads 0";
        string Written(string label) => $"{label} written 1001/1001 group ok";
        string Created(string label) =>
            $"{label} rejected ArgumentOutOfRangeException param groupDim names dim True";
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/GroupedNegativeGroupSize.cs",
            [
                "Kernels.NegativeKernelIndexKernel",
                "Kernels.NegativeNoIndexKernel",
                "Kernels.NegativeImplicitKernel",
            ],
            [
                Rejected("kernelIndex min"),
                Rejected("kernelIndex -1"),
                Written("kernelIndex 0"),
                Written("kernelIndex 1"),
                Written("kernelIndex max"),
                Rejected("kernelIndex max+1", "InvalidOperationException"),
                Rejected("noIndex min"),
                Rejected("noIndex -1"),
                Written("noIndex 0"),
                Written("noIndex 1"),
                Written("noIndex max"),
                Rejected("noIndex max+1", "InvalidOperationException"),
                Created("2D (-1, 4)"),
                Created("2D (-1, -1)"),
                Created("3D (1, -1, 1)"),
                Created("3D (-1, -1, 1)"),
                Created("3D (-1, 2, -1)"),
                Created("long 2D (-1, -1)"),
                Created("long 3D (1, -1, -1)"),
                Created("tuple 2D (-1, -1)"),
                Written("2D (0, 4)"),
                Written("tuple 3D (0, 1, 1)"),
                Written("2D (4, 2)"),
                GridRejected("grid -1"),
                GridRejected("grid -1 auto"),
                GridRejected("grid min"),
                Rejected("noIndex long -1"),
                "implicit written 1001/1001",
                Written("kernelIndex after"),
            ]);
    }

    /// <summary>
    /// The <c>Launch</c> overloads for <c>LongIndex2D</c> and <c>LongIndex3D</c>
    /// extents give every thread its own index, also for <c>Index2D</c> and
    /// <c>Index3D</c> extents widened for kernels taking long indices.
    /// </summary>
    [SkippableFact]
    public async Task LongIndexLaunchOverloads_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/LongIndexLaunchOverloads.cs",
            ["Kernels.Long2DOverloadKernel", "Kernels.Long3DOverloadKernel"],
            [
                "long 2D mismatches 0 clobbered 0",
                "long 2D widened mismatches 0 clobbered 0",
                "long 3D mismatches 0 clobbered 0",
                "long 3D widened mismatches 0 clobbered 0",
            ]);
    }

    /// <summary>
    /// Long 2D and 3D launches reject only launches without threads and negative
    /// dimensions. More threads than <c>int.MaxValue</c> run on the GPUs; the CPU,
    /// which runs them for minutes, skips them.
    /// </summary>
    [SkippableFact]
    public async Task LongIndexLaunchRange_ProducesCorrectOutput()
    {
        string[] dimensions =
        [
            "2D zero rejected numDataElements",
            "3D negative rejected extent",
            "rows 0",
        ];
        string[] large = Backend == BackendType.CPU
            ? []
            :
            [
                "2D large launched",
                "2D large rows 32769 mismatches 0",
                "3D large launched",
                "3D large rows 2049 mismatches 0",
            ];
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/LongIndexLaunchRange.cs",
            [
                "Kernels.Range2DKernel",
                "Kernels.Range3DKernel",
            ],
            [.. dimensions, .. large]);
    }

    /// <summary>
    /// 2D and 3D launches accept value tuples as extents, which convert to the
    /// index type of the launch.
    /// </summary>
    [SkippableFact]
    public async Task LaunchTupleExtents_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/LaunchTupleExtents.cs",
            [
                "Kernels.Tuple2DKernel",
                "Kernels.Tuple3DKernel",
                "Kernels.LongTuple2DKernel",
                "Kernels.LongTuple3DKernel",
            ],
            [
                "tuple 2D mismatches 0",
                "tuple 3D mismatches 0",
                "long tuple 2D mismatches 0",
                "long tuple 3D mismatches 0",
                "tuple Launch2D mismatches 0",
                "tuple Launch3D mismatches 0",
            ]);
    }

    /// <summary>
    /// Launches evaluate their stream and extent expressions once, the stream
    /// first, as the call does.
    /// </summary>
    [SkippableFact]
    public async Task LaunchExtentEvaluation_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/LaunchExtentEvaluation.cs",
            [
                "Kernels.Count1DKernel",
                "Kernels.Count2DKernel",
                "Kernels.Count3DKernel",
                "Kernels.CountLong2DKernel",
            ],
            [
                "1D evaluated se mismatches 0",
                "2D evaluated se mismatches 0",
                "3D evaluated se mismatches 0",
                "long 2D evaluated se mismatches 0",
                "Launch2D evaluated se mismatches 0",
            ]);
    }

    /// <summary>
    /// The number of threads of <c>Index2D</c> and <c>Index3D</c> launches is
    /// computed in 64 bits: more threads than <c>int.MaxValue</c> run on the GPU
    /// accelerators and are rejected on the CPU instead of running the remainder
    /// modulo 2^32. The GPU accelerators run the launches as a 1D grid of all their
    /// threads, so the 65537 x 65537 launch (2^32 + 131073 threads) runs on CUDA and
    /// OpenCL and is rejected on ROCm and Metal, whose 1D grids hold at most
    /// 2^32 - 1 threads.
    /// </summary>
    [SkippableFact]
    public async Task IntLaunchThreadCount_ProducesCorrectOutput()
    {
        string[] large =
        [
            "2D large launched",
            "2D large rows 32769 mismatches 0",
            "3D large launched",
            "3D large rows 2049 mismatches 0",
        ];
        string[] expected = Backend switch
        {
            BackendType.CPU =>
            [
                "2D large rejected extent",
                "2D large rows 0 mismatches 65536",
                "3D large rejected extent",
                "3D large rows 0 mismatches 1024",
                "2D wrap rejected extent",
                "2D wrap rows 0 mismatches 65537",
                "3D wrap rejected extent",
                "3D wrap rows 0 mismatches 65537",
            ],
            BackendType.ROCm or BackendType.Metal =>
            [
                .. large,
                "2D wrap rejected extent",
                "2D wrap rows 0 mismatches 65537",
            ],
            _ =>
            [
                .. large,
                "2D wrap launched",
                "2D wrap rows 65537 mismatches 0",
            ],
        };
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/IntLaunchThreadCount.cs",
            ["Kernels.Rows2DKernel", "Kernels.Rows3DKernel"],
            expected);
    }

    /// <summary>
    /// 2D and 3D groups whose size exceeds int.MaxValue are rejected when the
    /// configuration is created, instead of wrapping to an automatic or a
    /// negative group size; groups up to int.MaxValue keep their size.
    /// </summary>
    [SkippableFact]
    public async Task GroupedGroupSizeOverflow_IsRejected()
    {
        string Created(string label) =>
            $"{label} rejected ArgumentOutOfRangeException " +
            "param groupDim names dim True names max True";
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/GroupedGroupSizeOverflow.cs",
            ["Kernels.OverflowKernelIndexKernel"],
            [
                Created("2D (65536, 65536)"),
                Created("3D (2048, 2048, 1024)"),
                Created("tuple 3D (65536, 65536, 1)"),
                Created("2D (46341, 46341)"),
                Created("long 3D (1291, 1291, 1291)"),
                "2D (46340, 46340) launch rejected InvalidOperationException threads 0",
                "2D (4, 2) written 1001/1001 group ok",
                "3D (65536, 65536, 0) written 1001/1001 group ok",
            ]);
    }

    /// <summary>
    /// Metal launches respect a compute pipeline that allows fewer threads per
    /// threadgroup than the device: implicitly grouped launches run in groups
    /// that fit it, and larger explicit groups are rejected.
    /// </summary>
    [SkippableFact]
    public async Task PipelineGroupLimit_ProducesCorrectOutput()
    {
        Skip.If(Backend != BackendType.Metal, "Loads a Metal compute pipeline");
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/PipelineGroupLimit.cs",
            [
                "Kernels.ImplicitCountKernel",
                "Kernels.Implicit2DCountKernel",
                "Kernels.GroupedCountKernel",
            ],
            [
                "limit 256 max 256 auto 256",
                "implicit 5000 threads 5000 group 256",
                "implicit 2D 3000 threads 3000 group 256",
                "explicit 256 threads 2048 group 256",
                "Invalid group dimensions 512 (exceeds maximum 256 of kernel " +
                    "'LimitedCountKernel' on this accelerator, whose maximum is 1024)",
                "explicit 512 rejected True",
                "explicit 512 threads 0 group 0",
            ]);
    }

    /// <summary>
    /// Launches respect the group size a kernel's shared memory is sized for when
    /// it is below the limit of the device.
    /// </summary>
    [SkippableFact]
    public async Task CompiledGroupLimit_ProducesCorrectOutput()
    {
        Skip.If(Backend != BackendType.Metal, "Loads a Metal compute pipeline");
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/CompiledGroupLimit.cs",
            ["Kernels.ImplicitCountKernel", "Kernels.GroupedCountKernel"],
            [
                "max 128 auto 128",
                "implicit 5000 threads 5000 group 128",
                "explicit 128 threads 1024 group 128",
                "Invalid group dimensions 256 (exceeds maximum 128 of kernel " +
                    "'SmallGroupCountKernel' on this accelerator, whose maximum is 1024)",
                "explicit 256 rejected True",
                "explicit 256 threads 0 group 0",
            ]);
    }

    /// <summary>
    /// The resources of a register-heavy kernel can limit its groups to fewer
    /// threads than the device allows. On every backend, the loaded kernel
    /// reports a limit within the limit of the device, which equals the limit the
    /// driver reports for the loaded function on Cuda, ROCm and OpenCL (and is below
    /// the limit of the device on Cuda for this kernel), implicitly grouped
    /// launches fit it and larger explicit groups are rejected.
    /// </summary>
    [SkippableFact]
    public async Task KernelGroupLimit_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchGeometry/KernelGroupLimit.cs",
            ["Kernels.HeavyImplicitKernel", "Kernels.HeavyGroupedKernel"],
            [
                "limit ok",
                "driver limit ok",
                "function limit ok",
                "auto ok",
                "implicit 4096 threads 4096 group ok",
                "grouped driver limit ok",
                "explicit limit threads ok",
                "explicit above limit rejected ok",
            ]);
    }
}
