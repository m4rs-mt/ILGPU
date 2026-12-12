// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CLWorkGroupCollectivesCapabilityTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.OpenCL;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Checks that an OpenCL kernel that requires the work-group collective functions
/// is incompatible with a device without them, such as an OpenCL C 3.0 device
/// that does not report them, and compatible with a device that has them.
/// </summary>
public sealed class CLWorkGroupCollectivesCapabilityTests
{
    private static readonly CLAcceleratorCapabilities Required =
        new() { WorkGroupCollectives = true };

    [Fact]
    public void DeviceWithoutWorkGroupCollectives_IsIncompatible()
    {
        var device = new CLAcceleratorCapabilities { SubGroups = true };
        Assert.False(device.IsCompatible(Required));
        var exception = Assert.Throws<CapabilityNotSupportedException>(
            () => device.CheckCompatibility(Required));
        Assert.Contains(
            nameof(CLAcceleratorCapabilities.WorkGroupCollectives),
            exception.Message);
    }

    [Fact]
    public void DeviceWithWorkGroupCollectives_IsCompatible()
    {
        var device = new CLAcceleratorCapabilities { WorkGroupCollectives = true };
        Assert.True(device.IsCompatible(Required));
        device.CheckCompatibility(Required);
        Assert.True(device.IsCompatible(new CLAcceleratorCapabilities()));
    }
}
