// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LambdaIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.IRTests;

public sealed class LambdaIRTests : CompilationTestBase
{
    public LambdaIRTests(ITestOutputHelper output) : base(output) { }

    // --- AfterFrontend ---

    [Fact]
    public void SimpleCapture_AfterFrontend() =>
        VerifyAfterFrontend(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.SimpleCaptureKernel)));

    [Fact]
    public void MultiCapture_AfterFrontend() =>
        VerifyAfterFrontend(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.MultiCaptureKernel)));

    [Fact]
    public void LambdaConditional_AfterFrontend() =>
        VerifyAfterFrontend(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.LambdaConditionalKernel)));

    [Fact]
    public void LambdaAppliedTwice_AfterFrontend() =>
        VerifyAfterFrontend(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.LambdaAppliedTwiceKernel)));

    [Fact]
    public void TwoLambdasCrossBlock_AfterFrontend() =>
        VerifyAfterFrontend(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.TwoLambdasCrossBlockKernel)));

    [Fact]
    public void TwoClosuresCrossBlock_AfterFrontend() =>
        VerifyAfterFrontend(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.TwoClosuresCrossBlockKernel)));

    [Fact]
    public void SharedClosureTwoLambdas_AfterFrontend() =>
        VerifyAfterFrontend(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.SharedClosureTwoLambdasKernel)));

    [Fact]
    public void SharedClosureNestedScopes_AfterFrontend() =>
        VerifyAfterFrontend(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.SharedClosureNestedScopesKernel)));

    [Fact]
    public void SharedClosureMethodGroup_AfterFrontend() =>
        VerifyAfterFrontend(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.SharedClosureMethodGroupKernel)));

    [Fact]
    public void SharedClosureLocalFunctions_AfterFrontend() =>
        VerifyAfterFrontend(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.SharedClosureLocalFunctionsKernel)));

    // --- AfterGlobalOpt ---

    [Theory]
    [MemberData(nameof(TestTypes.OptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void SimpleCapture_AfterGlobalOpt(OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterGlobalOpt(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.SimpleCaptureKernel)), opt, mode);

    [Theory]
    [MemberData(nameof(TestTypes.OptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void MultiCapture_AfterGlobalOpt(OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterGlobalOpt(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.MultiCaptureKernel)), opt, mode);

    [Theory]
    [MemberData(nameof(TestTypes.OptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void LambdaConditional_AfterGlobalOpt(OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterGlobalOpt(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.LambdaConditionalKernel)), opt, mode);

    [Theory]
    [MemberData(nameof(TestTypes.OptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void LambdaAppliedTwice_AfterGlobalOpt(OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterGlobalOpt(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.LambdaAppliedTwiceKernel)), opt, mode);

    [Theory]
    [MemberData(nameof(TestTypes.OptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void TwoLambdasCrossBlock_AfterGlobalOpt(OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterGlobalOpt(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.TwoLambdasCrossBlockKernel)), opt, mode);

    [Theory]
    [MemberData(nameof(TestTypes.OptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void TwoClosuresCrossBlock_AfterGlobalOpt(OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterGlobalOpt(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.TwoClosuresCrossBlockKernel)), opt, mode);

    [Theory]
    [MemberData(nameof(TestTypes.OptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void SharedClosureTwoLambdas_AfterGlobalOpt(OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterGlobalOpt(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.SharedClosureTwoLambdasKernel)), opt, mode);

    [Theory]
    [MemberData(nameof(TestTypes.OptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void SharedClosureNestedScopes_AfterGlobalOpt(OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterGlobalOpt(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.SharedClosureNestedScopesKernel)), opt, mode);

    [Theory]
    [MemberData(nameof(TestTypes.OptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void SharedClosureMethodGroup_AfterGlobalOpt(OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterGlobalOpt(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.SharedClosureMethodGroupKernel)), opt, mode);

    [Theory]
    [MemberData(nameof(TestTypes.OptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void SharedClosureLocalFunctions_AfterGlobalOpt(OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterGlobalOpt(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.SharedClosureLocalFunctionsKernel)), opt, mode);

    // --- AfterBackendTransforms ---

    [Theory]
    [MemberData(nameof(TestTypes.BackendTypesAndOptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void SimpleCapture_AfterBackendTransforms(BackendType backend, OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterBackendTransforms(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.SimpleCaptureKernel)),
            backend, opt, mode);

    [Theory]
    [MemberData(nameof(TestTypes.BackendTypesAndOptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void MultiCapture_AfterBackendTransforms(BackendType backend, OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterBackendTransforms(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.MultiCaptureKernel)),
            backend, opt, mode);

    [Theory]
    [MemberData(nameof(TestTypes.BackendTypesAndOptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void LambdaConditional_AfterBackendTransforms(BackendType backend, OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterBackendTransforms(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.LambdaConditionalKernel)),
            backend, opt, mode);

    [Theory]
    [MemberData(nameof(TestTypes.BackendTypesAndOptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void LambdaAppliedTwice_AfterBackendTransforms(BackendType backend, OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterBackendTransforms(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.LambdaAppliedTwiceKernel)),
            backend, opt, mode);

    [Theory]
    [MemberData(nameof(TestTypes.BackendTypesAndOptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void TwoLambdasCrossBlock_AfterBackendTransforms(BackendType backend, OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterBackendTransforms(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.TwoLambdasCrossBlockKernel)),
            backend, opt, mode);

    [Theory]
    [MemberData(nameof(TestTypes.BackendTypesAndOptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void TwoClosuresCrossBlock_AfterBackendTransforms(BackendType backend, OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterBackendTransforms(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.TwoClosuresCrossBlockKernel)),
            backend, opt, mode);

    [Theory]
    [MemberData(nameof(TestTypes.BackendTypesAndOptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void SharedClosureTwoLambdas_AfterBackendTransforms(BackendType backend, OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterBackendTransforms(GetKernel(
            typeof(LambdaKernels), nameof(LambdaKernels.SharedClosureTwoLambdasKernel)),
            backend, opt, mode);
}
