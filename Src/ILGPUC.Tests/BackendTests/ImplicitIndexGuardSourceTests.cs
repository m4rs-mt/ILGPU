// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ImplicitIndexGuardSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks the extent guard of implicitly grouped kernels on the GPU backends that
/// round the launch up to whole groups. The threads that fill the last group of a 1D
/// extent close to <see cref="int.MaxValue"/> have ids of 2^31 and more. Their int
/// index is negative, and the guard must still skip them. 2D and 3D launches run as
/// a 1D grid whose kernels rebuild the index from the 64-bit linear thread id, which
/// they compare with the 64-bit thread count of the extent.
/// </summary>
public sealed class ImplicitIndexGuardSourceTests
{
    #region Kernels

    internal static void Index1DKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = index;

    internal static void Index2DKernel(
        Index2D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index.X] = index.Y;

    internal static void Index3DKernel(
        Index3D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index.X] = index.Y + index.Z;

    internal static void LongIndex1DKernel(
        LongIndex1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = 1;

    internal static void LongIndex2DKernel(
        LongIndex2D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index.X] = (int)index.Y;

    internal static void LongIndex3DKernel(
        LongIndex3D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index.X] = (int)(index.Y + index.Z);

    #endregion

    #region Cases

    private static readonly BackendType[] Backends =
    [
        BackendType.Cuda,
        BackendType.ROCm,
        BackendType.OpenCL,
    ];

    private static readonly string[] Kernels1D =
    [
        nameof(Index1DKernel),
        nameof(LongIndex1DKernel),
    ];

    private static readonly string[] MultiDimensionalKernels =
    [
        nameof(Index2DKernel),
        nameof(Index3DKernel),
        nameof(LongIndex2DKernel),
        nameof(LongIndex3DKernel),
    ];

    public static TheoryData<BackendType, string> KernelCases() =>
        GetCases([.. Kernels1D, .. MultiDimensionalKernels]);

    public static TheoryData<BackendType, string> Kernel1DCases() =>
        GetCases(Kernels1D);

    private static TheoryData<BackendType, string> GetCases(string[] kernels)
    {
        var data = new TheoryData<BackendType, string>();
        foreach (var backend in Backends)
        {
            foreach (var kernel in kernels)
                data.Add(backend, kernel);
        }
        return data;
    }

    /// <summary>
    /// The guards of the kernels: 32-bit 1D indices are compared as unsigned, 64-bit
    /// 1D indices as they are, and the 64-bit linear thread id of 2D and 3D kernels
    /// with their thread count.
    /// </summary>
    public static TheoryData<BackendType, string, string> GuardCases()
    {
        var data = new TheoryData<BackendType, string, string>();
        foreach (var backend in Backends)
        {
            var u = backend == BackendType.OpenCL ? "(uint)" : "(unsigned int)";
            data.Add(backend, nameof(Index1DKernel),
                $"if ({u}param_0_index >= _ilgpuc_extent0) return;");
            data.Add(backend, nameof(LongIndex1DKernel),
                "if (param_0_index >= _ilgpuc_extent0) return;");
            foreach (var kernel in MultiDimensionalKernels)
                data.Add(backend, kernel, "if (_ilgpuc_i >= _ilgpuc_n) return;");
        }
        return data;
    }

    #endregion

    #region Tests

    /// <summary>
    /// The guard compares the thread ids of int indices as unsigned.
    /// </summary>
    [Theory]
    [MemberData(nameof(GuardCases))]
    public void ExtentGuard_ComparesThreadIds(
        BackendType backend,
        string kernelName,
        string guard)
    {
        var source = GenerateSource(backend, kernelName);
        Assert.Contains(guard, source, StringComparison.Ordinal);
    }

    /// <summary>
    /// 2D and 3D kernels compare their linear thread id with the thread count of the
    /// extent in 64 bits, so that no thread id wraps, and they have no guard of the
    /// rebuilt index fields.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda, nameof(Index2DKernel), 2)]
    [InlineData(BackendType.Cuda, nameof(LongIndex3DKernel), 3)]
    [InlineData(BackendType.ROCm, nameof(Index3DKernel), 3)]
    [InlineData(BackendType.ROCm, nameof(LongIndex2DKernel), 2)]
    [InlineData(BackendType.OpenCL, nameof(Index2DKernel), 2)]
    [InlineData(BackendType.OpenCL, nameof(LongIndex3DKernel), 3)]
    public void MultiDimensionalGuard_ComparesThreadCountIn64Bits(
        BackendType backend,
        string kernelName,
        int dimensions)
    {
        var source = GenerateSource(backend, kernelName);
        var wide = backend == BackendType.OpenCL ? "ulong" : "unsigned long long";
        var count = string.Join(
            " * ",
            Enumerable.Range(0, dimensions).Select(i => $"({wide})_ilgpuc_extent{i}"));
        Assert.Contains($"{wide} _ilgpuc_i = ", source, StringComparison.Ordinal);
        Assert.Contains($"{wide} _ilgpuc_n = {count};", source, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(source, @"if \(_ilgpuc_i >= _ilgpuc_n\) return;"));
        Assert.Empty(GuardPattern.Matches(source));
    }

    /// <summary>
    /// Evaluates the emitted index computation and guard of 1D kernels on the host
    /// with the conversions of C: the threads that the launch adds to the last group
    /// are skipped, also when their int index wraps, and the threads inside the
    /// extent pass with their thread id as index.
    /// </summary>
    [Theory]
    [MemberData(nameof(Kernel1DCases))]
    public void PaddedThreads_DoNotPassGuard(BackendType backend, string kernelName)
    {
        var components = ParseComponents(GenerateSource(backend, kernelName));
        Assert.NotEmpty(components);

        var failures = new List<string>();
        foreach (var component in components)
        {
            foreach (var groupSize in GroupSizes)
            {
                foreach (var extent in GetExtents(groupSize))
                    CheckLastGroup(component, groupSize, extent, failures);
            }
        }
        Assert.True(
            failures.Count == 0,
            $"{failures.Count} wrong guard results, for example:\n" +
            string.Join("\n", failures.Take(5)));
    }

    /// <summary>
    /// The kernels compile with the native compilers.
    /// </summary>
    private async Task Kernels_CompileNatively(BackendType backend, string kernelName)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(backend),
            $"Native compiler for {backend} is not available");

