// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OpenCLNonUniformWorkGroupTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.OpenCL;
using ILGPUC.Backends;
using ILGPUC.Backends.OpenCL;
using ILGPUC.Compilers;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Implicitly grouped OpenCL launches whose extent is no multiple of the group size.
/// Where the device and the kernel support non-uniform work-groups, the launch covers
/// exactly the extent, so every work-item of the smaller last work-group reaches its
/// barriers and <c>Group.Dimension</c> reports the nominal group size. Elsewhere the
/// launch stays rounded up to whole work-groups and the kernel skips the work-items
/// past the extent.
/// </summary>
public sealed class OpenCLNonUniformWorkGroupTests
{
    /// <summary>
    /// Kernels launched with an explicit <c>KernelConfig</c>. Declared outside the
    /// <c>ILGPUC.Tests.Kernels</c> namespace so that the kernel registry does not
    /// discover them as implicitly grouped kernels.
    /// </summary>
    private static class GroupedLaunchKernels
    {
        public static void GroupedStoreKernel(
            ArrayView1D<int, Stride1D.Dense> data,
            int value)
        {
            long idx = Grid.GlobalThreadIndex;
            if (idx < data.Length)
                data[idx] = value;
        }
    }

    #region Launcher

    /// <summary>
    /// Implicitly grouped kernels per index dimension with the launch extents their
    /// launchers pass, 1 for the unused dimensions.
    /// </summary>
    public static TheoryData<string, int, string> ImplicitLaunches => new()
    {
        { nameof(KernelEntryPointKernels.Index1DKernel), 1, "userExtent, 1L, 1L" },
        {
            nameof(KernelEntryPointKernels.Index2DKernel),
            2,
            "(long)_dimX, (long)_dimY, 1L"
        },
        {
            nameof(KernelEntryPointKernels.Index3DKernel),
            3,
            "(long)_dimX, (long)_dimY, (long)_dimZ"
        },
    };

    /// <summary>
    /// Implicitly grouped launches pass the launch extents to the runtime, which
    /// launches exactly them on devices with non-uniform work-groups.
    /// </summary>
    [Theory]
    [MemberData(nameof(ImplicitLaunches))]
    public void ImplicitLaunch_PassesTheExtents(
        string kernelName,
        int dimensions,
        string extents)
    {
        var launch = GetLaunchArguments(
            typeof(KernelEntryPointKernels).GetMethod(kernelName)!,
            EntryPointLaunch.Implicit(dimensions));
        Assert.Equal(
            "clStream, clKernel, _ilgpuc_gX, _ilgpuc_gY, _ilgpuc_gZ, " +
            "_ilgpuc_bX, _ilgpuc_bY, _ilgpuc_bZ, " + extents,
            launch);
    }

    /// <summary>
    /// Explicitly grouped launches keep the NDRange of whole work-groups.
    /// </summary>
    [Fact]
    public void GroupedLaunch_LaunchesWholeWorkGroups()
    {
        var launch = GetLaunchArguments(
            typeof(GroupedLaunchKernels).GetMethod(
                nameof(GroupedLaunchKernels.GroupedStoreKernel))!,
            EntryPointLaunch.Grouped(hasKernelIndex: false));
        Assert.Equal(
            "clStream, clKernel, _ilgpuc_gX, _ilgpuc_gY, _ilgpuc_gZ, " +
            "_ilgpuc_bX, _ilgpuc_bY, _ilgpuc_bZ",
            launch);
    }

    /// <summary>
    /// Returns the arguments of the single kernel launch of the generated OpenCL
    /// launcher.
    /// </summary>
    private static string GetLaunchArguments(MethodInfo kernel, EntryPointLaunch launch)
    {
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var (_, wrapper) = helper.GenerateLauncher(kernel, BackendType.OpenCL, launch);
        var match = Assert.Single(
            Regex.Matches(
                wrapper,
                @"CLAPI\.CurrentAPI\.LaunchKernelWithStreamBinding3D\(([^;]*)\)\);"));
        return match.Groups[1].Value;
    }

    #endregion

    #region Launch Selection

    /// <summary>
    /// Fake devices (version, reported <c>CL_DEVICE_NON_UNIFORM_WORK_GROUP_SUPPORT</c>)
    /// with kernels of an OpenCL C version and the global size of an extent of 6117
    /// in work-groups of 512 (12 work-groups, the last one with 485 work-items).
    /// </summary>
    public static TheoryData<int, int, bool, int, int, long> FakeDevices => new()
    {
        // OpenCL 1.2 (Apple): rounded up, the query is never made
        { 1, 2, true, 1, 2, 6144L },
        // OpenCL 2.x: always non-uniform for OpenCL C 2.0 kernels
        { 2, 0, false, 2, 0, 6117L },
        { 2, 1, false, 2, 0, 6117L },
        { 2, 2, false, 2, 0, 6117L },
        // OpenCL 3.0: as reported by the device
        { 3, 0, true, 2, 0, 6117L },
        { 3, 0, true, 3, 0, 6117L },
        { 3, 0, false, 3, 0, 6144L },
        // Programs built for OpenCL C 1.x require uniform work-groups
        { 2, 0, false, 1, 2, 6144L },
        { 3, 0, true, 1, 2, 6144L },
    };

