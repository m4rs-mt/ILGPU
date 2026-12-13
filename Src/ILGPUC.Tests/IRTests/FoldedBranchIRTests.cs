// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FoldedBranchIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Util;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.Tests.Framework;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Tests that the frontend folds the branches whose conditions are
/// <c>static readonly</c> constants, so that no conditional branch, switch or
/// phi of several blocks is left in the kernel: no later pass removes what the
/// frontend leaves at O0.
/// </summary>
public sealed class FoldedBranchIRTests : DisposeBase
{
    private readonly CompilationHelper _helper = new();

    private static class Snippets
    {
        private static readonly bool Disabled = false;

        public static void DoWhileKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int value = index;
            do
            {
                value += 2;
            }
            while (Disabled);
            data[index] = value;
        }

        public static void SwitchKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int mode = Disabled ? 1 : 2;
            int value = index;
            switch (mode)
            {
                case 0:
                    value = index + 1;
                    break;
                case 1:
                    value = index * 3;
                    break;
                case 2:
                    value = index + 7;
                    break;
            }
            data[index] = value;
        }
    }

    [Theory]
    [InlineData(nameof(Snippets.DoWhileKernel))]
    [InlineData(nameof(Snippets.SwitchKernel))]
    public void ConstantCondition_LeavesNoBranchOrPhi(string kernelName)
    {
        var kernel = typeof(Snippets).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static).AsNotNull();
        var module = _helper.CompileToModule(kernel, new CompilationProperties());

        foreach (var method in module.Methods)
        {
            if (!method.HasImplementation)
                continue;
            foreach (var block in method.Blocks)
            {
                // The folded back edge leaves loop headers with a single
                // predecessor, whose phis have one argument
                foreach (var phi in block.PhiValues)
                {
                    Assert.True(
                        phi.NumArguments <= 1,
                        $"The kernel keeps the phi {phi} of several blocks.");
                }
                Assert.NotEqual(
                    BlockTerminationKind.Conditional, block.TerminationKind);
                Assert.NotEqual(BlockTerminationKind.Switch, block.TerminationKind);
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        _helper.Dispose();
        base.Dispose(disposing);
    }
}
