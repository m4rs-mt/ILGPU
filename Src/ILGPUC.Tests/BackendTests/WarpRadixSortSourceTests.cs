// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpRadixSortSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that the lowered warp radix sort counts the lanes of the warp that run,
/// which are fewer than the warp size in the last warp of an implicitly grouped
/// launch or of a group whose size is not a multiple of the warp size.
/// </summary>
public sealed class WarpRadixSortSourceTests(ITestOutputHelper output)
{
    /// <summary>
    /// The targets that lower warp radix sorts with shuffles and the count of the
    /// running lanes in their source.
    /// </summary>
    public static TheoryData<BackendType, string> Targets => new()
    {
        { BackendType.Cuda, "__popc(__ballot_sync(__activemask(), true))" },
        { BackendType.ROCm, "__popcll(__ballot(true))" },
        { BackendType.OpenCL, "sub_group_reduce_add(1)" },
        { BackendType.Metal, "simd_sum(1)" },
    };

    /// <summary>
    /// The warp radix sort counts the running lanes of its warp.
    /// </summary>
    [Theory]
    [MemberData(nameof(Targets))]
    public void WarpRadixSort_CountsRunningLanes(BackendType backend, string count)
    {
        var kernel = typeof(RadixSortKernels).GetMethod(
            nameof(RadixSortKernels.WarpRadixSortAscendingInt32Kernel))!;
        using var helper = new CompilationHelper(backend);
        var source = helper.GenerateBackendCode(kernel, backend).SourceCode;
        output.WriteLine(source);
        Assert.Contains(count, source);
    }
}
