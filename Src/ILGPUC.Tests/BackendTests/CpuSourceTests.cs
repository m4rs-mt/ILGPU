// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CpuSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Backends.CPU;
using ILGPUC.IR.Transformations;
using ILGPUC.Roslyn.Generation;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;
using OptimizationLevel = ILGPUC.OptimizationLevel;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks of generated CPU C# source for constructs C# rejects, which only the
/// compilation of an execution test program would otherwise reveal.
/// </summary>
public sealed class CpuSourceTests
{
    /// <summary>
    /// A conditional whose condition directly follows a prefix operator, a cast
    /// or an arithmetic operator, which then applies to the condition alone.
    /// </summary>
    private static readonly Regex UnparenthesizedConditional =
        new(@"(?:[-~!]|\(float\)|[*/+] )\w+ \? ");

    private static readonly Regex ParenthesizedConditional = new(@"\(\w+ \? ");

    /// <summary>
    /// The fragment that each kernel emits for its operator applied to a
    /// conditional: the operator, its cast or its call, and the parenthesized
    /// conditional.
    /// </summary>
    private static readonly System.Collections.Generic.Dictionary<string, string>
        ExpectedConditionals = new()
        {
            [nameof(UnaryPrecedenceKernels.AbsSelectIntKernel)] =
                @"CPUMathIntrinsics\.WrappingAbs\(\(\w+ \? ",
            [nameof(UnaryPrecedenceKernels.BinarySelectKernel)] =
                @"\(int\)\(\(\w+ \? ",
            [nameof(UnaryPrecedenceKernels.ConvertSelectKernel)] =
                @"\(float\)\(\w+ \? ",
            [nameof(UnaryPrecedenceKernels.FusedMultiplyAddSelectHalfKernel)] =
                @"\(float\)\(\w+ \? ",
            [nameof(UnaryPrecedenceKernels.FusedMultiplyAddSelectKernel)] =
                @"MultiplyAdd\(\(\w+ \? ",
            [nameof(UnaryPrecedenceKernels.NegSelectDoubleKernel)] = @"= -\(\w+ \? ",
            [nameof(UnaryPrecedenceKernels.NegSelectFloatKernel)] = @"= -\(\w+ \? ",
            [nameof(UnaryPrecedenceKernels.NegSelectHalfKernel)] = @"= -\(\w+ \? ",
            [nameof(UnaryPrecedenceKernels.NegSelectIntKernel)] = @"= -\(\w+ \? ",
            [nameof(UnaryPrecedenceKernels.NegSelectLongKernel)] = @"= -\(\w+ \? ",
            [nameof(UnaryPrecedenceKernels.NegSelectSByteKernel)] = @"= -\(\w+ \? ",
            [nameof(UnaryPrecedenceKernels.NotSelectBoolKernel)] = @"= !\(\w+ \? ",
            [nameof(UnaryPrecedenceKernels.NotSelectIntKernel)] = @"= ~\(\w+ \? ",
            [nameof(UnaryPrecedenceKernels.NotSelectShortKernel)] = @"= ~\(\w+ \? ",
            [nameof(UnaryPrecedenceKernels.RcpSelectFloatKernel)] =
                @"1\.0f / \(\w+ \? ",
            [nameof(UnaryPrecedenceKernels.SqrtSelectHalfKernel)] =
                @"Sqrt\(\(float\)\(\w+ \? ",
        };

    private static readonly Regex ConstantStore =
        new(@"\.ScatterFill\([^,]+, 0L?, activeMask\);");

    /// <summary>
    /// The kernels reading members of null views and the number of their
    /// stores of a constant zero.
    /// </summary>
    public static TheoryData<string, int, OptimizationLevel> EmptyViewCases
    {
        get
        {
            var data = new TheoryData<string, int, OptimizationLevel>();
            foreach (var opt in new[]
                { OptimizationLevel.O0, OptimizationLevel.O1, OptimizationLevel.O2 })
            {
                data.Add(nameof(ArrayViewKernels.EmptyViewIntLengthKernel), 1, opt);
                data.Add(nameof(ArrayViewKernels.EmptyViewMembersKernel), 5, opt);
                data.Add(nameof(ArrayViewKernels.DefaultViewMembersKernel), 5, opt);
                data.Add(nameof(ArrayViewKernels.EmptyViewElementKernel), 0, opt);
            }
            return data;
        }
    }

