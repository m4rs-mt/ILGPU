// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CLWorkItemLimitTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime.OpenCL;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.IO;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Verifies that OpenCL devices report the maximum number of work-items per
/// work-group in X, Y and Z (<c>CL_DEVICE_MAX_WORK_ITEM_SIZES</c>), and that sizes
/// beyond <see cref="int.MaxValue"/> do not fail the device enumeration.
/// </summary>
public sealed class CLWorkItemLimitTests
{
    /// <summary>
    /// Converts the values of <c>CL_DEVICE_MAX_WORK_ITEM_SIZES</c> like a device
    /// does (the helper is internal; ILGPU has no InternalsVisibleTo for the tests).
    /// </summary>
    private static Index3D GetMaxWorkItemSizes(params long[] sizes)
    {
        var method = typeof(CLDevice).GetMethod(
            "GetMaxWorkItemSizes",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        var values = Array.ConvertAll(sizes, size => new IntPtr(size));
        return (Index3D)method.Invoke(null, [values])!;
    }

    /// <summary>
    /// The limits are the first three values, as the device reports them.
    /// </summary>
    [Theory]
    [InlineData(new long[] { 1024, 1024, 64 }, 1024, 1024, 64)]
    [InlineData(new long[] { 256, 256, 256 }, 256, 256, 256)]
    [InlineData(new long[] { 512, 16, 4, 2 }, 512, 16, 4)]
    public void WorkItemLimits_AreTheReportedSizes(
        long[] sizes,
        int x,
        int y,
        int z) =>
        Assert.Equal(new Index3D(x, y, z), GetMaxWorkItemSizes(sizes));

    /// <summary>
    /// Sizes beyond <see cref="int.MaxValue"/> (CPU devices report up to
    /// <c>SIZE_MAX</c>) are clamped instead of throwing, and a missing size is one
    /// work-item.
    /// </summary>
    [SkippableFact]
    public void WorkItemLimits_AreClampedToInt()
    {
        Skip.IfNot(
            IntPtr.Size == 8,
            "The clamping of sizes beyond int is not tested in 32-bit processes yet");
        Assert.Equal(
            new Index3D(int.MaxValue, int.MaxValue, 1),
            GetMaxWorkItemSizes(1L << 40, long.MaxValue, 0));
    }

    /// <summary>
    /// The clamp that the device uses for <c>CL_DEVICE_MAX_WORK_GROUP_SIZE</c> and
    /// for every work-item size (the helper is private) keeps values in the range 1
    /// to <see cref="int.MaxValue"/>.
    /// </summary>
    [SkippableTheory]
    [InlineData(1L << 40, int.MaxValue)]
    [InlineData(long.MaxValue, int.MaxValue)]
    [InlineData(0L, 1)]
    [InlineData(-5L, 1)]
    [InlineData(1024L, 1024)]
    public void MaxWorkGroupSize_IsClampedToInt(long size, int expected)
    {
        Skip.IfNot(
            IntPtr.Size == 8,
            "The clamping of sizes beyond int is not tested in 32-bit processes yet");
        var method = typeof(CLDevice).GetMethod(
            "ClampToInt",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.Equal(expected, (int)method.Invoke(null, [new IntPtr(size)])!);
    }

    /// <summary>
    /// Every OpenCL device and accelerator reports limits that its largest
    /// work-group fits into in X.
    /// </summary>
    [SkippableFact]
    [Trait("Backend", "OpenCL")]
    [Trait("Category", "Execution")]
    public void OpenCL_ReportsWorkItemLimits()
    {
        Skip.IfNot(
            Availability.IsRuntimeAvailable(BackendType.OpenCL),
            "No OpenCL device is available yet");

        using var context = Context.Create(builder => builder.OpenCL());
        foreach (var device in CLDevice.GetDevices(_ => true))
        {
            var clDevice = (CLDevice)device;
            var limits = clDevice.MaxWorkItemSizes;
            Assert.True(limits.X >= clDevice.MaxNumThreadsPerGroup, device.ToString());
            Assert.True(limits.Y >= 1 && limits.Z >= 1, device.ToString());

            using var writer = new StringWriter();
            clDevice.PrintInformation(writer);
            Assert.Contains(
                $"Max work-items per dimension:            {limits}",
                writer.ToString(),
                StringComparison.Ordinal);

            using var accelerator = clDevice.CreateCLAccelerator(context);
            Assert.Equal(limits, accelerator.MaxWorkItemSizes);
        }
    }
}
