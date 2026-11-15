// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InterlockedCompareExchangeIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// <c>Interlocked.CompareExchange(ref location, value, comparand)</c> takes the
/// value before the comparand, the reverse of <c>Atomic.CompareExchange</c>. The
/// compare-and-swap it becomes must store the value and compare with the comparand.
/// </summary>
public sealed class InterlockedCompareExchangeIRTests
{
    public static TheoryData<string, OptimizationLevel> Kernels
    {
        get
        {
            var data = new TheoryData<string, OptimizationLevel>();
            foreach (var kernel in new[]
                {
                    nameof(InterlockedKernels.InterlockedCompareExchangeKernel),
                    nameof(InterlockedKernels.InterlockedCompareExchange64Kernel),
                })
            {
                data.Add(kernel, OptimizationLevel.O1);
                data.Add(kernel, OptimizationLevel.O2);
            }
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Kernels))]
    public void InterlockedCompareExchange_ComparesWithTheComparand(
        string kernelName,
        OptimizationLevel level)
    {
        var kernel = typeof(InterlockedKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper();
        var properties = new CompilationProperties(OptimizationLevel: level);
        var module = AssertionRecorder.Run(() => level
            .CreateTransformer()
            .Apply(properties, helper.TypeManager, helper.CompileToModule(
                kernel,
                properties)));

        // Each compare-and-swap of the kernel as (value, comparand) parameter names
        var operands = new List<(string?, string?)>();
        foreach (var method in module.Methods)
        {
            if (!method.HasImplementation || method.Source?.Name != kernelName)
                continue;
            foreach (var block in method.Blocks)
            {
                foreach (var (value, _) in block.BasicBlockValues)
                {
                    if (value is AtomicCAS cas)
                    {
                        operands.Add((
                            (cas.Value as Parameter)?.Name,
                            (cas.Compare as Parameter)?.Name));
                    }
                }
            }
        }

        var types = kernel.GetParameters()
            .Where(p => p.Name!.EndsWith("Value"))
            .Select(p => p.Name![..^"Value".Length])
            .ToArray();
        Assert.Equal(3, types.Length);
        Assert.Equal(
            types.Select(t => ((string?)$"{t}Value", (string?)$"{t}Comparand")),
            operands);
    }
}
