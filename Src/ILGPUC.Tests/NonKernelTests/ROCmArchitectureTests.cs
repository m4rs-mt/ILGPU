// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ROCmArchitectureTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime.ROCm;
using System;
using System.Text;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Checks the validation of the <c>gcnArchName</c> field that the ROCm runtime reads
/// from the device properties at a fixed offset.
/// </summary>
public sealed class ROCmArchitectureTests
{
    /// <summary>
    /// Returns a null-terminated field with the content, padded with zeros.
    /// </summary>
    private static byte[] Field(string content)
    {
        var field = new byte[256];
        Encoding.ASCII.GetBytes(content).CopyTo(field, 0);
        return field;
    }

    /// <summary>
    /// Target IDs of processors, with and without feature flags, are accepted.
    /// </summary>
    [Theory]
    [InlineData("gfx1100")]
    [InlineData("gfx90a")]
    [InlineData("gfx90a:sramecc+:xnack-")]
    [InlineData("gfx942:sramecc+:xnack-")]
    public void TargetIds_AreAccepted(string targetId)
    {
        Assert.True(ROCmAPI.TryParseArchitecture(Field(targetId), out var architecture));
        Assert.Equal(targetId, architecture);
    }

    /// <summary>
    /// Fields of another layout hold other data: a garbage name must not become the
    /// target ID, which would make every kernel incompatible with the device.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("AMD Radeon RX 7900 XTX")]
    [InlineData("gfx")]
    [InlineData("gfx11 00")]
    [InlineData("xgfx1100")]
    public void OtherContent_IsRejected(string content)
    {
        Assert.False(ROCmAPI.TryParseArchitecture(Field(content), out var architecture));
        Assert.Equal(string.Empty, architecture);
    }

    /// <summary>
    /// Binary data and fields without a terminator are rejected.
    /// </summary>
    [Fact]
    public void BinaryOrUnterminatedFields_AreRejected()
    {
        var unterminated = new byte[256];
        Array.Fill(unterminated, (byte)'g');
        Assert.False(ROCmAPI.TryParseArchitecture(unterminated, out var architecture));
        Assert.Equal(string.Empty, architecture);

        var binary = Field("gfx1100");
        binary[3] = 0xff;
        Assert.False(ROCmAPI.TryParseArchitecture(binary, out architecture));
        Assert.Equal(string.Empty, architecture);
    }
}
