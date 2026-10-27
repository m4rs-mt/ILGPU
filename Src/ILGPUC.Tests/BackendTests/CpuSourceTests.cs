// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CpuSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks of generated CPU C# source for constructs C# rejects, which only the
/// compilation of an execution test program would otherwise reveal.
/// </summary>
public sealed class CpuSourceTests
{
    private static readonly Regex ConstantStore =
        new(@"\.ScatterFill\([^,]+, 0L?, activeMask\);");

    /// <summary>
    /// The kernels reading members of null views and the number of their
    /// stores of a constant zero.
    /// </summary>
    public static TheoryData<string, int, OptimizationLevel> EmptyViewCases
    {
        get
        {
            var data = new TheoryData<string, int, OptimizationLevel>();
            foreach (var opt in new[]
                { OptimizationLevel.O0, OptimizationLevel.O1, OptimizationLevel.O2 })
            {
                data.Add(nameof(ArrayViewKernels.EmptyViewIntLengthKernel), 1, opt);
                data.Add(nameof(ArrayViewKernels.EmptyViewMembersKernel), 5, opt);
                data.Add(nameof(ArrayViewKernels.DefaultViewMembersKernel), 5, opt);
                data.Add(nameof(ArrayViewKernels.EmptyViewElementKernel), 0, opt);
            }
            return data;
        }
    }

    /// <summary>
    /// The length of a null view (the empty view or a default view) is the
    /// constant zero, and the remaining members of a null view are accessed on
    /// a typed default: C# has no member access on the untyped default
    /// literal (CS8716).
    /// </summary>
    [Theory]
    [MemberData(nameof(EmptyViewCases))]
    public void EmptyViewMembers_AreConstantsOrTypedDefaults(
        string kernelName,
        int constantStores,
        OptimizationLevel opt)
    {
        var kernel = typeof(ArrayViewKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(BackendType.CPU);
        var source = helper.GenerateBackendCode(
            kernel,
            BackendType.CPU,
            new CompilationProperties(OptimizationLevel: opt)).SourceCode;

        Assert.DoesNotContain("default.", source);
        Assert.Equal(constantStores, ConstantStore.Matches(source).Count);
    }

    private static class ScheduleKernels
    {
        public static void DivergentBreakKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int x = index.X % 9;
            int k = 0;
            int sum = 0;
            do
            {
                k++;
                if (k * x > 20)
                    break;
                sum += k;
            }
            while (k < 8);
            data[index] = sum * 100 + k;
        }
    }