        using var helper = new CompilationHelper(backend);
        var result = await helper.CompileToNativeAsync(GetKernel(kernelName), backend);

        Assert.NotNull(result);
        Assert.True(result!.Success, $"Native compilation failed: {result.StdErr}");
    }

    [SkippableTheory]
    [MemberData(nameof(KernelCasesOf), BackendType.Cuda)]
    [Trait("Backend", "Cuda")]
    public Task Cuda_Kernels_CompileNatively(BackendType backend, string kernelName) =>
        Kernels_CompileNatively(backend, kernelName);

    [SkippableTheory]
    [MemberData(nameof(KernelCasesOf), BackendType.ROCm)]
    [Trait("Backend", "ROCm")]
    public Task ROCm_Kernels_CompileNatively(BackendType backend, string kernelName) =>
        Kernels_CompileNatively(backend, kernelName);

    [SkippableTheory]
    [MemberData(nameof(KernelCasesOf), BackendType.OpenCL)]
    [Trait("Backend", "OpenCL")]
    public Task OpenCL_Kernels_CompileNatively(BackendType backend, string kernelName) =>
        Kernels_CompileNatively(backend, kernelName);

    public static IEnumerable<object?[]> KernelCasesOf(BackendType backend) =>
        BackendRows.Select(KernelCases(), backend);

    #endregion

    #region Simulation

    /// <summary>
    /// One index component: the width of the value the computation converts the
    /// thread id to, and whether the guard compares it as unsigned 32-bit value.
    /// </summary>
    private sealed record Component(string Name, int Bits, bool UnsignedGuard);

    /// <summary>
    /// Group sizes. Thread ids reach 2^31 only for sizes that are not a power of
    /// two: the occupancy-based group sizes of CUDA and ROCm and the work-group size
    /// of OpenCL kernels can be 768, for example.
    /// </summary>
    private static readonly int[] GroupSizes =
        [32, 64, 85, 96, 256, 384, 640, 768, 1000, 1024];

    /// <summary>
    /// Extents whose last group has threads with ids of 2^31 and more, and small
    /// extents to check that the guard keeps the threads inside the extent.
    /// </summary>
    private static IEnumerable<long> GetExtents(int groupSize)
    {
        foreach (var below in new[] { 0, 1, groupSize / 2, groupSize - 1 })
            yield return int.MaxValue - below;
        yield return 1;
        yield return groupSize + 1;
        yield return 1000;
    }

    /// <summary>
    /// Evaluates the guard for the threads of the last group of the launch that
    /// rounds the extent up to whole groups.
    /// </summary>
    private static void CheckLastGroup(
        Component component,
        int groupSize,
        long extent,
        List<string> failures)
    {
        long groups = (extent + groupSize - 1) / groupSize;
        for (long thread = (groups - 1) * groupSize;
            thread < groups * groupSize;
            ++thread)
        {
            // The built-ins are unsigned 32-bit values: blockIdx * blockDim +
            // threadIdx on CUDA and ROCm, the 64-bit get_global_id on OpenCL,
            // which agree for thread ids below 2^32
            uint threadId = (uint)thread;
            long value = component.Bits == 32 ? (int)threadId : (long)threadId;
            long compared = component.UnsignedGuard ? (uint)value : value;
            bool skipped = compared >= extent;
            bool inside = thread < extent;
            if (skipped == !inside && (skipped || value == thread))
                continue;
            failures.Add(
                $"{component.Name}: group size {groupSize}, extent {extent}, " +
                $"thread {thread}, index {value}, skipped {skipped}");
        }
    }

    /// <summary>
    /// Matches the computation of a 1D index, for example
    /// <c>int param_0_index = (int)(blockIdx.x * ...</c>.
    /// </summary>
    private static readonly Regex ComputationPattern = new(
        @"^\s*(?:[\w ]+ )?(?<name>param_0_index(?:\.Field\d)?) = " +
        @"\((?<type>[\w ]+)\)",
        RegexOptions.Multiline);

    /// <summary>
    /// Matches the guard line of the kernel.
    /// </summary>
    internal static readonly Regex GuardPattern = new(
        @"^\s*if \((?<conditions>.*_ilgpuc_extent.*)\) return;",
        RegexOptions.Multiline);

    /// <summary>
    /// Returns the index components that a 1D kernel computes and guards.
    /// </summary>
    private static List<Component> ParseComponents(string source)
    {
        var guard = GuardPattern.Match(source);
        Assert.True(guard.Success, "No extent guard found.");
        var conditions = guard.Groups["conditions"].Value.Split(" || ");

        var components = new List<Component>();
        foreach (Match match in ComputationPattern.Matches(source))
        {
            var name = match.Groups["name"].Value;
            int bits = match.Groups["type"].Value switch
            {
                "int" => 32,
                "long" or "long long" => 64,
                var other => throw new InvalidOperationException(
                    $"Unexpected index type '{other}'."),
            };
            var condition = Assert.Single(
                conditions,
                c => Regex.IsMatch(c, $@"(^|\)){Regex.Escape(name)} >= "));
            bool unsignedGuard = condition.StartsWith("(uint)", StringComparison.Ordinal)
                || condition.StartsWith("(unsigned int)", StringComparison.Ordinal);
            components.Add(new Component(name, bits, unsignedGuard));
        }
        return components;
    }

    #endregion

    #region Helpers

    private static MethodInfo GetKernel(string kernelName) =>
        typeof(ImplicitIndexGuardSourceTests).GetMethod(
            kernelName,
            BindingFlags.NonPublic | BindingFlags.Static)!;

    private static string GenerateSource(BackendType backend, string kernelName)
    {
        using var helper = new CompilationHelper(backend);
        return helper.GenerateBackendCode(GetKernel(kernelName), backend).SourceCode;
    }

    #endregion
}
