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
using System.IO;
using System.Reflection;
using System.Threading;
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

        public FixPointAnalysisResult<int> Run(Method entry) => AnalyzeModule(entry);

        public int GetMaxLevel() => MaxLevel;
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
        var result = analysis.Run(module.EntryPoint);
        AssertFixPoint(analysis, result);

        int numPhis = 0;
        int numInvariant = 0;
        int numDependent = 0;
        foreach (var (value, count) in analysis.Counts)
        {
            if (value is PhiValue)
            {
                // The loop-carried values change over several sweeps
                if (count < 3)
                    Assert.Fail(
                        $"{value}: {count} analyses, expected at least 3");
                ++numPhis;
            }
            else if (value is PureValue pureValue && IsLoopInvariantOperands(pureValue))
            {
                // Nothing the value depends on changes: once is enough
                if (count != 1)
                    Assert.Fail($"{value}: {count} analyses, expected 1");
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

    /// <summary>
    /// Checks that the result is a fix point: every analyzed value that is not a phi
    /// value has the level its operands imply in the final result. A pure value that
    /// is not analyzed again after one of its operands changed keeps a stale level.
    /// </summary>
    private static void AssertFixPoint(
        CountingAnalysis analysis,
        FixPointAnalysisResult<int> result)
    {
        foreach (var value in analysis.Counts.Keys)
        {
            if (value is PhiValue)
                continue;

            int level = 0;
            foreach (var operand in value.Values)
                level = System.Math.Max(level, result.GetResult(operand).Data);
            int expected = System.Math.Min(level + 1, analysis.GetMaxLevel());
            Assert.True(
                result.GetResult(value).Data == expected,
                $"{value}: level {result.GetResult(value).Data}, expected {expected}");
        }
    }

    /// <summary>
    /// Builds a kernel whose result depends on a chain of <paramref name="depth"/>
    /// pure operations.
    /// </summary>
    private static MethodInfo CompileDeepChainKernel(int depth)
    {
        var source = new System.Text.StringBuilder();
        source.AppendLine("using ILGPU;");
        source.AppendLine("using ILGPU.Runtime;");
        source.AppendLine("public static class DeepChainKernels");
        source.AppendLine("{");
        source.AppendLine("    public static void DeepChainKernel(");
        source.AppendLine(
            "        Index1D index, ArrayView1D<int, Stride1D.Dense> data)");
        source.AppendLine("    {");
        source.AppendLine("        int value = data[index];");
        for (int i = 0; i < depth; ++i)
        {
            source.AppendLine("        value = value * 3;");
            source.AppendLine("        value = value + " + (i + 5) + ";");
        }
        source.AppendLine("        data[index] = value;");
        source.AppendLine("    }");
        source.AppendLine("}");

        var compilation = RoslynCompiler.CreateCompilation(
            [source.ToString()],
            "DeepChain",
            Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary);
        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream);
        Assert.True(emitted.Success);
        return System.Runtime.Loader.AssemblyLoadContext.Default
            .LoadFromStream(new MemoryStream(stream.ToArray()))
            .GetType("DeepChainKernels")!
            .GetMethod("DeepChainKernel")!;
    }

    /// <summary>
    /// Runs the action on a new thread with the given stack size and rethrows its
    /// failure.
    /// </summary>
    private static void RunOnThread(int stackSize, System.Action action)
    {
        System.Exception? failure = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    action();
                }
                catch (System.Exception exception)
                {
                    failure = exception;
                }
            },
            stackSize);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    /// <summary>
    /// A chain of thousands of dependent pure values is analyzed to the same fix
    /// point as short chains, so the pure values behind the chain are analyzed again
    /// whenever an operand changes. The frontend and the analysis run on threads with
    /// large stacks, as other walks of the IR (<c>ForEachValue</c>) still recurse into
    /// the operands.
    /// </summary>
    [Fact]
    public void DeepPureValueChains_DoNotOverflowTheStack()
    {
        var kernel = CompileDeepChainKernel(5000);
        IRModule? module = null;
        RunOnThread(
            256 * 1024 * 1024,
            () =>
            {
                using var helper = new CompilationHelper();
                module = helper.CompileToModule(kernel, new CompilationProperties());
            });

        int numValues = 0;
        RunOnThread(
            16 * 1024 * 1024,
            () =>
            {
                var analysis = new CountingAnalysis();
                var result = analysis.Run(module!.EntryPoint);
                AssertFixPoint(analysis, result);
                numValues = analysis.Counts.Count;
            });
        Assert.True(numValues >= 10000, $"only {numValues} values were analyzed");
    }
}
