// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: DeepInliningRegressionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System.Reflection;
using System.Threading.Tasks;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.KnownIssues;

/// <summary>
/// Regression tests for the inliner/seal bug that caused orphan blocks during
/// deep inlining chains: blocks were created but never registered, leaving phi
/// nodes citing unregistered blocks.
/// </summary>
/// <remarks>
/// The corruption happens in the frontend and IR, ahead of any backend, so the
/// shape of the failure is backend-invariant. These pin it to Metal, which has
/// a native compilation target and can therefore be pushed all the way through
/// source generation and code emission. Asserting on the emitted source alone
/// would miss a regression that only surfaces once a real compiler sees it.
/// </remarks>
public sealed class DeepInliningRegressionTests : BackendTestBase
{
    public DeepInliningRegressionTests(ITestOutputHelper output)
        : base(output, BackendType.Metal)
    {
    }

    /// <summary>
    /// A kernel whose body folds several helper calls into one expression drives
    /// the inliner into a deep chaining history. The merge that reunites the
    /// folded arms must cite only blocks the seal actually registered.
    /// </summary>
    [Fact]
    public Task ComplexCombination_KernelCompilesWithoutOrphanBlocks()
    {
        var kernel = GetKernel(
            typeof(DeepInliningKernels),
            nameof(DeepInliningKernels.ComplexCombinationKernel));

        return CompileAndRequireSuccess(kernel);
    }

    /// <summary>
    /// Three levels of nested helper calls, deep enough that a missed block
    /// registration surfaces as a phi citing a block no successor list names.
    /// </summary>
    [Fact]
    public Task TripleNested_KernelCompilesWithoutOrphanBlocks()
    {
        var kernel = GetKernel(
            typeof(DeepInliningKernels),
            nameof(DeepInliningKernels.TripleNestedKernel));

        return CompileAndRequireSuccess(kernel);
    }

    /// <summary>
    /// Runs both halves of the pipeline the bug corrupted: source generation,
    /// which is where an unregistered block shows up as a dangling phi, and the
    /// native compile of the emitted source.
    /// </summary>
    private async Task CompileAndRequireSuccess(MethodInfo kernel)
    {
        AssertSourceGenerationSucceeds(kernel);

        await AssertNativeCompilationSucceeds(kernel);
    }
}
