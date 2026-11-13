// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StaticConstantIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System.Reflection;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Verifies the constants that static readonly char fields become: a 16-bit value
/// holding the char code, also inside a structure.
/// </summary>
public sealed class StaticConstantIRTests : CompilationTestBase
{
    public StaticConstantIRTests(ITestOutputHelper output) : base(output) { }

    private static MethodInfo Kernel(string name) =>
        GetKernel(typeof(StaticConstantKernels), name);

    // --- AfterFrontend ---

    [Fact]
    public void StaticChar_AfterFrontend() =>
        VerifyAfterFrontend(Kernel(nameof(StaticConstantKernels.StaticCharKernel)));

    [Fact]
    public void StaticCharField_AfterFrontend() =>
        VerifyAfterFrontend(Kernel(nameof(StaticConstantKernels.StaticCharFieldKernel)));

    // --- AfterGlobalOpt ---

    [Theory]
    [MemberData(nameof(TestTypes.OptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void StaticChar_AfterGlobalOpt(OptimizationLevel opt, CompilationMode mode) =>
        VerifyAfterGlobalOpt(
            Kernel(nameof(StaticConstantKernels.StaticCharKernel)),
            opt,
            mode);

    [Theory]
    [MemberData(nameof(TestTypes.OptLevelsAndModes), MemberType = typeof(TestTypes))]
    public void StaticCharField_AfterGlobalOpt(
        OptimizationLevel opt,
        CompilationMode mode) =>
        VerifyAfterGlobalOpt(
            Kernel(nameof(StaticConstantKernels.StaticCharFieldKernel)),
            opt,
            mode);
}
