// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AlgorithmTemplateRulesTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.CodeGeneration;
using ILGPUC.Roslyn.Algorithms;
using ILGPUC.Tests.Framework;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Checks the rules of the ILGPU algorithm templates (T1-T9, T11 of the PR 2
/// specification) mechanically: over the embedded templates of every class with a
/// <c>[CompiledAtCallSite]</c> method, over the device code in
/// <c>Src/ILGPU/CodeGeneration/Algorithms</c>, and over the public surface of ILGPU.
/// Each rule also has negative rows with synthetic sources.
/// </summary>
public sealed class AlgorithmTemplateRulesTests
{
    #region Templates

    /// <summary>
    /// Returns the embedded templates that declare marked methods.
    /// </summary>
    private static List<AlgorithmTemplate> GetMarkedTemplates() =>
    [
        .. AlgorithmTemplateSources.All
            .Select(s => AlgorithmTemplateSources.Parse(s, RoslynCompiler.ParseOptions))
            .OfType<AlgorithmTemplate>()
            .Where(t => t.MarkedMethods.Count > 0),
    ];

    /// <summary>
    /// Every type of ILGPU with a marked method has an embedded template that declares
    /// the same marked methods, and nine templates are embedded.
    /// </summary>
    [Fact]
    public void MarkedMethods_HaveEmbeddedTemplates()
    {
        Assert.Equal(9, AlgorithmTemplateSources.All.Count);
        var templates = GetMarkedTemplates().ToDictionary(t => t.MetadataClassName);
        var markedTypes = typeof(ILGPU.Grid).Assembly.GetTypes()
            .Where(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Any(m =>
                    m.GetCustomAttribute<CompiledAtCallSiteAttribute>() is not null));
        foreach (var type in markedTypes)
        {
            Assert.True(
                templates.TryGetValue(type.FullName!, out var template),
                $"'{type.FullName}' has marked methods but no embedded template");
            var marked = type.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(m =>
                    m.GetCustomAttribute<CompiledAtCallSiteAttribute>() is not null)
                .Select(m => m.Name)
                .ToHashSet();
            Assert.Equal(marked.Order(), template.MarkedMethods.Order());
        }
        Assert.NotEmpty(templates);
    }

    /// <summary>
    /// The rules T1-T7 hold for every template with marked methods.
    /// </summary>
    [Fact]
    public void Templates_FollowTheRules()
    {
        foreach (var template in GetMarkedTemplates())
        {
            var violations = TemplateRules.Check(template.Source.Text);
            Assert.True(
                violations.Count == 0,
                $"{template.Source.FileName}: {string.Join("; ", violations)}");
        }
    }

    /// <summary>
    /// The templates of reached families compile in a consumer compilation without
    /// errors (the instantiator binds them there).
    /// </summary>
    [Fact]
    public void Templates_CompileInTheScratchCompilation()
    {
        var templates = GetMarkedTemplates();
        var compilation = CSharpCompilation.Create(
            "Scratch",
            templates.Select(t => t.Tree),
            RoslynCompiler.GetDefaultReferences(),
            RoslynCompiler.CreateOptions(OutputKind.DynamicallyLinkedLibrary));
        var errors = compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.ToString());
        Assert.Empty(errors);
    }

    public static TheoryData<string, string> Violations => new()
    {
        {
            "T1",
            """
            namespace ILGPU.Initialization;
            public static class A { }
            public static class B { }
            """
        },
        {
            "T2",
            """
            namespace ILGPU.Initialization;
            public static class A
            {
                [CompiledAtCallSite]
                public static void M<T>(this AcceleratorStream stream, ArrayView<T> view)
                    where T : unmanaged =>
                    stream.Launch(view.Extent, i => view[i] = default);
            }
            """
        },
        {
            "T2",
            """
            namespace ILGPU.Initialization;
            public static class A
            {
                [CompiledAtCallSite]
                public static void M<T>(this AcceleratorStream stream, ArrayView<T> view)
                    where T : unmanaged
                {
                    AlgorithmSupport.ThrowNotCompiled("A.Other");
                }
            }
            """
        },
        {
            "T3",
            """
            namespace ILGPU.Initialization;
            public static class A
            {
                [CompiledAtCallSite]
                public static void M<TOp>(this AcceleratorStream stream, TOp op)
                    where TOp : struct, System.IComparable<TOp>
                {
                    AlgorithmSupport.ThrowNotCompiled("A.M");
                    int x = op.CompareTo(op);
                }
            }
            """
        },
        {
            "T5",
            """
            namespace ILGPU.Initialization;
            public static class A
            {
                [CompiledAtCallSite]
                public static void M(this AcceleratorStream stream, params int[] values)
                {
                    AlgorithmSupport.ThrowNotCompiled("A.M");
                    static void Local<T>() { }
                }
            }
            """
        },
        {
            "T6",
            """
            namespace ILGPU.Initialization;
            public static class A
            {
                [CompiledAtCallSite]
                public static void M(this AcceleratorStream stream, ArrayView<int> view)
                {
                    AlgorithmSupport.ThrowNotCompiled("A.M");
                    stream.Launch(view.Extent, Kernel);
                }
                static void Kernel(LongIndex1D index) { }
            }
            """
        },
        {
            "T7",
            """
            namespace ILGPU.Initialization;
            public static class A
            {
                [CompiledAtCallSite]
                public static void M(this AcceleratorStream stream, ArrayView<int> view)
                {
                    AlgorithmSupport.ThrowNotCompiled("A.M");
                    var config = stream.ComputeKernelConfig(view.Length);
                    stream.Launch(new KernelConfig(1, 32), index => { });
                }
            }
            """
        },
        {
            "T7",
            """
            namespace ILGPU.Initialization;
            public static class A
            {
                public static void AddABuffer(this AllocationBuilder builder) =>
                    builder.Stream.Launch(1, index => { int x = 1; });

                [CompiledAtCallSite]
                public static void M(this AcceleratorStream stream)
                {
                    AlgorithmSupport.ThrowNotCompiled("A.M");
                }

                static void Unreached(AcceleratorStream stream)
                {
                    stream.Launch(1, index => { int x = 1; });
                }
            }
            """
        },
    };

    /// <summary>
    /// Each rule rejects a template that breaks it.
    /// </summary>
    [Theory]
    [MemberData(nameof(Violations))]
    public void Rules_RejectViolations(string rule, string source)
    {
        var violations = TemplateRules.Check(Prelude + source);
        Assert.Contains(
            violations,
            v => v.StartsWith(rule + ":", StringComparison.Ordinal));
    }

    /// <summary>
    /// The using directives of synthetic templates.
    /// </summary>
    private const string Prelude = """
        using ILGPU;
        using ILGPU.CodeGeneration;
        using ILGPU.CodeGeneration.Algorithms;
        using ILGPU.Runtime;

        """;

    #endregion

    #region Device code (T9)

    /// <summary>
    /// Returns the path of the device code of the algorithms in the repository.
    /// </summary>
    private static string GetDeviceCodeDirectory([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(path)!,
            "..", "..", "ILGPU", "CodeGeneration", "Algorithms"));

    /// <summary>
    /// The operations passed to group and warp collectives in the device code of the
    /// algorithms are the user's delegates, unwrapped, or library lambdas of one
    /// supported operation in non-generic methods.
    /// </summary>
    [Fact]
    public void DeviceCode_PassesOperationsUnwrapped()
    {
        var files = Directory.GetFiles(GetDeviceCodeDirectory(), "*.cs");
        Assert.Contains(files, f => Path.GetFileName(f) == "InitializationKernels.cs");
        foreach (var file in files)
        {
            var violations = DeviceCodeRules.Check(File.ReadAllText(file));
            Assert.True(
                violations.Count == 0,
                $"{Path.GetFileName(file)}: {string.Join("; ", violations)}");
        }
    }

    public static TheoryData<string, bool> DeviceCodeRows => new()
    {
        // The user's operation, unwrapped
        {
            "static T R<T>(T v, T i, Func<T, T, T> op) where T : unmanaged => " +
                "Group.Reduce(v, i, op);",
            true
        },
        // A library operation in a non-generic helper
        { "static uint Sum(uint v) => Group.Reduce(v, 0u, (a, b) => a + b);", true },
        {
            "static uint Max(uint v) => " +
                "Group.AllReduce(v, 0u, (a, b) => Math.Max(a, b));",
            true
        },
        // A wrapped user operation
        {
            "static T R<T>(T v, T i, Func<T, T, T> op) where T : unmanaged => " +
                "Group.Reduce(v, i, (a, b) => op(a, b));",
            false
        },
        // A library lambda in a generic method
        {
            "static uint S<T>(uint v) => Group.ExclusiveScan(v, 0u, (a, b) => a + b);",
            false
        },
        // A library lambda with an unsupported operation
        { "static uint D(uint v) => Group.Reduce(v, 0u, (a, b) => a - b);", false },
        // A local delegate variable
        {
            "static uint L(uint v) { Func<uint, uint, uint> f = (a, b) => a + b; " +
                "return Warp.Reduce(v, 0u, f); }",
            false
        },
    };

    [Theory]
    [MemberData(nameof(DeviceCodeRows))]
    public void DeviceCodeRule_ChecksOperations(string method, bool valid)
    {
        var source = $$"""
            using System;
            using ILGPU;
            namespace ILGPU.CodeGeneration.Algorithms;
            public static class K
            {
                {{method}}
            }
            """;
        Assert.Equal(valid, DeviceCodeRules.Check(source).Count == 0);
    }

    #endregion

    #region Public surface (T11)

    /// <summary>
    /// The public types of the namespaces of the algorithms at the base commit of
    /// PR 2. No new public type may be added there, so that no new name can make a
    /// user type ambiguous; new public types of the algorithms live in
    /// <c>ILGPU.CodeGeneration.Algorithms</c>.
    /// </summary>
    private static readonly string[] BaseAlgorithmTypes =
    [
        "ILGPU.Initialization.Initializer",
        "ILGPU.Initialization.Reorderer",
        "ILGPU.Initialization.Sequencer",
        "ILGPU.Initialization.Transformer",
        "ILGPU.Permutation.Permutor",
        "ILGPU.RadixSort.AscendingDouble",
        "ILGPU.RadixSort.AscendingFloat",
        "ILGPU.RadixSort.AscendingHalf",
        "ILGPU.RadixSort.AscendingInt16",
        "ILGPU.RadixSort.AscendingInt32",
        "ILGPU.RadixSort.AscendingInt64",
        "ILGPU.RadixSort.AscendingInt8",
        "ILGPU.RadixSort.AscendingUInt16",
        "ILGPU.RadixSort.AscendingUInt32",
        "ILGPU.RadixSort.AscendingUInt64",
        "ILGPU.RadixSort.AscendingUInt8",
        "ILGPU.RadixSort.DescendingDouble",
        "ILGPU.RadixSort.DescendingFloat",
        "ILGPU.RadixSort.DescendingHalf",
        "ILGPU.RadixSort.DescendingInt16",
        "ILGPU.RadixSort.DescendingInt32",
        "ILGPU.RadixSort.DescendingInt64",
        "ILGPU.RadixSort.DescendingInt8",
        "ILGPU.RadixSort.DescendingUInt16",
        "ILGPU.RadixSort.DescendingUInt32",
        "ILGPU.RadixSort.DescendingUInt64",
        "ILGPU.RadixSort.DescendingUInt8",
        "ILGPU.RadixSort.IRadixSortOperation`1",
        "ILGPU.RadixSort.IRadixSortSpecialization",
        "ILGPU.RadixSort.RadixSortSpecializations",
        "ILGPU.RadixSort.RadixSortSpecializations+Specialization4",
        "ILGPU.RadixSort.RadixSorter",
        "ILGPU.Random.IRandomProvider",
        "ILGPU.Random.IRandomProvider`1",
        "ILGPU.Random.RandomExtensions",
        "ILGPU.Random.RandomExtensions+RandomRangeProvider`2",
        "ILGPU.Random.XorShift128",
        "ILGPU.Random.XorShift128Plus",
        "ILGPU.Random.XorShift32",
        "ILGPU.Random.XorShift64Star",
        "ILGPU.ScanReduce.AtomicApplyAction`1",
        "ILGPU.ScanReduce.IScanPredicate",
        "ILGPU.ScanReduce.Reduction",
        "ILGPU.ScanReduce.ScanKind",
        "ILGPU.ScanReduce.ScanPredicates",
        "ILGPU.ScanReduce.ScanPredicates+ExclusiveScan",
        "ILGPU.ScanReduce.ScanPredicates+InclusiveScan",
        "ILGPU.ScanReduce.Scanner",
    ];

    /// <summary>
    /// The namespaces of the algorithms.
    /// </summary>
    private static readonly string[] AlgorithmNamespaces =
    [
        "ILGPU.Initialization",
        "ILGPU.ScanReduce",
        "ILGPU.RadixSort",
        "ILGPU.Permutation",
        "ILGPU.Random",
    ];

    [Fact]
    public void PublicSurface_IsPinned()
    {
        var types = typeof(ILGPU.Grid).Assembly.GetExportedTypes()
            .Where(t => AlgorithmNamespaces.Contains(t.Namespace))
            .Select(t => t.FullName!)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.True(
            BaseAlgorithmTypes.SequenceEqual(types),
            "The public types of the algorithm namespaces changed:\n" +
                string.Join("\n", types.Select(t => $"        \"{t}\",")));
    }

    [Fact]
    public void AlgorithmTypes_AreHidden()
    {
        var types = typeof(ILGPU.Grid).Assembly.GetExportedTypes()
            .Where(t => t.Namespace == "ILGPU.CodeGeneration.Algorithms")
            .ToList();
        Assert.Contains(types, t => t.Name == "AlgorithmSupport");
        Assert.Contains(types, t => t.Name == "InitializationKernels");
        foreach (var type in types)
        {
            Assert.Equal(
                EditorBrowsableState.Never,
                type.GetCustomAttribute<EditorBrowsableAttribute>()?.State);
        }
    }

    #endregion
}

