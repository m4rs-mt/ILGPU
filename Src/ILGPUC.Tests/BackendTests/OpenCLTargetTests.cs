// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OpenCLTargetTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends.OpenCL;
using System;
using System.CommandLine;
using System.Linq;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Tests of the OpenCL targets that <c>--opencl-target</c> selects: the backend
/// and the warp size each target name stands for.
/// </summary>
public sealed class OpenCLTargetTests
{
    /// <summary>
    /// The AMD targets compile for wavefronts of 64 (GCN, CDNA) and 32 (RDNA)
    /// work-items, the Intel target for sub-groups of 16, the generic target for
    /// the sub-group size the driver picks.
    /// </summary>
    [Theory]
    [InlineData("intel", typeof(OpenCLIntelBackend), 16)]
    [InlineData("amd", typeof(OpenCLAmdBackend), 64)]
    [InlineData("amd32", typeof(OpenCLAmdBackend), 32)]
    [InlineData("AMD32", typeof(OpenCLAmdBackend), 32)]
    [InlineData("source", typeof(OpenCLBackend), null)]
    public void Targets_CreateTheBackendOfTheirWarpSize(
        string target,
        Type backendType,
        int? warpSize)
    {
        var backend = OpenCLTargets.CreateBackend(target, 2, 0);
        Assert.IsType(backendType, backend);
        Assert.Equal(warpSize, backend.CurrentWarpSize);
    }

    /// <summary>
    /// Unknown target names select the generic target, as before.
    /// </summary>
    [Theory]
    [InlineData("amd64")]
    [InlineData("nvidia")]
    public void UnknownTargets_CreateTheGenericBackend(string target)
    {
        var backend = OpenCLTargets.CreateBackend(target, 2, 0);
        Assert.IsType<OpenCLBackend>(backend);
        Assert.Null(backend.CurrentWarpSize);
    }

    private static string[] GetErrors(string target)
    {
        var root = new RootCommand();
        _ = new Program.BuildCommand(root);
        return root.Parse(["build", "--opencl-target", target])
            .Errors
            .Select(error => error.Message)
            .ToArray();
    }

    /// <summary>
    /// The command line rejects unknown target names with a message that lists the
    /// valid targets, instead of silently selecting the generic target, and accepts
    /// the valid names in any case.
    /// </summary>
    [Theory]
    [InlineData("intell")]
    [InlineData("nvidia")]
    public void CommandLine_RejectsUnknownTargets(string target)
    {
        var error = Assert.Single(
            GetErrors(target),
            message => message.Contains(target, StringComparison.Ordinal));
        Assert.Contains("intel, amd, amd32, source", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("intel")]
    [InlineData("AMD32")]
    [InlineData("Source")]
    public void CommandLine_AcceptsKnownTargets(string target) =>
        Assert.DoesNotContain(
            GetErrors(target),
            message => message.Contains("OpenCL target", StringComparison.Ordinal));
}
