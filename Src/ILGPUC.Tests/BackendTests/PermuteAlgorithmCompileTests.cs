// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: PermuteAlgorithmCompileTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// The kernels of Permute (its key kernel and the kernels of its nested pairs sort)
/// compile on every backend without warnings.
/// </summary>
public sealed class PermuteAlgorithmCompileTests : AlgorithmCompileTestBase
{
    /// <summary>
    /// The programs whose algorithm calls are compiled.
    /// </summary>
    private static readonly string[] Programs =
    [
        "TestPrograms/Algorithms/Permute/PermuteAlgorithms.cs",
    ];

    [SkippableFact]
    [Trait("Backend", "Cuda")]
    public Task Cuda_PermuteAlgorithms_Compile() =>
        AssertCompilesWithoutWarningsAsync(BackendType.Cuda, Programs);

    [SkippableFact]
    [Trait("Backend", "ROCm")]
    public Task ROCm_PermuteAlgorithms_Compile() =>
        AssertCompilesWithoutWarningsAsync(BackendType.ROCm, Programs);

    [SkippableFact]
    [Trait("Backend", "OpenCL")]
    public Task OpenCL_PermuteAlgorithms_Compile() =>
        AssertCompilesWithoutWarningsAsync(BackendType.OpenCL, Programs);

    [SkippableFact]
    [Trait("Backend", "Metal")]
    public Task Metal_PermuteAlgorithms_Compile() =>
        AssertCompilesWithoutWarningsAsync(BackendType.Metal, Programs);

    [SkippableFact]
    public Task CPU_PermuteAlgorithms_Compile() =>
        AssertCompilesWithoutWarningsAsync(BackendType.CPU, Programs);

    /// <summary>
    /// Every Permute call of the program is one call site: its tree holds the key
    /// kernel and the kernels of the nested pairs sort, which are part of that call
    /// (no further call of RadixSortPairs is discovered in the user's code), and no
    /// kernel is shared with another call.
    /// </summary>
    [Fact]
    public void PermuteCalls_CompileTheirSortInTheirOwnTree()
    {
        var build = AlgorithmTestSupport.Build([File.ReadAllText(Programs[0])]);
        Assert.Empty(build.Diagnostics.Select(d => d.ToString()));
        var instantiation = build.Instantiation;
        Assert.Equal(5, instantiation.Calls.Count);
        Assert.Equal(instantiation.Calls.Count, instantiation.AlgorithmTrees.Count);
        var kernelsByTree = build.Analysis!.AllKernels
            .GroupBy(k => k.LaunchInfo.Invocation.SyntaxTree)
            .ToDictionary(g => g.Key, g => g.Select(k => k.KernelName).ToList());
        foreach (var call in instantiation.Calls)
        {
            Assert.True(
                kernelsByTree.TryGetValue(call.Tree, out var names) && names.Count > 1,
                $"The call at {call.Location} has no key and sort kernels of its own");
            Assert.Contains(
                "RadixSortPairs",
                call.Tree.ToString(),
                StringComparison.Ordinal);
        }
        var shared = build.Analysis.AllKernels
            .GroupBy(k => k.KernelName)
            .Where(g => g.Select(k => k.LaunchInfo.Invocation.SyntaxTree)
                .Distinct()
                .Count() > 1);
        Assert.Empty(shared.Select(g => g.Key));
    }
}
