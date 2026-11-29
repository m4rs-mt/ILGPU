// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupReduceRuntimeExecutionTests.cs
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
/// Group reduce execution tests with runtime-parameterized inputs.
/// Inputs are read from an <c>ArrayView</c> so the optimizer cannot fold
/// the reduction into a compile-time constant.
/// </summary>
public abstract class GroupReduceRuntimeExecutionTests : ExecutionTestBase
{
    protected GroupReduceRuntimeExecutionTests(
        ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task GroupAllReduceAdd_Runtime_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupReduceRuntime/GroupAllReduceAddRuntime.cs",
            ["Kernels.GroupAllReduceAddRuntimeKernel"],
            ["10", "10", "10", "10"]);
    }

    /// <summary>
    /// Group and warp reductions and scans with an unsigned minimum or maximum
    /// over uint and ulong values with the highest bit set, as lambdas and as
    /// method groups of Math and XMath, in groups of several warps.
    /// </summary>
    [SkippableFact]
    public async Task UnsignedCollectives_Runtime_ProducesCorrectOutput()
    {
        string[] names =
        [
            "group reduce max",
            "group reduce min",
            "group all reduce max",
            "group all reduce min",
            "group inclusive scan max",
            "group inclusive scan min",
            "group exclusive scan max",
            "group exclusive scan min",
            "warp reduce max",
            "warp reduce min",
            "warp all reduce max",
            "warp all reduce min",
            "warp inclusive scan max",
            "warp inclusive scan min",
            "warp exclusive scan max",
            "warp exclusive scan min",
        ];
        var expected = new string[2 * names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            expected[i] = $"uint {names[i]} mismatches 0";
            expected[names.Length + i] = $"ulong {names[i]} mismatches 0";
        }
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupReduceRuntime/UnsignedCollectivesRuntime.cs",
            ["Kernels.UIntCollectivesKernel", "Kernels.ULongCollectivesKernel"],
            expected);
    }

    /// <summary>
    /// Group reductions and all-reduces with identities that are and are not the
    /// neutral element of the operation, in groups of one warp, of a full and a
    /// short last warp and of several warps: a reduction applies its identity
    /// exactly once.
    /// </summary>
    [SkippableFact]
    public async Task GroupReduceIdentity_Runtime_AppliesTheIdentityOnce()
    {
        int[] sizes = [8, 32, 33, 64, 65, 256];
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupReduceRuntime/GroupReduceIdentityRuntime.cs",
            [
                "Kernels.ReduceAddFiveKernel",
                "Kernels.AllReduceAddFiveKernel",
                "Kernels.ReduceAddZeroKernel",
                "Kernels.AllReduceAddZeroKernel",
                "Kernels.AllReduceMaxHundredKernel",
                "Kernels.AllReduceFloatAddHalfKernel",
                "Kernels.AllReduceLongMinKernel",
                "Kernels.AllReduceXorSixKernel",
                "Kernels.AllReduceOrSixteenKernel",
                "Kernels.ReduceAndMinusTwoKernel",
                "Kernels.AllReduceMaxUniformKernel",
            ],
            sizes.Select(size =>
                $"group {size}: reduce five 0 all five 0 reduce zero 0 all zero 0 " +
                "max 0 float 0 long min 0 xor 0 or 0 and 0 uniform max 0").ToArray());
    }

    [SkippableFact]
    public async Task GroupAllReduceMax_Runtime_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupReduceRuntime/GroupAllReduceMaxRuntime.cs",
            ["Kernels.GroupAllReduceMaxRuntimeKernel"],
            ["4", "4", "4", "4"]);
    }

    /// <summary>
    /// Group and warp collectives over short and sbyte values with a negative
    /// identity, and with an unsigned minimum or maximum over ushort and byte
    /// values with the highest bit set, computed in 32 bits, in groups of several
    /// warps.
    /// </summary>
    [SkippableFact]
    public async Task SmallIntCollectives_Runtime_ProducesCorrectOutput()
    {
        string[] names =
        [
            "group reduce max",
            "group all reduce max",
            "group all reduce min",
            "group inclusive scan max",
            "group exclusive scan max",
            "group exclusive scan min",
            "warp exclusive scan max",
            "warp all reduce max",
            "warp inclusive scan min",
        ];
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupReduceRuntime/SmallIntCollectivesRuntime.cs",
            [
                "Kernels.ShortCollectivesKernel",
                "Kernels.SByteCollectivesKernel",
                "Kernels.UShortCollectivesKernel",
                "Kernels.ByteCollectivesKernel",
            ],
            [
                .. names.Select(name => $"short {name} mismatches 0"),
                .. names.Select(name => $"sbyte {name} mismatches 0"),
                .. names.Select(name => $"ushort {name} mismatches 0"),
                .. names.Select(name => $"byte {name} mismatches 0"),
            ]);
    }

    /// <summary>
    /// Group and warp collectives over byte, sbyte, short and ushort values with
    /// +, *, &amp;, | and ^ written as the lambdas of C# narrow them, such as
    /// <c>(a, b) => (byte)(a * b)</c>, which wrap around in the type of the
    /// values, in groups of several warps.
    /// </summary>
    [SkippableFact]
    public async Task SmallIntCastCollectives_Runtime_ProducesCorrectOutput()
    {
        string[] names =
        [
            "group reduce add",
            "group all reduce mul",
            "group inclusive scan xor",
            "group exclusive scan and",
            "warp reduce or",
            "warp all reduce add",
            "warp inclusive scan mul",
            "warp exclusive scan add",
        ];
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupReduceRuntime/SmallIntCastCollectivesRuntime.cs",
            [
                "Kernels.ByteCollectivesKernel",
                "Kernels.SByteCollectivesKernel",
                "Kernels.ShortCollectivesKernel",
                "Kernels.UShortCollectivesKernel",
            ],
            [
                .. names.Select(name => $"byte {name} mismatches 0"),
                .. names.Select(name => $"sbyte {name} mismatches 0"),
                .. names.Select(name => $"short {name} mismatches 0"),
                .. names.Select(name => $"ushort {name} mismatches 0"),
            ]);
    }

    /// <summary>
    /// Warp and group collectives over byte and ushort values whose lambdas narrow
    /// their operation, such as <c>(a, b) => (byte)(a | b)</c>, with results that
    /// are widened to long: they extend with zeros, as the values of their type do,
    /// while sbyte and short results extend with their sign.
    /// </summary>
    [SkippableFact]
    public async Task SmallIntCastCollectives_WidenedResult_ExtendsWithItsType()
    {
        Skip.If(
            true,
            "Collectives do not narrow byte and ushort results back as unsigned " +
            "values yet");
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupReduceRuntime/SmallIntCastCollectivesWiden.cs",
            ["Kernels.SmallIntCastWidenKernel"],
            [
                "byte warp all reduce or mismatches 0",
                "byte group all reduce or mismatches 0",
                "ushort warp all reduce or mismatches 0",
                "byte warp inclusive scan or mismatches 0",
                "sbyte warp all reduce or mismatches 0",
                "short group all reduce or mismatches 0",
            ]);
    }

    /// <summary>
    /// Group reductions and scans, each alone in a loop over changing values, in
    /// groups of as many warps as the device allows, each reusing the shared
    /// memory of its call site in the next iteration.
    /// </summary>
    [SkippableFact]
    public async Task GroupCollectivesLoop_Runtime_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupReduceRuntime/GroupCollectivesLoopRuntime.cs",
            [
                "Kernels.GroupReduceLoopKernel",
                "Kernels.GroupAllReduceLoopKernel",
                "Kernels.GroupInclusiveScanLoopKernel",
                "Kernels.GroupExclusiveScanLoopKernel",
            ],
            [
                "group reduce max mismatches 0",
                "group all reduce add mismatches 0",
                "group inclusive scan add mismatches 0",
                "group exclusive scan add mismatches 0",
            ]);
    }

    [SkippableFact]
    public async Task GroupPartialWarps_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupReduceRuntime/GroupPartialWarps.cs",
            ["Kernels.GroupPartialWarpsKernel"],
            [
                "group 33: reduce 0 inclusive 0 exclusive 0 loop 0 scan loop 0",
                "group 65: reduce 0 inclusive 0 exclusive 0 loop 0 scan loop 0",
                "group 97: reduce 0 inclusive 0 exclusive 0 loop 0 scan loop 0",
                "group 130: reduce 0 inclusive 0 exclusive 0 loop 0 scan loop 0",
            ]);
    }

    /// <summary>
    /// Group reductions, all-reduces, scans, predicate barriers and broadcasts,
    /// each in a loop of 32 calls from one call site whose next input is the
    /// result of the previous call, in groups of one thread, of one warp, of a
    /// short last warp and of as many threads as the device allows.
    /// </summary>
    [SkippableFact]
    public async Task GroupCollectivesLoopGroupSizes_ProducesCorrectOutput()
    {
        var result = await RunProgramAsync(
            "TestPrograms/GroupReduceRuntime/GroupCollectivesLoopGroupSizes.cs",
            [
                "Kernels.GroupReduceLoopKernel",
                "Kernels.GroupAllReduceLoopKernel",
                "Kernels.GroupInclusiveScanLoopKernel",
                "Kernels.GroupExclusiveScanLoopKernel",
                "Kernels.GroupBarrierPopCountLoopKernel",
                "Kernels.GroupBarrierAndLoopKernel",
                "Kernels.GroupBarrierOrLoopKernel",
                "Kernels.GroupBroadcastLoopKernel",
            ]);
        Assert.False(result.TimedOut, "Test program timed out");
        Assert.Equal(0, result.ExitCode);

        // The program prints the group sizes it ran first, and then the mismatches
        // of each of them
        Assert.NotEmpty(result.StdOutLines);
        Assert.StartsWith("sizes ", result.StdOutLines[0]);
        var sizes = result.StdOutLines[0]["sizes ".Length..]
            .Split(' ')
            .Select(int.Parse)
            .ToArray();
        Assert.NotEmpty(sizes);
        OutputVerifier.Verify(
            result.StdOutLines[1..],
            sizes.Select(size =>
                $"group {size}: reduce 0 all 0 inclusive 0 exclusive 0 " +
                "popcount 0 and 0 or 0 broadcast 0").ToArray());
    }

    /// <summary>
    /// Group all-reduces, scans and predicate barriers in implicitly grouped
    /// launches whose last group has fewer threads than the others: a minimum
    /// would read the slot of a warp beyond the extent if the warps of the
    /// group were bounded by the group dimension without the init of the slots.
    /// </summary>
    [SkippableFact]
    public async Task GroupCollectivesImplicitPartialGroup_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupReduceRuntime/GroupCollectivesImplicitPartialGroup.cs",
            ["Kernels.GroupCollectivesImplicitKernel"],
            [
                "extent 37: all 0 min 0 inclusive 0 popcount 0 loop 0",
                "extent 3109: all 0 min 0 inclusive 0 popcount 0 loop 0",
                "extent 6117: all 0 min 0 inclusive 0 popcount 0 loop 0",
            ]);
    }

    /// <summary>
    /// Group collectives in an explicitly grouped launch whose threads beyond a
    /// count return before the collectives, so that whole warps of the last
    /// group store no per-warp slot: the collectives keep the init of their
    /// slots, which a minimum would read otherwise.
    /// </summary>
    [SkippableFact]
    public async Task GroupCollectivesGroupedEarlyReturn_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupReduceRuntime/GroupCollectivesGroupedEarlyReturn.cs",
            ["Kernels.GroupCollectivesEarlyReturnKernel"],
            new[] { "whole warps", "one warp", "partial warp", "no return" }.Select(
                name => $"{name}: reduce 0 all 0 min 0 inclusive 0 exclusive 0 " +
                "broadcast 0 popcount 0 loop 0").ToArray());
    }

    /// <summary>
    /// Group and warp reductions and scans of constants, kernel parameters and
    /// loaded values with an addition and a multiplication over int, long and
    /// float values, in groups whose last warp has fewer lanes than a warp and in
    /// full groups, and warp all-reduces of constants in the last warp of an
    /// implicitly grouped launch.
    /// </summary>
    [SkippableFact]
    public async Task UniformCollectivesPartialWarps_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupReduceRuntime/UniformCollectivesPartialWarps.cs",
            [
                "Kernels.IntConstantKernel",
                "Kernels.IntUniformKernel",
                "Kernels.IntRuntimeKernel",
                "Kernels.LongConstantKernel",
                "Kernels.LongUniformKernel",
                "Kernels.LongRuntimeKernel",
                "Kernels.FloatConstantKernel",
                "Kernels.FloatUniformKernel",
                "Kernels.FloatRuntimeKernel",
                "Kernels.ImplicitKernel",
            ],
            [
                "int constant mismatches 0",
                "int uniform mismatches 0",
                "int runtime mismatches 0",
                "long constant mismatches 0",
                "long uniform mismatches 0",
                "long runtime mismatches 0",
                "float constant mismatches 0",
                "float uniform mismatches 0",
                "float runtime mismatches 0",
                "implicit mismatches 0",
            ]);
    }

    /// <summary>
    /// Lowered and native warp all-reduces and inclusive scans agree in the
    /// partial warps of implicitly grouped 2D and 3D launches.
    /// </summary>
    [SkippableFact]
    public async Task WarpCollectivesMultiDimLaunches_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupReduceRuntime/WarpCollectivesMultiDimLaunches.cs",
            ["Kernels.Lanes2DKernel", "Kernels.Lanes3DKernel"],
            [
                "2D mismatches 0",
                "2D partial warps True",
                "3D mismatches 0",
                "3D partial warps True",
            ]);
    }

    /// <summary>
    /// Group reductions, exclusive and inclusive scans, radix sorts, predicate
    /// barriers and two all-reduces from one call site in a helper that is not
    /// inlined, in implicitly grouped 1D and 2D launches whose last group of a
    /// row has fewer threads than the others.
    /// </summary>
    [SkippableFact]
    public async Task GroupCollectivesImplicitPartialGroupAll_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupReduceRuntime/GroupCollectivesImplicitPartialGroupAll.cs",
            [
                "Kernels.GroupCollectivesImplicitAllKernel",
                "Kernels.GroupCollectivesImplicit2DKernel",
            ],
            [
                .. new[] { 37, 3109, 6117 }.Select(extent =>
                    $"extent {extent}: reduce 0 exclusive 0 exclusivemax 0 " +
                    "inclusivemax 0 sort 0 and 0 or 0 helper 0"),
                "extent 37x3: min 0 exclusive 0 helper 0",
                "extent 1101x2: min 0 exclusive 0 helper 0",
            ]);
    }
}