    private static string GenerateCpuSource(MethodInfo kernel)
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        return helper.GenerateBackendCode(kernel, BackendType.CPU).SourceCode;
    }

    /// <summary>
    /// The block entry masks and the edge mask of the entry point come from the
    /// buffer pool of the launch, which clears them for every call, instead of
    /// being allocated in every call.
    /// </summary>
    private static void AssertPooledMasks(string source)
    {
        Assert.DoesNotContain("new bool[SIMDWidth]", source);
        var masks = Regex.Matches(
            source,
            @"var (_bm_\d+|_edgeMask) = pool\.GetMask\((\d+)\);");
        Assert.True(masks.Count >= 3, "block entry masks and the edge mask");
        Assert.Equal(
            Enumerable.Range(0, masks.Count),
            masks.Select(m => int.Parse(m.Groups[2].Value)));
        Assert.Contains("public bool[] GetMask(int index)", source);
        Assert.Contains("Array.Clear(mask);", source);
    }

    /// <summary>
    /// A loop that lanes leave in different iterations through a break: the loop
    /// header runs while lanes are waiting at it, the lanes that leave wait in the
    /// entry mask of the exit block, which follows the loop, and the lanes that
    /// continue wait in the header mask.
    /// </summary>
    [Fact]
    public void DivergentLoopExit_WaitsInTheMaskOfTheExitBlock()
    {
        var source = GenerateCpuSource(typeof(ScheduleKernels).GetMethod(
            nameof(ScheduleKernels.DivergentBreakKernel))!);
        AssertPooledMasks(source);

        var loop = Regex.Match(
            source,
            @"while \(true\)\s*\{\s*block_(?<header>\d+): ;\s*" +
            @"if \(!CPUVectorIntrinsics\.TakeMask\(activeMask, " +
            @"_bm_\k<header>\)\) break;");
        Assert.True(loop.Success, "the loop of the kernel runs while lanes wait");
        string header = loop.Groups["header"].Value;

        // The exit block follows the loop and takes the waiting lanes
        var exit = Regex.Match(
            source[loop.Index..],
            @"\n\s*\}\n\s*block_(?<exit>\d+): ;\s*" +
            @"if \(CPUVectorIntrinsics\.TakeMask\(activeMask, _bm_\k<exit>\)\)");
        Assert.True(exit.Success, "the exit block takes the lanes after the loop");
        string exitBlock = exit.Groups["exit"].Value;
        Assert.NotEqual(header, exitBlock);

        // Inside of the loop, lanes are added to the exit mask (the break) and to
        // the header mask (the next iteration)
        string body = source[loop.Index..(loop.Index + exit.Index)];
        Assert.Contains(
            $"AccumulateMask(_bm_{exitBlock}, _edgeMask);",
            body,
            System.StringComparison.Ordinal);
        Assert.Contains(
            $"AccumulateMask(_bm_{header}, _edgeMask);",
            body,
            System.StringComparison.Ordinal);
    }

    /// <summary>
    /// An irreducible loop with two entries has two headers: it runs while lanes
    /// wait at either of them, and each header is entered through its own mask.
    /// </summary>
    [Fact]
    public void IrreducibleLoop_RunsWhileLanesWaitAtAnyHeader()
    {
        var source = GenerateCpuSource(typeof(BasicJumpKernels).GetMethod(
            nameof(BasicJumpKernels.IrreducibleGotoKernel))!);
        AssertPooledMasks(source);

        var loop = Regex.Match(
            source,
            @"while \(true\)\s*\{\s*if \(!\(CPUVectorIntrinsics\.Any\(" +
            @"(?<first>_bm_\d+)\) \|\| CPUVectorIntrinsics\.Any\(" +
            @"(?<second>_bm_\d+)\)\)\) break;");
        Assert.True(loop.Success, "the loop runs while lanes wait at a header");
        Assert.NotEqual(loop.Groups["first"].Value, loop.Groups["second"].Value);

        // Both headers are entered through their own masks inside of the loop
        foreach (var mask in new[] { "first", "second" })
        {
            Assert.Matches(
                $@"if \(CPUVectorIntrinsics\.TakeMask\(activeMask, " +
                $"{loop.Groups[mask].Value}\\)\\)",
                source[loop.Index..]);
        }
    }

    /// <summary>
    /// Explicitly grouped kernels, declared outside the
    /// <c>ILGPUC.Tests.Kernels</c> namespace so that the kernel registry does
    /// not discover them as implicitly grouped kernels.
    /// </summary>
    private static class GroupedKernels
    {
        public static void BarrierKernel(
            ArrayView1D<int, Stride1D.Dense> data)
        {
            long idx = Grid.GlobalThreadIndex;
            ILGPU.Group.Barrier();
            data[idx] = (int)idx;
        }

        public static void PlainKernel(
            ArrayView1D<int, Stride1D.Dense> data)
        {
            long idx = Grid.GlobalThreadIndex;
            data[idx] = (int)idx;
        }
    }

    /// <summary>
    /// Explicit groups of kernels that synchronize their group must fit into
    /// the SIMD lanes. The launcher rejects larger groups with an error that
    /// names the synchronization and the SIMD width instead of reporting the
    /// width as a device maximum; kernels without group synchronization are
    /// not limited this way.
    /// </summary>
    [Theory]
    [InlineData(nameof(GroupedKernels.BarrierKernel), true)]
    [InlineData(nameof(GroupedKernels.PlainKernel), false)]
    public void GroupedLaunch_RejectsWideGroupsOfSynchronizingKernels(
        string kernelName,
        bool synchronizes)
    {
        var kernel = typeof(GroupedKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper();
        var (compiled, launcher) = helper.GenerateLauncher(
            kernel,
            BackendType.CPU,
            EntryPointLaunch.Grouped(hasKernelIndex: false));

        Assert.Contains(
            $"SynchronizesGroups = {(synchronizes ? "true" : "false")};",
            compiled.SourceCode);
        Assert.Contains(
            "if (groupSize < 1 || groupSize > maxGroupSize)",
            launcher);
        Assert.Contains(
            ".SynchronizesGroups && groupSize > simdWidth)",
            launcher);
        Assert.Contains(
            "uses group barriers, group broadcasts or shared memory",
            launcher);
        Assert.Contains("--simd-width", launcher);
        // The SIMD width is never reported as the device maximum
        Assert.DoesNotContain("Math.Min(maxGroupSize", launcher);
    }
}