    /// <summary>
    /// The launch covers exactly the extent on devices with non-uniform work-groups
    /// and kernels compiled for OpenCL C 2.0 or newer, and whole work-groups
    /// elsewhere.
    /// </summary>
    [Theory]
    [MemberData(nameof(FakeDevices))]
    public void FakeDevice_SelectsTheGlobalSize(
        int deviceMajor,
        int deviceMinor,
        bool reportsSupport,
        int cMajor,
        int cMinor,
        long expectedGlobalSize)
    {
        bool queried = false;
        bool deviceSupport = HasNonUniformWorkGroups(
            new CLDeviceVersion(deviceMajor, deviceMinor),
            () =>
            {
                queried = true;
                return reportsSupport;
            });
        Assert.Equal(deviceMajor >= 3, queried);

        var capabilities = new CLAcceleratorCapabilities
        {
            NonUniformWorkGroups = deviceSupport,
        };
        bool kernelSupport = SupportsNonUniformWorkGroups(
            capabilities,
            new CLCVersion(cMajor, cMinor));
        Assert.Equal(
            expectedGlobalSize,
            GetGlobalWorkSize(kernelSupport, grid: 12, group: 512, extent: 6117L));
    }

    /// <summary>
    /// Global sizes of single dimensions: extents that fill whole work-groups and
    /// the unused dimensions stay as they are, an empty extent keeps the single
    /// work-item of today's launch, and no launch exceeds whole work-groups.
    /// </summary>
    [Theory]
    [InlineData(true, 3, 256, 768L, 768L)]
    [InlineData(true, 3, 256, 700L, 700L)]
    [InlineData(false, 3, 256, 700L, 768L)]
    [InlineData(true, 1, 1, 1L, 1L)]
    [InlineData(true, 1, 1, 0L, 1L)]
    [InlineData(true, 2, 8, 100L, 16L)]
    public void GlobalWorkSize_IsTheExtentWithinWholeWorkGroups(
        bool nonUniform,
        int grid,
        int group,
        long extent,
        long expected) =>
        Assert.Equal(expected, GetGlobalWorkSize(nonUniform, grid, group, extent));

    private static bool HasNonUniformWorkGroups(
        CLDeviceVersion version,
        Func<bool> querySupport) =>
        (bool)typeof(CLDevice)
            .GetMethod(
                "HasNonUniformWorkGroups",
                BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [version, querySupport])!;

    private static bool SupportsNonUniformWorkGroups(
        CLAcceleratorCapabilities capabilities,
        CLCVersion cVersion) =>
        (bool)typeof(CLKernel)
            .GetMethod(
                "SupportsNonUniformWorkGroups",
                BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [capabilities, cVersion])!;

    private static long GetGlobalWorkSize(
        bool nonUniform,
        int grid,
        int group,
        long extent) =>
        (long)typeof(CLAPI)
            .GetMethod(
                "GetGlobalWorkSize",
                BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [nonUniform, grid, group, extent])!;

    #endregion

    #region Group Dimension

    /// <summary>
    /// OpenCL C versions and the built-in reporting <c>Group.Dimension</c>.
    /// </summary>
    public static TheoryData<int, int, string> GroupDimensions => new()
    {
        { 1, 2, "get_local_size(0)" },
        { 2, 0, "get_enqueued_local_size(0)" },
        { 3, 0, "get_enqueued_local_size(0)" },
    };

    /// <summary>
    /// From OpenCL C 2.0 on, <c>Group.Dimension</c> is the nominal group size, also
    /// in the smaller last work-group of a non-uniform launch; OpenCL C 1.x has
    /// uniform work-groups only.
    /// </summary>
    [Theory]
    [MemberData(nameof(GroupDimensions))]
    public void GroupDimension_IsTheNominalGroupSize(
        int major,
        int minor,
        string groupDimension)
    {
        var source = GenerateGroupDimensionKernel(new OpenCLBackend(major, minor))
            .SourceCode;
        Assert.Contains(groupDimension, source, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(source, @"\bget_(enqueued_)?local_size\("));
    }

    /// <summary>
    /// The generated source compiles natively for every OpenCL C version.
    /// </summary>
    [SkippableTheory]
    [MemberData(nameof(GroupDimensions))]
    public async Task GroupDimension_CompilesNatively(
        int major,
        int minor,
        string groupDimension)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(BackendType.OpenCL),
            "Native compiler for OpenCL is not available");

        var backend = new OpenCLIntelBackend(major, minor);
        var code = GenerateGroupDimensionKernel(backend);
        Assert.Contains(groupDimension, code.SourceCode, StringComparison.Ordinal);

        var manager = await CompilerManagerFactory.ResolveAsync(
            CompilationTarget.OpenCLIntel);
        var result = await backend.CompileSourceAsync(
            code,
            manager,
            new CompilationProperties());
        Assert.NotNull(result);
        Assert.True(result!.Success, result.StdErr);
    }

    private static CodeGenerationResult GenerateGroupDimensionKernel(Backend backend)
    {
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var properties = new CompilationProperties();
        var module = helper.CompileToModule(
            typeof(GroupKernels).GetMethod(nameof(GroupKernels.GroupDimensionKernel))!,
            properties);
        module = properties.OptimizationLevel.CreateTransformer().Apply(
            properties,
            helper.TypeManager,
            module);
        return backend.GenerateCode(properties, helper.TypeManager, module);
    }

    #endregion
}
