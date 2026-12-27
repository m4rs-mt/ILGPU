// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CompositeMergeGuardTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.Tests.Framework;
using System;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Guards the CPU backend's rejection of composite-typed phis that merge under a
/// per-lane divergent condition.
/// </summary>
/// <remarks>
/// The masked-if and masked-switch emitters can only blend primitive phis per
/// lane; a composite one would be flattened onto whichever arm ran last. The
/// backend raises a named diagnostic instead of emitting that flattening, so the
/// kernel below must fail compilation rather than produce a quiet miscompile.
/// The primitive twin asserts the guard has not swallowed merges the Select
/// path already handles.
/// </remarks>
public sealed class CompositeMergeGuardTests
{
    // Defined here (rather than under Kernels/) so KernelRegistry does not pick
    // the kernels up for the other backends, which handle these merges natively.
    private static class CompositeMergeKernels
    {
        /// <summary>
        /// Picks between two views of the same buffer under a lane-dependent
        /// condition, so the merge phi carries a view (a composite type).
        /// </summary>
        public static void ViewMergeUnderDivergentConditionKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            ArrayView1D<int, Stride1D.Dense> chosen;
            if (index.X < 2)
                chosen = data.SubView(0, 4);
            else
                chosen = data;

            data[index] = chosen[0];
        }

        /// <summary>
        /// The same divergent merge over primitives, which the Select path blends
        /// per lane and which must keep compiling.
        /// </summary>
        public static void PrimitiveMergeUnderDivergentConditionKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int chosen;
            if (index.X < 2)
                chosen = 1;
            else
                chosen = 2;

            data[index] = chosen;
        }
    }

    [Fact]
    public void ViewMerge_UnderDivergentCondition_ThrowsInternalCompilerException()
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        var kernel = typeof(CompositeMergeKernels).GetMethod(
            nameof(CompositeMergeKernels
                .ViewMergeUnderDivergentConditionKernel),
            BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException(
                "Kernel method not found.");

        var exception = Assert.Throws<InternalCompilerException>(() =>
            helper.GetNormalizedIR(kernel, IRDumpPoint.AfterBackendTransforms));

        // Pin the diagnostic's shape wording, not any tracked-gap identifier:
        // a reader can tell this apart from an ordinary internal error without
        // depending on a private member name surviving refactors. Fragments
        // mirror GuardCompositeMerge's throw-site message verbatim.
        Assert.Contains("composite-typed phi", exception.Message);
        Assert.Contains(
            "per-lane divergent condition", exception.Message);
    }

    [Fact]
    public void PrimitiveMerge_UnderDivergentCondition_StillCompiles()
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        var kernel = typeof(CompositeMergeKernels).GetMethod(
            nameof(CompositeMergeKernels
                .PrimitiveMergeUnderDivergentConditionKernel),
            BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException(
                "Kernel method not found.");

        var ir = helper.GetNormalizedIR(kernel, IRDumpPoint.AfterBackendTransforms);

        Assert.False(string.IsNullOrWhiteSpace(ir));
    }
}