    /// <summary>
    /// The length of a null view (the empty view or a default view) is the
    /// constant zero, and the remaining members of a null view are accessed on
    /// a typed default: C# has no member access on the untyped default
    /// literal (CS8716).
    /// </summary>
    [Theory]
    [MemberData(nameof(EmptyViewCases))]
    public void EmptyViewMembers_AreConstantsOrTypedDefaults(
        string kernelName,
        int constantStores,
        OptimizationLevel opt)
    {
        var kernel = typeof(ArrayViewKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(BackendType.CPU);
        var source = helper.GenerateBackendCode(
            kernel,
            BackendType.CPU,
            new CompilationProperties(OptimizationLevel: opt)).SourceCode;

        Assert.DoesNotContain("default.", source);
        Assert.Equal(constantStores, ConstantStore.Matches(source).Count);
    }

    private static class ScheduleKernels
    {
        public static void DivergentBreakKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int x = index.X % 9;
            int k = 0;
            int sum = 0;
            do
            {
                k++;
                if (k * x > 20)
                    break;
                sum += k;
            }
            while (k < 8);
            data[index] = sum * 100 + k;
        }
    }

    private static string GenerateCpuSource(MethodInfo kernel)
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        return helper.GenerateBackendCode(kernel, BackendType.CPU).SourceCode;
    }

    /// <summary>
    /// The block entry masks and the edge mask of the entry point come from the
    /// buffer pool of the launch, which clears them for every call, instead of
    /// being allocated in every call.
    /// </summary>
    private static void AssertPooledMasks(string source)
    {
        Assert.DoesNotContain("new bool[SIMDWidth]", source);
        var masks = Regex.Matches(
            source,
            @"var (_bm_\d+|_edgeMask) = pool\.GetMask\((\d+)\);");
        Assert.True(masks.Count >= 3, "block entry masks and the edge mask");
        Assert.Equal(
            Enumerable.Range(0, masks.Count),
            masks.Select(m => int.Parse(m.Groups[2].Value)));
        Assert.Contains("public bool[] GetMask(int index)", source);
        Assert.Contains("Array.Clear(mask);", source);
    }

    /// <summary>
    /// A loop that lanes leave in different iterations through a break: the loop
    /// header runs while lanes are waiting at it, the lanes that leave wait in the
    /// entry mask of the exit block, which follows the loop, and the lanes that
    /// continue wait in the header mask.
    /// </summary>
    [Fact]
    public void DivergentLoopExit_WaitsInTheMaskOfTheExitBlock()
    {
        var source = GenerateCpuSource(typeof(ScheduleKernels).GetMethod(
            nameof(ScheduleKernels.DivergentBreakKernel))!);
        AssertPooledMasks(source);

        var loop = Regex.Match(
            source,
            @"while \(true\)\s*\{\s*block_(?<header>\d+): ;\s*" +
            @"if \(!CPUVectorIntrinsics\.TakeMask\(activeMask, " +
            @"_bm_\k<header>\)\) break;");
        Assert.True(loop.Success, "the loop of the kernel runs while lanes wait");
        string header = loop.Groups["header"].Value;

        // The exit block follows the loop and takes the waiting lanes
        var exit = Regex.Match(
            source[loop.Index..],
            @"\n\s*\}\n\s*block_(?<exit>\d+): ;\s*" +
            @"if \(CPUVectorIntrinsics\.TakeMask\(activeMask, _bm_\k<exit>\)\)");
        Assert.True(exit.Success, "the exit block takes the lanes after the loop");
        string exitBlock = exit.Groups["exit"].Value;
        Assert.NotEqual(header, exitBlock);

        // Inside of the loop, lanes are added to the exit mask (the break) and to
        // the header mask (the next iteration)
        string body = source[loop.Index..(loop.Index + exit.Index)];
        Assert.Contains(
            $"AccumulateMask(_bm_{exitBlock}, _edgeMask);",
            body,
            System.StringComparison.Ordinal);
        Assert.Contains(
            $"AccumulateMask(_bm_{header}, _edgeMask);",
            body,
            System.StringComparison.Ordinal);
    }

    /// <summary>
    /// An irreducible loop with two entries has two headers: it runs while lanes
    /// wait at either of them, and each header is entered through its own mask.
    /// </summary>
    [Fact]
    public void IrreducibleLoop_RunsWhileLanesWaitAtAnyHeader()
    {
        var source = GenerateCpuSource(typeof(BasicJumpKernels).GetMethod(
            nameof(BasicJumpKernels.IrreducibleGotoKernel))!);
        AssertPooledMasks(source);

        var loop = Regex.Match(
            source,
            @"while \(true\)\s*\{\s*if \(!\(CPUVectorIntrinsics\.Any\(" +
            @"(?<first>_bm_\d+)\) \|\| CPUVectorIntrinsics\.Any\(" +
            @"(?<second>_bm_\d+)\)\)\) break;");
        Assert.True(loop.Success, "the loop runs while lanes wait at a header");
        Assert.NotEqual(loop.Groups["first"].Value, loop.Groups["second"].Value);

        // Both headers are entered through their own masks inside of the loop
        foreach (var mask in new[] { "first", "second" })
        {
            Assert.Matches(
                $@"if \(CPUVectorIntrinsics\.TakeMask\(activeMask, " +
                $"{loop.Groups[mask].Value}\\)\\)",
                source[loop.Index..]);
        }
    }

    /// <summary>
    /// Explicitly grouped kernels, declared outside the
    /// <c>ILGPUC.Tests.Kernels</c> namespace so that the kernel registry does
    /// not discover them as implicitly grouped kernels.
    /// </summary>
    private static class GroupedKernels
    {
        public static void BarrierKernel(
            ArrayView1D<int, Stride1D.Dense> data)
        {
            long idx = Grid.GlobalThreadIndex;
            ILGPU.Group.Barrier();
            data[idx] = (int)idx;
        }

        public static void PlainKernel(
            ArrayView1D<int, Stride1D.Dense> data)
        {
            long idx = Grid.GlobalThreadIndex;
            data[idx] = (int)idx;
        }
    }

    /// <summary>
    /// A group runs in one call of the SIMD lanes. The launcher limits the groups
    /// of explicit launches to the SIMD width of the kernel, for every kernel and
    /// also if the stream has no accelerator (the stream resolves and validates the
    /// configuration against this limit), and runs every group in one call.
    /// </summary>
    [Theory]
    [InlineData(nameof(GroupedKernels.BarrierKernel), true)]
    [InlineData(nameof(GroupedKernels.PlainKernel), false)]
    public void GroupedLaunch_LimitsGroupsToTheSimdWidth(
        string kernelName,
        bool synchronizes)
    {
        var kernel = typeof(GroupedKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper();
        var (compiled, launcher) = helper.GenerateLauncher(
            kernel,
            BackendType.CPU,
            EntryPointLaunch.Grouped(hasKernelIndex: false));

        Assert.Contains(
            $"SynchronizesGroups = {(synchronizes ? "true" : "false")};",
            compiled.SourceCode);
        Assert.Contains(
            "config = stream.PrepareCPUKernelLaunch(config, maxGroupSize, ",
            launcher);
        Assert.Contains(
            "int maxGroupSize = Math.Min(simdWidth, " +
            "stream.Accelerator?.MaxNumThreadsPerGroup ?? simdWidth);",
            launcher);
        // One call per group: there are no chunks of a group
        Assert.Contains("for (long _group = 0; _group < gridSize; ++_group)", launcher);
        Assert.Contains("int activeLanes = groupSize;", launcher);
        Assert.DoesNotContain("chunksPerGroup", launcher);
        Assert.DoesNotContain("_offset", launcher);
    }

    /// <summary>
    /// Differences of pointers are computed on the integer values of their
    /// addresses, which are parenthesized: addresses such as view + 3 bind more
    /// loosely than the casts to integers.
    /// </summary>
    [Theory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public void PointerDifferences_ParenthesizeTheirAddresses(OptimizationLevel opt)
    {
        var kernel = typeof(ConvertIntKernels).GetMethod(
            nameof(ConvertIntKernels.PointerDifferencesKernel))!;
        using var helper = new CompilationHelper(BackendType.CPU);
        var source = helper.GenerateBackendCode(
            kernel,
            BackendType.CPU,
            new CompilationProperties(OptimizationLevel: opt)).SourceCode;
        Assert.Matches(@"\(long\)\(nint\)\(\w+\.Field0 \+ \d+\)", source);
        Assert.DoesNotMatch(@"\(nint\)\w", source);
    }

    /// <summary>
    /// The pointer fields of structures hold typed pointers, whereas the lanes of
    /// a per-lane pointer hold addresses: the fields that are read are converted
    /// to <c>nint</c> and the fields that are written are cast back to typed
    /// pointers, lane by lane.
    /// </summary>
    [Theory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public void PointerFields_AreConvertedPerLane(OptimizationLevel opt)
    {
        var kernel = typeof(PointerFieldKernels).GetMethod(
            nameof(PointerFieldKernels.SelectHolderKernel))!;
        using var helper = new CompilationHelper(BackendType.CPU);
        var source = helper.GenerateBackendCode(
            kernel,
            BackendType.CPU,
            new CompilationProperties(OptimizationLevel: opt)).SourceCode;

        Assert.Matches(@"= \(nint\)\w+\[_si\]\.Field0;", source);
        Assert.Matches(@"Field0 = \(int\*\)[\w.]+\[_si\]", source);
    }

    /// <summary>
    /// The kernels applying operators to uniform conditionals.
    /// </summary>
    public static TheoryData<string, OptimizationLevel> UnaryOfConditionalCases
    {
        get
        {
            // Without optimizations, the conditionals remain branches
            var data = new TheoryData<string, OptimizationLevel>();
            foreach (var opt in new[] { OptimizationLevel.O1, OptimizationLevel.O2 })
            {
                foreach (var kernel in typeof(UnaryPrecedenceKernels).GetMethods(
                    BindingFlags.Public | BindingFlags.Static))
                {
                    data.Add(kernel.Name, opt);
                }
            }
            return data;
        }
    }

    /// <summary>
    /// Uniform conditionals with a single use are emitted inline: as the
    /// operand of a unary operator, a cast to float or a multiply-add they are
    /// parenthesized, as the operator would otherwise apply to the condition
    /// alone, which C# rejects (CS0023) or, for a logical negation,
    /// silently evaluates.
    /// </summary>
    [Theory]
    [MemberData(nameof(UnaryOfConditionalCases))]
    public void UnaryOfConditional_IsParenthesized(
        string kernelName,
        OptimizationLevel opt)
    {
        var kernel = typeof(UnaryPrecedenceKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(BackendType.CPU);
        var source = helper.GenerateBackendCode(
            kernel,
            BackendType.CPU,
            new CompilationProperties(OptimizationLevel: opt)).SourceCode;

        Assert.DoesNotMatch(UnparenthesizedConditional, source);
        Assert.Matches(ParenthesizedConditional, source);
        // The operator of the kernel applies to the parenthesized conditional
        if (ExpectedConditionals.TryGetValue(kernelName, out var expected))
            Assert.Matches(expected, source);
    }

    /// <summary>
    /// A uniform operand of a per-lane select that is broadcast to all lanes.
    /// </summary>
    private static readonly Regex SelectOperand =
        new(@"CPUVectorIntrinsics\.Broadcast<\w+>\(_sel_\d+_[ctf], (?<operand>[^;]*)\);");

    /// <summary>
    /// A per-lane select and its four arguments.
    /// </summary>
    private static readonly Regex Select =
        new(@"CPUVectorIntrinsics\.Select<\w+>\((?<arguments>[^;]*)\);");

    private static readonly Regex Name = new(@"^[\w.]+$");

    private static readonly Regex Comments =
        new(@"//[^\n]*|/\*.*?\*/", RegexOptions.Singleline);

    /// <summary>
    /// A conditional as the condition of another conditional without
    /// parentheses, which reads as c ? a : (b ? x : y).
    /// </summary>
    private static readonly Regex UnparenthesizedCondition =
        new(@"\?[^;()?:]*:[^;()?:]*\?");

    /// <summary>
    /// The kernels whose per-lane selects have a conditional as their uniform
    /// condition or arm.
    /// </summary>
    public static TheoryData<string, OptimizationLevel> PredicateOperandCases
    {
        get
        {
            var data = new TheoryData<string, OptimizationLevel>();
            foreach (var opt in new[]
                { OptimizationLevel.O0, OptimizationLevel.O1, OptimizationLevel.O2 })
            {
                data.Add(
                    nameof(PredicateOperandKernels.UniformSelectConditionKernel),
                    opt);
                data.Add(nameof(PredicateOperandKernels.NotSelectConditionKernel), opt);
                data.Add(nameof(PredicateOperandKernels.BoolSelectKernel), opt);
                data.Add(nameof(PredicateOperandKernels.ViewSelectKernel), opt);
            }
            return data;
        }
    }

    /// <summary>
    /// Conditionals with a uniform condition and uniform arms are emitted by
    /// the shared expression emitter. A per-lane select passes its uniform
    /// operands, which may be inlined conditionals, as arguments of a call, and
    /// selects between names, so no operand of a select is read as part of an
    /// operator expression around it, and no conditional reads as the false
    /// arm of the conditional it is the condition of.
    /// </summary>
    [Theory]
    [MemberData(nameof(PredicateOperandCases))]
    public void PredicateOperands_AreCallArguments(
        string kernelName,
        OptimizationLevel opt)
    {
        var kernel = typeof(PredicateOperandKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(BackendType.CPU);
        // As in the execution tests, without the bounds checks of the views
        var props = new CompilationProperties(
            EnableAssertions: false,
            OptimizationLevel: opt);
        var source = AssertionRecorder.Run(
            () => helper.GenerateBackendCode(kernel, BackendType.CPU, props))
            .SourceCode;

        Assert.DoesNotMatch(
            UnparenthesizedCondition,
            Comments.Replace(source, string.Empty));
        foreach (Match select in Select.Matches(source))
        {
            var arguments = select.Groups["arguments"].Value.Split(", ");
            Assert.Equal(4, arguments.Length);
            Assert.All(arguments, argument => Assert.Matches(Name, argument));
        }

        // Without optimizations, most conditionals remain branches
        if (opt != OptimizationLevel.O0)
        {
            Assert.Matches(Select, source);
            Assert.Contains(
                SelectOperand.Matches(source),
                operand => operand.Groups["operand"].Value.Contains(" ? "));
        }
    }

    /// <summary>
    /// Math.Abs throws for the minimum value of signed integers on the host,
    /// while the GPU backends wrap around: Abs of uniform integers uses
    /// CPUMathIntrinsics.WrappingAbs, and per-lane Abs of Int8 values, which
    /// are stored as bytes, is evaluated on sbyte lanes, since the absolute
    /// value of bytes is the identity.
    /// </summary>
    [Fact]
    public void IntegerAbs_WrapsAndReadsInt8AsSigned()
    {
        var perLane = GenerateSource(
            nameof(UnaryIntOpKernels.AbsSignedResultKernel));
        Assert.Contains("CPUMathIntrinsics.WrappingAbs<sbyte>(", perLane);
        Assert.DoesNotContain("CPUMathIntrinsics.WrappingAbs<byte>(", perLane);
        Assert.DoesNotContain(
            "Math.Abs(",
            perLane.Replace("CPUMathIntrinsics.WrappingAbs", ""));

        var uniform = GenerateSource(nameof(UnaryIntOpKernels.AbsUniformKernel));
        Assert.Contains("CPUMathIntrinsics.WrappingAbs(", uniform);
        // Int8 uniforms are stored as bytes and read as sbyte
        Assert.Matches(
            @"unchecked\(\(byte\)\(?CPUMathIntrinsics\.WrappingAbs\(unchecked\(\(sbyte\)",
            uniform);
        Assert.DoesNotContain(
            "Math.Abs(",
            uniform.Replace("CPUMathIntrinsics.WrappingAbs", ""));
    }

    private static string GenerateSource(string kernelName)
    {
        var kernel = typeof(UnaryIntOpKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(BackendType.CPU);
        return helper.GenerateBackendCode(kernel, BackendType.CPU).SourceCode;
    }

    private static readonly Regex LineDirective = new(@"^#line (\d+) ""(.+)""$");

    /// <summary>
    /// Generates the CPU source of a kernel with or without debug symbols.
    /// </summary>
    private static string GenerateCpuSource(
        string kernelName,
        bool emitDebugSymbols,
        OptimizationLevel opt)
    {
        var kernel = typeof(BasicCallKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(BackendType.CPU);
        var props = new CompilationProperties(OptimizationLevel: opt);
        var module = opt.CreateTransformer().Apply(
            props, helper.TypeManager, helper.CompileToModule(kernel, props));
        return new CPUBackend(8, emitDebugSymbols)
            .GenerateCode(props, helper.TypeManager, module).SourceCode;
    }

    /// <summary>
    /// With debug symbols (<c>--debug-symbols Default</c>), every line of the
    /// statements of a value is mapped to the source line of the value by a
    /// #line directive in front of it; the generated code between values is
    /// hidden, and the code after a method is mapped to the generated file again.
    /// Without debug symbols, the source has no #line directives.
    /// </summary>
    [Theory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public void DebugSymbols_MapStatementsToSourceLines(OptimizationLevel opt)
    {
        const string KernelName = nameof(BasicCallKernels.NestedCallKernel);
        Assert.DoesNotContain(
            "#line",
            GenerateCpuSource(KernelName, emitDebugSymbols: false, opt));

        var lines = GenerateCpuSource(KernelName, emitDebugSymbols: true, opt)
            .Split('\n')
            .Select(line => line.Trim())
            .ToArray();
        var directives = lines
            .Select(line => LineDirective.Match(line))
            .Where(match => match.Success)
            .ToArray();
        Assert.NotEmpty(directives);

        // The statements of the kernel and of the helpers it calls are mapped
        var file = directives
            .Select(match => match.Groups[2].Value)
            .First(path => path.EndsWith(
                "BasicCallKernels.cs", StringComparison.Ordinal));
        var sourceLines = File.ReadAllLines(file);
        int GetSourceLine(string text) =>
            Array.FindIndex(sourceLines, line => line.Trim() == text) + 1;
        var mappedLines = directives
            .Where(match => match.Groups[2].Value == file)
            .Select(match => int.Parse(match.Groups[1].Value))
            .ToHashSet();
        Assert.Contains(
            GetSourceLine("static int Add(int a, int b) => a + b;"), mappedLines);
        Assert.Contains(
            GetSourceLine("static int Multiply(int a, int b) => a * b;"), mappedLines);
        Assert.Contains(
            GetSourceLine("data[index] = AddThenMultiply(a, b, c);"), mappedLines);

        // Each mapped line has a directive of its own, as a directive maps the
        // lines after it to consecutive source lines
        bool mapped = false;
        for (int i = 0; i < lines.Length; ++i)
        {
            if (LineDirective.IsMatch(lines[i]))
                mapped = true;
            else if (lines[i] is "#line hidden" or "#line default")
                mapped = false;
            else if (mapped && lines[i].Length > 0)
                Assert.Matches(LineDirective, lines[i - 1]);
        }
        Assert.Contains("#line hidden", lines);
        Assert.Contains("#line default", lines);
    }

    /// <summary>
    /// The kernel and launch of <see cref="DebugSymbols_CompileForSourcePaths"/>.
    /// </summary>
    private const string DebugSymbolsProgram =
        """
        using ILGPU;
        using ILGPU.Runtime;

        static class K
        {
            static int Add(int a, int b) => a + b;

            public static void Kern(Index1D i, ArrayView1D<int, Stride1D.Dense> d)
            {
                d[i] = Add(i, 1); // mapped
            }
        }

        static class Program
        {
            static void Main()
            {
                using var context = Context.Create(b => b.Default());
                using var accelerator = context.GetPreferredDevice(preferCPU: true)
                    .CreateAccelerator(context);
                var stream = accelerator.DefaultStream;
                using var buffer = stream.Allocate1D<int>(4);
                var view = buffer.View;
                stream.Launch((Index1D)4, index => K.Kern(index, view));
                stream.Synchronize();
            }
        }
        """;

    /// <summary>
    /// With debug symbols, the CPU kernels of a build compile for every path of
    /// their source file. #line directives name the path as it is, without
    /// escapes: paths with spaces and Windows separators are mapped, and paths
    /// with a quote or a line break, which a #line directive cannot name, are
    /// left unmapped instead of breaking the build of the generated code
    /// (CS1025).
    /// </summary>
    [Theory]
    [InlineData("K.cs", true)]
    [InlineData("/Users/me/ilgpu kernels/K.cs", true)]
    [InlineData(@"C:\Users\me\new folder\tab\K.cs", true)]
    [InlineData("/Users/me/we\"ird/K.cs", false)]
    [InlineData("/Users/me/line\nbreak/K.cs", false)]
    public async Task DebugSymbols_CompileForSourcePaths(string path, bool mapped)
    {
        var tree = CSharpSyntaxTree.ParseText(
            DebugSymbolsProgram,
            CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp13),
            path: path);
        var compilation = CSharpCompilation.Create(
            "DebugSymbolsTest",
            [tree],
            RoslynCompiler.GetDefaultReferences(),
            new CSharpCompilationOptions(OutputKind.ConsoleApplication)
                .WithAllowUnsafe(true)
                .WithNullableContextOptions(NullableContextOptions.Enable));
        var analysis = CompilationRewriter.Analyze(compilation);
        Assert.Empty(analysis.Diagnostics);
        var provider = await MainKernelProvider.CreateAsync(
            compilation,
            analysis,
            [new CPUBackend(vectorWidth: 8, emitDebugSymbols: true)],
            new KernelCompiler());
        var rewritten = new CompilationRewriter(provider).Rewrite(
            compilation,
            analysis);

        // The generated code compiles
        var errors = rewritten.Compilation.GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(diagnostic => diagnostic.ToString())
            .ToArray();
        Assert.Empty(errors);

        // The statement of the kernel is mapped to its line of the source file
        var generated = string.Join("\n", rewritten.GeneratedSources);
        Assert.Contains("#line default", generated, StringComparison.Ordinal);
        int line = Array.FindIndex(
            DebugSymbolsProgram.Split('\n'),
            l => l.TrimEnd().EndsWith("// mapped", StringComparison.Ordinal)) + 1;
        Assert.Equal(
            mapped,
            generated.Contains($"#line {line} \"{path}\"", StringComparison.Ordinal));
        if (!mapped)
            Assert.DoesNotContain(path, generated, StringComparison.Ordinal);
    }
}
