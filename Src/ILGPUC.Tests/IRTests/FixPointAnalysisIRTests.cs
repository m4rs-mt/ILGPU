// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FixPointAnalysisIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.IR;
using ILGPUC.IR.Analyses;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using System.Collections.Generic;
using System.Reflection;
using Xunit;
using IRModule = ILGPUC.IR.ModuleValues.Module;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Tests the pure value handling of the <see cref="FixPointAnalysis{T, TDirection}"/>
/// sweeps.
/// </summary>
public sealed class FixPointAnalysisIRTests
{
    /// <summary>
    /// A kernel with a loop whose carried values change over several sweeps and
    /// pure values (<c>factor * 3</c>) that do not depend on any of them.
    /// </summary>
    private static class LoopKernels
    {
        public static void LoopKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data,
            int factor)
        {
            int sum = 0;
            for (int i = 0; i < data.IntLength; ++i)
                sum += data[i] + factor * 3;
            data[index] = sum;
        }
    }

    /// <summary>
    /// A bounded height analysis that counts how often it analyzes each value:
    /// every value is one level above its highest operand (up to a maximum), so
    /// the carried values of a loop change over several sweeps.
    /// </summary>
    private sealed class CountingAnalysis() : FixPointAnalysis<int, Forwards>()
    {
        private const int MaxLevel = 4;

        public Dictionary<Value, int> Counts { get; } = [];

        protected override bool AnalyzesPureValues => true;

        protected override int Merge(int first, int second) =>
            System.Math.Max(first, second);

        protected override AnalysisValue<int> Analyze(
            Value value,
            GlobalValueMap<AnalysisValue<int>> data)
        {
            Counts[value] = Counts.GetValueOrDefault(value) + 1;
            if (value is PhiValue phiValue)
                return MergePhiValue(phiValue, data);

            int level = 0;
            foreach (var operand in value.Values)
            {
                if (data.TryGetValue(operand, out var operandValue))
                    level = System.Math.Max(level, operandValue.Data);
            }
            return AnalysisValue.Create(
                System.Math.Min(level + 1, MaxLevel),
                value.Type);
        }

        public void Run(Method entry) => AnalyzeModule(entry);
    }

    /// <summary>
    /// Returns true if the pure value only depends on parameters and constants.
    /// </summary>
    private static bool IsLoopInvariant(Value value) =>
        value switch
        {
            Parameter or PrimitiveValue => true,
            PureValue pureValue => IsLoopInvariantOperands(pureValue),
            _ => false,
        };

    private static bool IsLoopInvariantOperands(PureValue value)
    {
        foreach (var operand in value.Values)
        {
            if (!IsLoopInvariant(operand))
                return false;
        }
        return true;
    }

    [Fact]
    public void UnchangedPureValues_AreAnalyzedOnce()
    {
        using var helper = new CompilationHelper();
        var kernel = typeof(LoopKernels).GetMethod(
            nameof(LoopKernels.LoopKernel),
            BindingFlags.Public | BindingFlags.Static)!;
        var properties = new CompilationProperties();
        var frontendModule = helper.CompileToModule(kernel, properties);

        // Promote locals to SSA values to get the loop-carried phi values
        var builder = Transformer.CreateBuilder();
        builder.Add(static args => new SimplifyControlFlow(args));
        builder.Add(static args => new SSAConstruction(args));
        builder.Add(static args => new SSACleanup(args));
        IRModule module = builder.ToTransformer().Apply(
            properties, helper.TypeManager, frontendModule);

        var analysis = new CountingAnalysis();
        analysis.Run(module.EntryPoint);

        int numPhis = 0;
        int numInvariant = 0;
        int numDependent = 0;
        foreach (var (value, count) in analysis.Counts)
        {
            if (value is PhiValue)
            {
                // The loop-carried values change over several sweeps
                Assert.True(count >= 3, $"{value}: {count} analyses");
                ++numPhis;
            }
            else if (value is PureValue pureValue && IsLoopInvariantOperands(pureValue))
            {
                // Nothing the value depends on changes: once is enough
                Assert.True(count == 1, $"{value}: {count} analyses");
                ++numInvariant;
            }
            else if (value is PureValue)
            {
                ++numDependent;
            }
        }

        Assert.True(numPhis > 0, "the kernel must contain loop-carried values");
        Assert.True(numInvariant > 0, "the kernel must contain invariant pure values");
        Assert.True(numDependent > 0, "the kernel must contain dependent pure values");
    }
}