/// <summary>
/// The mechanical checks of the template rules T1-T7 over the source of one
/// template file.
/// </summary>
static class TemplateRules
{
    /// <summary>
    /// Identifiers that host code of a template must not name (rule T7).
    /// </summary>
    private static readonly HashSet<string> ForbiddenIdentifiers =
    [
        "OptimalKernelSize",
        "ComputeKernelConfig",
        "ComputeGridStrideKernelConfig",
        "NumWarpsPerOptimalGroupSize",
        "MaxNumThreadsPerGroup",
        "WithGroupSize",
        "WithAutoGroupSize",
        "RuntimeErrorMessages",
    ];

    /// <summary>
    /// Returns the violations of the given template source, each prefixed with its
    /// rule.
    /// </summary>
    public static List<string> Check(string source)
    {
        var violations = new List<string>();
        var tree = CSharpSyntaxTree.ParseText(source, RoslynCompiler.ParseOptions);
        var compilation = CSharpCompilation.Create(
            "Template",
            [tree],
            RoslynCompiler.GetDefaultReferences(),
            RoslynCompiler.CreateOptions(OutputKind.DynamicallyLinkedLibrary));
        var model = compilation.GetSemanticModel(tree);
        var root = (CompilationUnitSyntax)tree.GetRoot();

        // T1: one public static class in namespace ILGPU.<Family>, no other types
        var types = root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().ToList();
        var ns = root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>()
            .FirstOrDefault();
        if (types.Count != 1 || types[0] is not ClassDeclarationSyntax cls ||
            !cls.Modifiers.Any(SyntaxKind.PublicKeyword) ||
            !cls.Modifiers.Any(SyntaxKind.StaticKeyword) ||
            ns is null ||
            !ns.Name.ToString().StartsWith("ILGPU.", StringComparison.Ordinal) ||
            ns.Name.ToString().Count(c => c == '.') != 1 ||
            root.DescendantNodes().OfType<DelegateDeclarationSyntax>().Any())
        {
            violations.Add("T1: the file must declare one public static class in " +
                "a namespace ILGPU.<Family> and no other types");
            return violations;
        }

        var methods = cls.Members.OfType<MethodDeclarationSyntax>().ToList();
        var marked = methods.Where(AlgorithmTemplateSources.IsMarked).ToList();

        // T2: block bodies starting with the not-compiled check; launches are
        // statements in block bodies
        foreach (var method in marked)
        {
            var expected = "AlgorithmSupport.ThrowNotCompiled(" +
                $"\"{cls.Identifier.ValueText}." +
                $"{method.Identifier.ValueText}\");";
            if (method.Body?.Statements.FirstOrDefault()?.ToString() != expected)
            {
                violations.Add($"T2: '{method.Identifier.ValueText}' must start with " +
                    $"{expected}");
            }
        }
        var launches = root.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(i => model.GetSymbolInfo(i).Symbol is IMethodSymbol
            {
                Name: "Launch",
                ContainingType.Name: "AcceleratorStream",
            })
            .ToList();
        foreach (var launch in launches)
        {
            if (launch.Parent is not ExpressionStatementSyntax { Parent: BlockSyntax })
                violations.Add(
                    $"T2: the launch '{launch}' must be a statement of a block");
        }

        // T3: no member access, operator or conversion on values of a type parameter
        foreach (var access in root.DescendantNodes()
            .OfType<MemberAccessExpressionSyntax>())
        {
            if (model.GetTypeInfo(access.Expression).Type is ITypeParameterSymbol ||
                model.GetSymbolInfo(access.Expression).Symbol is ITypeParameterSymbol)
            {
                violations.Add($"T3: member access on a type parameter: '{access}'");
            }
        }
        foreach (var binary in root.DescendantNodes().OfType<BinaryExpressionSyntax>())
        {
            if (model.GetTypeInfo(binary.Left).Type is ITypeParameterSymbol ||
                model.GetTypeInfo(binary.Right).Type is ITypeParameterSymbol)
            {
                violations.Add($"T3: operator on a type parameter: '{binary}'");
            }
        }
        foreach (var pattern in root.DescendantNodes()
            .OfType<IsPatternExpressionSyntax>())
        {
            if (model.GetTypeInfo(pattern.Expression).Type is ITypeParameterSymbol)
                violations.Add($"T3: pattern on a type parameter: '{pattern}'");
        }

        // T5: forbidden constructs
        foreach (var local in root.DescendantNodes()
            .OfType<LocalFunctionStatementSyntax>())
        {
            if (local.TypeParameterList is not null)
                violations.Add($"T5: generic local function '{local.Identifier}'");
        }
        foreach (var parameter in root.DescendantNodes().OfType<ParameterSyntax>())
        {
            if (parameter.Modifiers.Any(SyntaxKind.ParamsKeyword))
                violations.Add($"T5: params parameter '{parameter.Identifier}'");
        }
        if (root.DescendantTokens().Any(t => t.IsKind(SyntaxKind.UnsafeKeyword)) ||
            root.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Any(i => i.IsVar == false && i.Identifier.ValueText == "dynamic" &&
                    model.GetTypeInfo(i).Type?.TypeKind == TypeKind.Dynamic))
        {
            violations.Add("T5: unsafe code or dynamic");
        }

        // T6: every kernel is an inline lambda
        foreach (var launch in launches)
        {
            var arguments = launch.ArgumentList.Arguments;
            if (arguments.Count < 2 ||
                arguments[1].Expression is not LambdaExpressionSyntax)
            {
                violations.Add($"T6: the kernel of '{launch}' is not an inline lambda");
                continue;
            }

            // T7: no empty kernel lambda
            var lambda = (LambdaExpressionSyntax)arguments[1].Expression;
            if (lambda.Block is { Statements.Count: 0 })
                violations.Add($"T7: the kernel of '{launch}' is empty");
        }

        // T7: no group size in host code, no explicit configurations
        foreach (var identifier in root.DescendantNodes().OfType<SimpleNameSyntax>())
        {
            if (ForbiddenIdentifiers.Contains(identifier.Identifier.ValueText))
                violations.Add($"T7: names '{identifier.Identifier.ValueText}'");
        }
        foreach (var creation in root.DescendantNodes()
            .OfType<BaseObjectCreationExpressionSyntax>())
        {
            if (model.GetTypeInfo(creation).Type?.Name == "KernelConfig")
                violations.Add($"T7: creates a KernelConfig: '{creation}'");
        }

        // T7: planners contain no launch and call no marked method
        foreach (var planner in methods.Where(m => m.Identifier.ValueText.StartsWith(
            "Add", StringComparison.Ordinal) &&
            m.Identifier.ValueText.EndsWith("Buffer", StringComparison.Ordinal)))
        {
            foreach (var call in planner.DescendantNodes()
                .OfType<InvocationExpressionSyntax>())
            {
                if (model.GetSymbolInfo(call).Symbol is IMethodSymbol target &&
                    (target.Name == "Launch" ||
                        AlgorithmMonomorphizer.IsMarked(
                            AlgorithmMonomorphizer.GetFullMethod(target)
                                .OriginalDefinition)))
                {
                    violations.Add($"T7: planner '{planner.Identifier}' calls '{call}'");
                }
            }
        }

        // T7: every launch is reachable from a marked method
        var reachable = new HashSet<MethodDeclarationSyntax>(marked);
        var worklist = new Queue<MethodDeclarationSyntax>(marked);
        while (worklist.Count > 0)
        {
            var current = worklist.Dequeue();
            foreach (var call in current.DescendantNodes()
                .OfType<InvocationExpressionSyntax>())
            {
                if (model.GetSymbolInfo(call).Symbol is not IMethodSymbol target)
                    continue;
                var definition = AlgorithmMonomorphizer.GetFullMethod(target)
                    .OriginalDefinition;
                foreach (var reference in definition.DeclaringSyntaxReferences)
                {
                    if (reference.GetSyntax() is MethodDeclarationSyntax callee &&
                        callee.SyntaxTree == tree &&
                        reachable.Add(callee))
                    {
                        worklist.Enqueue(callee);
                    }
                }
            }
        }
        foreach (var launch in launches)
        {
            var method = launch.FirstAncestorOrSelf<MethodDeclarationSyntax>();
            if (method is null || !reachable.Contains(method))
                violations.Add($"T7: the launch '{launch}' is not reachable");
        }
        return violations;
    }
}

