// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupDivergenceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR;
using ILGPUC.IR.Analyses;
using ILGPUC.IR.BasicBlockValues.Construction;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.ModuleValues.Construction;
using ILGPUC.IR.PureValues;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests the group divergence analysis at the IR level.
/// </summary>
public sealed class GroupDivergenceTests
{
    /// <summary>
    /// A branch on the group thread count is the same for all threads of a
    /// group, so the blocks behind it are reached by all threads, while a branch
    /// on a parameter, which may be the index of the thread, is not.
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void Branch_OnGroupThreadCount_IsUniform(
        bool onGroupThreadCount,
        bool expectedUniform)
    {
        var module = new ModuleBuilder(
            new CompilationProperties(),
            new Generation(),
            Location.Unknown,
            new TypeInformationManager());
        var intType = module.GetPrimitiveType(BasicValueType.Int32);
        var method = module.GetOrCreateMethod(new MethodDeclaration(
            MethodHandle.Create("Branch"),
            intType,
            MethodFlags.EntryPoint));
        var value = method.CreateParameter(intType, "value");
        var thenBlock = method.CreateBasicBlock(Location.Unknown, "Then");
        var exitBlock = method.CreateBasicBlock(Location.Unknown, "Exit");

        var entry = method.EntryBuilder;
        Value left = onGroupThreadCount
            ? entry.CreateGroupThreadCountValue(Location.Unknown)
            : value;
        var condition = entry.CreateCompare(
            Location.Unknown,
            left,
            entry.CreatePrimitiveValue(Location.Unknown, 1),
            CompareKind.Equal);
        entry.CreateConditionalTermination(
            condition,
            thenBlock.BasicBlock,
            exitBlock.BasicBlock);
        thenBlock.CreateUnconditionalTermination(exitBlock.BasicBlock);
        exitBlock.CreateReturnTermination(
            exitBlock.CreatePrimitiveValue(Location.Unknown, 0));
        var sealedMethod = method.Seal();

        var divergence = new GroupDivergence(sealedMethod);
        Assert.Equal(
            expectedUniform,
            divergence.IsReachedByAllThreads(thenBlock.BasicBlock));
    }
}
