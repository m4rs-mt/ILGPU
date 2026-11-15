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

using ILGPUC.Frontend;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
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

    /// <summary>
    /// Calls of Interlocked.CompareExchange and Interlocked.Exchange of 8-bit and
    /// 16-bit values that the frontend first reaches during code generation, as in
    /// assemblies that the kernel's assembly does not reference directly, become the
    /// compare-exchange loops on their words instead of calls of the library
    /// methods, which call themselves. Interlocked.Read becomes a compare-exchange
    /// instead of its library body, which uses Unsafe.AsRef.
    /// </summary>
    [Theory]
    [InlineData(nameof(InterlockedKernels.InterlockedSmallCompareExchangeKernel))]
    [InlineData(nameof(InterlockedKernels.InterlockedReadKernel))]
    public void Interlocked_InCodeThatIsNotWalked_IsNotRecursive(string kernelName)
    {
        var kernel = typeof(InterlockedKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper();

        // The kernel's own assembly is not walked: the frontend reaches its calls
        // only during code generation
        var cache = new ILFrontendCache();
        cache.ForcedNonWalkableAssemblyNames.Add("ILGPUC.Tests");
        var module = AssertionRecorder.Run(() => helper.CompileToModule(
            kernel,
            frontendCache: cache));

        var libraryMethods = new List<string>();
        int compareExchanges = 0;
        foreach (var method in module.Methods)
        {
            if (method.Source?.DeclaringType == typeof(Interlocked))
                libraryMethods.Add(method.Source.ToString()!);
            if (!method.HasImplementation)
                continue;
            foreach (var block in method.Blocks)
            {
                foreach (var (value, _) in block.BasicBlockValues)
                {
                    if (value is AtomicCAS)
                        ++compareExchanges;
                }
            }
        }
        Assert.Empty(libraryMethods);
        Assert.True(compareExchanges > 0, "no compare-exchange");
    }
}