/// <summary>
/// The mechanical check of rule T9 over the device code of the algorithms.
/// </summary>
static class DeviceCodeRules
{
    /// <summary>
    /// The collectives whose operation the rule checks.
    /// </summary>
    private static readonly HashSet<string> Collectives =
    [
        "Reduce",
        "AllReduce",
        "InclusiveScan",
        "ExclusiveScan",
    ];

    /// <summary>
    /// Returns the violations of rule T9 in the given device code.
    /// </summary>
    public static List<string> Check(string source)
    {
        var violations = new List<string>();
        var root = CSharpSyntaxTree.ParseText(source, RoslynCompiler.ParseOptions)
            .GetRoot();
        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (call.Expression is not MemberAccessExpressionSyntax
                {
                    Expression: IdentifierNameSyntax
                    {
                        Identifier.ValueText: "Group" or "Warp",
                    },
                    Name.Identifier.ValueText: var name,
                } ||
                !Collectives.Contains(name) ||
                call.ArgumentList.Arguments.Count < 3)
            {
                continue;
            }
            var method = call.FirstAncestorOrSelf<MethodDeclarationSyntax>();
            var operation = call.ArgumentList.Arguments[2].Expression;
            switch (operation)
            {
                case IdentifierNameSyntax identifier
                    when method?.ParameterList.Parameters.Any(p =>
                        p.Identifier.ValueText ==
                            identifier.Identifier.ValueText) == true:
                    break;
                case ParenthesizedLambdaExpressionSyntax
                {
                    ParameterList.Parameters.Count: 2,
                    ExpressionBody: { } body,
                } lambda when method?.TypeParameterList is null &&
                    IsSupported(lambda, body):
                    break;
                default:
                    violations.Add($"T9: '{call}' must pass a delegate parameter or a " +
                        "lambda of one supported operation in a non-generic method");
                    break;
            }
        }
        return violations;
    }

    /// <summary>
    /// Returns true if the body of the given lambda is one supported operation of its
    /// two parameters.
    /// </summary>
    private static bool IsSupported(
        ParenthesizedLambdaExpressionSyntax lambda,
        ExpressionSyntax body)
    {
        var parameters = lambda.ParameterList.Parameters
            .Select(p => p.Identifier.ValueText)
            .ToHashSet();
        bool IsParameter(ExpressionSyntax e) =>
            e is IdentifierNameSyntax i && parameters.Contains(i.Identifier.ValueText);
        return body switch
        {
            BinaryExpressionSyntax binary when binary.Kind() is
                SyntaxKind.AddExpression or SyntaxKind.MultiplyExpression or
                SyntaxKind.BitwiseAndExpression or SyntaxKind.BitwiseOrExpression or
                SyntaxKind.ExclusiveOrExpression =>
                IsParameter(binary.Left) && IsParameter(binary.Right),
            InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax
                {
                    Expression: IdentifierNameSyntax
                    {
                        Identifier.ValueText: "Math" or "XMath",
                    },
                    Name.Identifier.ValueText: "Min" or "Max",
                },
                ArgumentList.Arguments: { Count: 2 } arguments,
            } => IsParameter(arguments[0].Expression) &&
                IsParameter(arguments[1].Expression),
            _ => false,
        };
    }
}
