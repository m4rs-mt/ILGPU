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
    /// Implicitly grouped kernels per index dimension. They all run as a 1D NDRange
    /// over all threads of their extent, so their launchers pass the number of
    /// threads of the launch in X and 1 in Y and Z, never the dimensions of a 2D or
    /// 3D extent.
    /// </summary>
    public static TheoryData<string, int> ImplicitLaunches => new()
    {
        { nameof(KernelEntryPointKernels.Index1DKernel), 1 },
        { nameof(KernelEntryPointKernels.Index2DKernel), 2 },
        { nameof(KernelEntryPointKernels.Index3DKernel), 3 },
    };

    /// <summary>
    /// Implicitly grouped launches pass the number of threads of their 1D NDRange to
    /// the runtime, which launches exactly them on devices with non-uniform
    /// work-groups.
    /// </summary>
    [Theory]
    [MemberData(nameof(ImplicitLaunches))]
    public void ImplicitLaunch_PassesTheExtents(string kernelName, int dimensions)
    {
        var launch = GetLaunchArguments(
            typeof(KernelEntryPointKernels).GetMethod(kernelName)!,
            EntryPointLaunch.Implicit(dimensions));
        Assert.Equal(
            "clStream, clKernel, _ilgpuc_gX, _ilgpuc_gY, _ilgpuc_gZ, " +
            "_ilgpuc_bX, _ilgpuc_bY, _ilgpuc_bZ, _ilgpuc_extent, 1L, 1L",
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
        bool deviceSupport = CLDevice.HasNonUniformWorkGroups(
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
        bool kernelSupport = CLKernel.SupportsNonUniformWorkGroups(
            capabilities,
            new CLCVersion(cMajor, cMinor));
        Assert.Equal(
            expectedGlobalSize,
            CLAPI.GetGlobalWorkSize(kernelSupport, grid: 12, group: 512, extent: 6117L));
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
        Assert.Equal(expected, CLAPI.GetGlobalWorkSize(nonUniform, grid, group, extent));

    /// <summary>
    /// The three dimensions of a launch are rounded independently and in order.
    /// </summary>
    [Theory]
    [InlineData(true, 700L, 5L, 2L, 700L, 5L, 2L)]
    [InlineData(false, 700L, 5L, 2L, 768L, 6L, 2L)]
    [InlineData(true, 0L, 1L, 0L, 768L, 1L, 2L)]
    public void GlobalWorkSizes_RoundEveryDimensionIndependently(
        bool nonUniform,
        long extentX,
        long extentY,
        long extentZ,
        long expectedX,
        long expectedY,
        long expectedZ)
    {
        var (x, y, z) = CLAPI.GetGlobalWorkSizes(
            nonUniform,
            gridX: 3, gridY: 3, gridZ: 2,
            groupX: 256, groupY: 2, groupZ: 1,
            extentX, extentY, extentZ);
        Assert.Equal((expectedX, expectedY, expectedZ), (x, y, z));
    }

    #endregion

    #region Real Devices

    private const string ProbeKernelName = "probe_global_size";

    private const string ProbeKernelSource =
        "__kernel void " + ProbeKernelName + "(__global int* sizes)\n" +
        "{\n" +
        "    if (get_global_id(0) + get_global_id(1) + get_global_id(2) == 0)\n" +
        "    {\n" +
        "        sizes[0] = (int)get_global_size(0);\n" +
        "        sizes[1] = (int)get_global_size(1);\n" +
        "        sizes[2] = (int)get_global_size(2);\n" +
        "    }\n" +
        "}\n";

    /// <summary>
    /// Returns true if the device runs non-uniform work-groups, determined from the
    /// OpenCL queries directly.
    /// </summary>
    private static bool QueryNonUniformWorkGroups(CLDevice device) =>
        device.DeviceVersion.Major == 2 ||
        (device.DeviceVersion.Major >= 3 &&
        CLAPI.CurrentAPI.GetDeviceInfo(
            device.DeviceId,
            CLDeviceInfoType.CL_DEVICE_NON_UNIFORM_WORK_GROUP_SUPPORT,
            out int support) == CLError.CL_SUCCESS &&
        support != 0);

    /// <summary>
    /// The capabilities of every real device report the support of non-uniform
    /// work-groups of the device.
    /// </summary>
    [SkippableFact]
    [Trait("Backend", "OpenCL")]
    [Trait("Category", "Execution")]
    public void RealDevices_ReportNonUniformWorkGroups()
    {
        Skip.IfNot(
            Availability.IsRuntimeAvailable(BackendType.OpenCL),
            "No OpenCL device available");

        foreach (CLDevice device in CLDevice.GetDevices(_ => true))
        {
            Assert.Equal(
                QueryNonUniformWorkGroups(device),
                device.Capabilities.NonUniformWorkGroups);
        }
    }

    /// <summary>
    /// Kernels loaded on real devices and launched implicitly run on the global
    /// size of the device and the OpenCL C version of the kernel: exactly the extent
    /// with non-uniform work-groups, and whole work-groups elsewhere.
    /// </summary>
    [SkippableTheory]
    [InlineData(1, 2)]
    [InlineData(2, 0)]
    [Trait("Backend", "OpenCL")]
    [Trait("Category", "Execution")]
    public void RealDevices_LaunchTheSelectedGlobalSize(int cMajor, int cMinor)
    {
        Skip.IfNot(
            Availability.IsRuntimeAvailable(BackendType.OpenCL),
            "No OpenCL device available");

        var cVersion = new CLCVersion(cMajor, cMinor);
        using var context = Context.Create(builder => builder.OpenCL());
        int launches = 0;
        foreach (var device in context.GetDevices<CLDevice>())
        {
            if (cVersion > device.CLStdVersion)
                continue;

            using var accelerator = (CLAccelerator)device.CreateAccelerator(context);
            var compiled = new CLCompiledKernel(
                Guid.NewGuid(),
                ProbeKernelName,
                CompiledKernelType.Auto,
                CompiledKernelSharedMemoryMode.Static,
                cVersion,
                ProbeKernelSource);
            using var kernel = new CLKernel(accelerator, compiled);

            bool expectNonUniform = QueryNonUniformWorkGroups(device) &&
                cMajor >= 2;
            Assert.Equal(expectNonUniform, kernel.NonUniformWorkGroups);

            using var buffer = accelerator.DefaultStream.Allocate1D<int>(3);
            CLException.ThrowIfFailed(
                CLAPI.CurrentAPI.SetKernelArgument(
                    kernel.KernelPtr,
                    0,
                    buffer.NativePtr));
            CLException.ThrowIfFailed(
                CLAPI.CurrentAPI.LaunchKernelWithStreamBinding3D(
                    (CLStream)accelerator.DefaultStream,
                    kernel,
                    12, 3, 2,
                    16, 2, 1,
                    181L, 5L, 2L));
            accelerator.Synchronize();

            // 12 x 3 x 2 work-groups of 16 x 2 x 1 work-items
            int[] expected = expectNonUniform ? [181, 5, 2] : [192, 6, 2];
            Assert.Equal(expected, buffer.GetAsArray1D());
            launches++;
        }
        Skip.If(launches < 1, $"No OpenCL device supports OpenCL C {cVersion}");
    }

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
    [Trait("Backend", "OpenCL")]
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
