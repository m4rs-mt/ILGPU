// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AlgorithmInstantiator.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Roslyn.Analysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace ILGPUC.Roslyn.Algorithms;

/// <summary>
/// Phase 0 of the build: compiles every direct user call of an ILGPU algorithm (a
/// method of ILGPU marked with <c>[CompiledAtCallSite]</c>) as the call site of the
/// algorithm's kernels. For each call k it generates closed, non-generic copies of the
/// template methods the call reaches into a tree of its own and redirects the call to
/// its copy. From then on the pipeline compiles the copies like user code: every
/// launch in a copy is an inline kernel of call k, completed with the code the call
/// supplies.
/// </summary>
static class AlgorithmInstantiator
{
    /// <summary>
    /// A user call found in the consumer's sources.
    /// </summary>
    private sealed record UserCall(
        InvocationExpressionSyntax Invocation,
        IMethodSymbol Method,
        string DisplayName);

    /// <summary>
    /// Instantiates the algorithm calls of the given compilation.
    /// </summary>
    /// <param name="compilation">The consumer compilation.</param>
    /// <param name="assemblyName">The name of the assembly being built.</param>
    /// <param name="parseOptions">The parse options of the consumer.</param>
    /// <param name="generatedTrees">
    /// The trees produced by source generators, whose calls are not rewritten.
    /// </param>
    /// <param name="ct">The cancellation token.</param>
    /// <param name="generatedDirectory">
    /// The directory of the generated sources, the directory of the algorithm trees.
    /// </param>
    /// <returns>The instantiation.</returns>
    internal static AlgorithmInstantiation Instantiate(
        CSharpCompilation compilation,
        string assemblyName,
        CSharpParseOptions parseOptions,
        IReadOnlySet<SyntaxTree>? generatedTrees,
        CancellationToken ct,
        string? generatedDirectory = null)
    {
        var marker = compilation.GetTypeByMetadataName(
            AlgorithmMonomorphizer.MarkerAttributeName);
        if (marker is null)
            return AlgorithmInstantiation.Unchanged(compilation);
        var names = GetMarkedMethodNames(marker.ContainingAssembly);
        if (names.Count == 0)
            return AlgorithmInstantiation.Unchanged(compilation);

        // Step 1: discover the user calls
        var diagnostics = new List<BuildDiagnostic>();
        var calls = Discover(compilation, names, generatedTrees, diagnostics, ct);
        if (calls.Count == 0)
            return AlgorithmInstantiation.Unchanged(compilation, diagnostics);

        var tag = GetTag(assemblyName);
        var effectiveVersion =
            parseOptions.LanguageVersion.MapSpecifiedToEffectiveVersion();
        if (effectiveVersion < LanguageVersion.CSharp11)
        {
            foreach (var call in calls)
            {
                diagnostics.Add(BuildDiagnostic.Error(
                    BuildDiagnosticCodes.AlgorithmNotCompilable,
                    call.Invocation.GetLocation(),
                    $"ILGPU algorithm '{call.DisplayName}' cannot be compiled for " +
                    $"this call: it requires C# 11 or later (LangVersion is " +
                    $"{effectiveVersion.ToDisplayString()})"));
            }
            return AlgorithmInstantiation.Unchanged(compilation, diagnostics);
        }

        // The templates are sources of ILGPUC's own ILGPU
        if (CheckVersion(
            marker.ContainingAssembly.Identity.Version,
            AlgorithmTemplateSources.Version) is { } versionWarning)
        {
            diagnostics.Add(versionWarning);
        }

        // Steps 2 and 3: bind the reached templates and monomorphize every call
        var sources = AlgorithmTemplateSources.All;
        var sourcesByClass = GetSourcesByClass(sources, parseOptions);
        var loaded = new Dictionary<AlgorithmTemplateSource, AlgorithmTemplate>();
        foreach (var call in calls)
        {
            var className = call.Method.OriginalDefinition.ContainingType
                .ToDisplayString();
            if (sourcesByClass.TryGetValue(className, out var source) &&
                !loaded.ContainsKey(source))
            {
                loaded[source] = AlgorithmTemplateSources.Parse(source, parseOptions)!;
            }
        }

        List<AlgorithmMonomorphizer> monomorphizers;
        CSharpCompilation scratch;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            scratch = compilation.AddSyntaxTrees(loaded.Values.Select(t => t.Tree));
            var templatesByTree = loaded.Values.ToDictionary(t => t.Tree);
            monomorphizers = [];
            var missing = new HashSet<AlgorithmTemplateSource>();
            for (int k = 0; k < calls.Count; ++k)
            {
                var monomorphizer = new AlgorithmMonomorphizer(
                    scratch,
                    templatesByTree,
                    sourcesByClass,
                    $"ILGPUC_{tag}_Call{k}");
                monomorphizer.Seed(calls[k].Method);
                if (monomorphizer.MissingTemplates.Count == 0)
                    monomorphizer.Run();
                missing.UnionWith(monomorphizer.MissingTemplates);
                monomorphizers.Add(monomorphizer);
            }
            if (missing.Count == 0)
                break;
            foreach (var source in missing)
                loaded[source] = AlgorithmTemplateSources.Parse(source, parseOptions)!;
        }

        // Only the diagnostics of reached templates count
        var templateErrors = loaded.Values
            .SelectMany(t => scratch.GetSemanticModel(t.Tree).GetDiagnostics(
                cancellationToken: ct))
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.ToString())
            .ToList();

        // Step 4: emit one tree per call
        var algorithmDirectory = Path.Combine(
            generatedDirectory ?? "generated",
            "Algorithms");
        var algorithmCalls = new List<AlgorithmCall>(calls.Count);
        var algorithmTrees = new List<SyntaxTree>(calls.Count);
        var copyDisplayNames = new Dictionary<string, string>(StringComparer.Ordinal);
        bool hasInternalErrors = false;
        for (int k = 0; k < calls.Count; ++k)
        {
            var call = calls[k];
            var monomorphizer = monomorphizers[k];
            var location = call.Invocation.GetLocation();
            var errors = monomorphizer.Errors.Concat(templateErrors).ToList();
            if (errors.Count > 0)
            {
                hasInternalErrors = true;
                diagnostics.Add(BuildDiagnostic.Error(
                    BuildDiagnosticCodes.AlgorithmNotCompilable,
                    location,
                    $"ILGPU algorithm '{call.DisplayName}' cannot be compiled for " +
                    $"this call: internal error in ILGPU algorithm template: " +
                    string.Join("; ", errors)));
                continue;
            }

            var span = location.GetLineSpan();
            var header = new[]
            {
                $"ILGPU algorithm call {k}: {call.DisplayName} at " +
                    $"{Path.GetFileName(span.Path)}({span.StartLinePosition.Line + 1}," +
                    $"{span.StartLinePosition.Character + 1})",
            };
            var path = Path.Combine(
                algorithmDirectory,
                $"ILGPUAlgorithm_{tag}_Call{k}.g.cs");
            var tree = CSharpSyntaxTree.ParseText(
                SourceText.From(monomorphizer.GetSourceText(header), Encoding.UTF8),
                parseOptions,
                path,
                ct);
            algorithmTrees.Add(tree);
            foreach (var item in monomorphizer.Items)
            {
                var copyName = $"ILGPU.{item.Family}.{monomorphizer.CallNamespace}." +
                    $"{item.ClassName}.{item.CopyName}";
                var publicName =
                    $"{item.Template.ContainingNamespace.ContainingNamespace}." +
                    $"{item.ClassName}.{item.Template.Name}";
                if (item == monomorphizer.Items.First())
                {
                    // The quoted name of the copy that the call invokes becomes the
                    // quoted public name with the location of the call
                    var callSpan = location.GetMappedLineSpan();
                    copyDisplayNames[copyName + "'"] =
                        $"{call.DisplayName}' (call at " +
                        $"{Path.GetFileName(callSpan.Path)}(" +
                        $"{callSpan.StartLinePosition.Line + 1}," +
                        $"{callSpan.StartLinePosition.Character + 1}))";
                    publicName = call.DisplayName;
                }
                copyDisplayNames[copyName] = publicName;
            }
        }
        if (hasInternalErrors)
            return AlgorithmInstantiation.Unchanged(compilation, diagnostics);

        // Step 5: redirect the calls
        var locationMap = new AlgorithmLocationMap();
        var redirectedTrees = new HashSet<SyntaxTree>();
        var result = compilation;
        var redirectedCalls =
            new Dictionary<UserCall, (SyntaxTree Tree, TextSpan Span)>();
        foreach (var group in calls.Select((c, k) => (Call: c, K: k))
            .GroupBy(c => c.Call.Invocation.SyntaxTree))
        {
            var original = group.Key;
            var changes = group
                .Select(c => AlgorithmCallRedirector.GetChange(
                    c.Call.Invocation,
                    c.Call.Method,
                    monomorphizers[c.K].Items.First().Reference))
                .OrderBy(c => c.Span.Start)
                .ToList();
            var text = original.GetText(ct).WithChanges(changes);
            var redirected = original.WithChangedText(text);
            result = result.ReplaceSyntaxTree(original, redirected);
            redirectedTrees.Add(redirected);
            locationMap.Add(
                redirected,
                original,
                changes.Select(c => new AlgorithmTextChange(c.Span, c.NewText!.Length)));

            // The redirected invocation starts where the original call started
            int delta = 0;
            foreach (var (call, change) in group
                .OrderBy(c => c.Call.Invocation.SpanStart)
                .Zip(changes))
            {
                int start = change.Span.Start + delta;
                int end = call.Call.Invocation.Span.End + delta +
                    change.NewText!.Length - change.Span.Length;
                redirectedCalls[call.Call] =
                    (redirected, TextSpan.FromBounds(start, end));
                delta += change.NewText.Length - change.Span.Length;
            }
        }
        result = result.AddSyntaxTrees(algorithmTrees);

        for (int k = 0; k < calls.Count; ++k)
        {
            var (tree, span) = redirectedCalls[calls[k]];
            var invocation = tree.GetRoot(ct)
                .FindNode(span, getInnermostNodeForTie: false)
                .DescendantNodesAndSelf()
                .OfType<InvocationExpressionSyntax>()
                .First();
            algorithmCalls.Add(new AlgorithmCall(
                k,
                calls[k].Invocation.GetLocation(),
                GetDocId(calls[k].Method),
                calls[k].DisplayName,
                algorithmTrees[k],
                invocation));
        }

        var instantiation = new AlgorithmInstantiation(
            result,
            redirectedTrees,
            algorithmTrees.ToHashSet(),
            algorithmCalls,
            copyDisplayNames,
            diagnostics,
            locationMap);

        // Step 6: verify the copies and the redirected calls
        Verify(instantiation, monomorphizers, diagnostics, ct);
        return instantiation;
    }

    /// <summary>
    /// Returns the warning for a project that references another version of ILGPU
    /// than the one whose algorithm sources ILGPUC compiles, or null.
    /// </summary>
    /// <param name="referenced">The version of the referenced ILGPU.</param>
    /// <param name="own">The version of ILGPUC's own ILGPU.</param>
    internal static BuildDiagnostic? CheckVersion(Version? referenced, Version? own) =>
        own is null || referenced == own
            ? null
            : BuildDiagnostic.Warning(
                BuildDiagnosticCodes.AlgorithmSourceVersion,
                null,
                $"ILGPUC {own} compiles ILGPU algorithms from the sources of ILGPU " +
                $"{own}, but the project references ILGPU {referenced}. Use matching " +
                $"ILGPU and ILGPUC packages.");

    #region Discovery

    /// <summary>
    /// Returns the names of all methods of ILGPU marked with
    /// <c>[CompiledAtCallSite]</c>.
    /// </summary>
    private static HashSet<string> GetMarkedMethodNames(IAssemblySymbol assembly)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<INamespaceOrTypeSymbol>();
        pending.Push(assembly.GlobalNamespace);
        while (pending.Count > 0)
        {
            foreach (var member in pending.Pop().GetMembers())
            {
                switch (member)
                {
                    case INamespaceSymbol ns:
                        pending.Push(ns);
                        break;
                    case INamedTypeSymbol { IsStatic: true } type:
                        foreach (var method in type.GetMembers()
                            .OfType<IMethodSymbol>()
                            .Where(AlgorithmMonomorphizer.IsMarked))
                        {
                            names.Add(method.Name);
                        }
                        break;
                }
            }
        }
        return names;
    }

    /// <summary>
    /// Returns the documentation id of the definition of an algorithm method.
    /// </summary>
    private static string GetDocId(IMethodSymbol method) =>
        AlgorithmMonomorphizer.GetFullMethod(method).OriginalDefinition
            .GetDocumentationCommentId() ?? method.Name;

    /// <summary>
    /// Returns true if the given symbol is a marked algorithm method.
    /// </summary>
    private static bool IsMarked(ISymbol? symbol) =>
        symbol is IMethodSymbol method &&
        AlgorithmMonomorphizer.IsMarked(
            AlgorithmMonomorphizer.GetFullMethod(method).OriginalDefinition);

    /// <summary>
    /// Finds the direct user calls of marked methods, in the order of the trees
    /// (by their path) and their positions, and reports every other use.
    /// </summary>
    private static List<UserCall> Discover(
        CSharpCompilation compilation,
        HashSet<string> names,
        IReadOnlySet<SyntaxTree>? generatedTrees,
        List<BuildDiagnostic> diagnostics,
        CancellationToken ct)
    {
        var calls = new List<UserCall>();
        foreach (var tree in compilation.SyntaxTrees
            .OrderBy(t => t.FilePath, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var root = tree.GetRoot(ct);
            SemanticModel? model = null;
            foreach (var name in root.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (!names.Contains(name.Identifier.ValueText))
                    continue;
                model ??= compilation.GetSemanticModel(tree);
                var call = Classify(model, name, generatedTrees, diagnostics, ct);
                if (call is not null)
                    calls.Add(call);
            }
        }
        return calls;
    }

    /// <summary>
    /// Classifies a reference to a method named like a marked method: returns the
    /// user call if it is a redirectable direct call, and reports every other use of
    /// a marked method.
    /// </summary>
    private static UserCall? Classify(
        SemanticModel model,
        SimpleNameSyntax name,
        IReadOnlySet<SyntaxTree>? generatedTrees,
        List<BuildDiagnostic> diagnostics,
        CancellationToken ct)
    {
        var info = model.GetSymbolInfo(name, ct);
        if (info.Symbol is null)
        {
            // Late-bound calls with dynamic arguments
            if (info.CandidateReason == CandidateReason.LateBound &&
                info.CandidateSymbols.Any(IsMarked))
            {
                var method = (IMethodSymbol)info.CandidateSymbols.First(IsMarked);
                ReportNotRewritable(
                    diagnostics,
                    name,
                    GetPublicName(method, closed: false),
                    "a late-bound call with dynamic arguments");
            }
            return null;
        }
        if (!IsMarked(info.Symbol))
            return null;
        var symbol = (IMethodSymbol)info.Symbol;
        var display = GetPublicName(symbol, closed: true);

        // A direct call names the method as the invoked expression
        ExpressionSyntax expression = name.Parent switch
        {
            MemberAccessExpressionSyntax access when access.Name == name => access,
            MemberBindingExpressionSyntax binding when binding.Name == name => binding,
            _ => name,
        };
        if (expression is MemberBindingExpressionSyntax)
        {
            ReportNotRewritable(diagnostics, name, display, "a conditional access");
            return null;
        }
        if (expression.Parent is not InvocationExpressionSyntax invocation ||
            invocation.Expression != expression)
        {
            var use = expression.Parent is ArgumentSyntax
            {
                Parent: ArgumentListSyntax
                {
                    Parent: BaseObjectCreationExpressionSyntax creation,
                },
            } && model.GetTypeInfo(creation, ct).Type is { TypeKind: TypeKind.Delegate }
                ? "a delegate creation"
                : "a method group";
            ReportNotRewritable(diagnostics, name, display, use);
            return null;
        }

        // Calls in lambdas converted to expression trees are no calls at run time
        foreach (var lambda in invocation.Ancestors().OfType<LambdaExpressionSyntax>())
        {
            if (model.GetTypeInfo(lambda, ct).ConvertedType is INamedTypeSymbol type &&
                type.ToDisplayString().StartsWith(
                    "System.Linq.Expressions.Expression<",
                    StringComparison.Ordinal))
            {
                ReportNotRewritable(diagnostics, name, display, "an expression tree");
                return null;
            }
        }

        // Late-bound arguments: calls with dynamic arguments that C# binds at run
        // time, or at compile time with dynamic conversions of their arguments
        if (model.GetSymbolInfo(invocation, ct).CandidateReason ==
            CandidateReason.LateBound ||
            invocation.ArgumentList.Arguments.Any(argument =>
                model.GetTypeInfo(argument.Expression, ct).Type is
                    { TypeKind: TypeKind.Dynamic }))
        {
            ReportNotRewritable(
                diagnostics,
                name,
                display,
                "a late-bound call with dynamic arguments");
            return null;
        }

        var full = AlgorithmMonomorphizer.GetFullMethod(symbol);
        if (generatedTrees?.Contains(invocation.SyntaxTree) == true)
        {
            diagnostics.Add(BuildDiagnostic.Warning(
                BuildDiagnosticCodes.AlgorithmCallInGeneratedCode,
                invocation.GetLocation(),
                $"ILGPU algorithm '{display}' is called in source-generated code, " +
                $"which ILGPUC does not rewrite; this call throws " +
                $"KernelNotCompiledException at run time. Call the algorithm from " +
                $"hand-written code."));
            return null;
        }
        var open = full.TypeArguments
            .Where(AlgorithmMonomorphizer.ContainsTypeParameter)
            .ToList();
        if (open.Count > 0)
        {
            diagnostics.Add(BuildDiagnostic.Error(
                BuildDiagnosticCodes.OpenAlgorithmCall,
                invocation.GetLocation(),
                $"Call of ILGPU algorithm '{display}' has open type arguments " +
                $"({string.Join(", ", open.Select(t => t.ToDisplayString()))}). " +
                $"ILGPUC compiles each call of an ILGPU algorithm as the call site of " +
                $"its kernels, for the concrete type arguments of the call; call it " +
                $"from non-generic code."));
            return null;
        }
        if (full.TypeArguments.SelectMany(GetComponents)
            .FirstOrDefault(IsInaccessible) is { } inaccessible)
        {
            diagnostics.Add(BuildDiagnostic.Error(
                BuildDiagnosticCodes.InaccessibleKernelType,
                invocation.GetLocation(),
                $"ILGPU algorithm '{display}' is called with the type " +
                $"'{inaccessible.ToDisplayString()}', which the code that ILGPUC " +
                $"generates for the call cannot access. Make the type internal or " +
                $"public."));
            return null;
        }
        return new UserCall(invocation, symbol, display);
    }

    /// <summary>
    /// Reports a use of an algorithm that is not a direct call.
    /// </summary>
    private static void ReportNotRewritable(
        List<BuildDiagnostic> diagnostics,
        SyntaxNode node,
        string display,
        string use) =>
        diagnostics.Add(BuildDiagnostic.Error(
            BuildDiagnosticCodes.AlgorithmCallNotRewritable,
            node.GetLocation(),
            $"ILGPU algorithm '{display}' is used as {use}. ILGPUC compiles only " +
            $"direct calls of ILGPU algorithms, which are the call sites of their " +
            $"kernels; call the algorithm directly."));

    /// <summary>
    /// Returns the public name of an algorithm method, such as
    /// <c>ILGPU.Initialization.Transformer.Transform&lt;int, float&gt;</c>.
    /// </summary>
    private static string GetPublicName(IMethodSymbol method, bool closed)
    {
        var full = AlgorithmMonomorphizer.GetFullMethod(method);
        var definition = full.OriginalDefinition;
        var name = $"{definition.ContainingType.ToDisplayString()}.{definition.Name}";
        var arguments = closed ? full.TypeArguments : definition.TypeArguments;
        return arguments.Length == 0
            ? name
            : $"{name}<{string.Join(", ", arguments.Select(a => a.ToDisplayString()))}>";
    }

    /// <summary>
    /// Returns the type and all types it is composed of.
    /// </summary>
    private static IEnumerable<ITypeSymbol> GetComponents(ITypeSymbol type)
    {
        yield return type;
        var nested = type switch
        {
            IArrayTypeSymbol array => [array.ElementType],
            IPointerTypeSymbol pointer => [pointer.PointedAtType],
            INamedTypeSymbol named => named.TypeArguments.AsEnumerable(),
            _ => [],
        };
        foreach (var component in nested.SelectMany(GetComponents))
            yield return component;
    }

    /// <summary>
    /// Returns true if an internal top-level class in another file cannot access
    /// the given type.
    /// </summary>
    private static bool IsInaccessible(ITypeSymbol type)
    {
        for (ISymbol? symbol = type; symbol is INamedTypeSymbol named;
            symbol = named.ContainingType)
        {
            if (named.IsFileLocal ||
                named.DeclaredAccessibility is Accessibility.Private or
                    Accessibility.Protected or Accessibility.ProtectedAndInternal)
            {
                return true;
            }
        }
        return false;
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Returns the tag of the given assembly name, which makes the names of the
    /// generated namespaces, files and kernels unique per assembly: the name with
    /// every character other than letters and digits replaced by an underscore,
    /// followed by the first 8 hex digits of its SHA-256 hash.
    /// </summary>
    /// <param name="assemblyName">The name of the assembly.</param>
    public static string GetTag(string assemblyName)
    {
        var sanitized = new StringBuilder(assemblyName.Length);
        foreach (char c in assemblyName)
            sanitized.Append(char.IsAsciiLetterOrDigit(c) ? c : '_');
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(assemblyName));
        return $"{sanitized}_{Convert.ToHexString(hash, 0, 4).ToLowerInvariant()}";
    }

    /// <summary>
    /// Returns the template sources by the full name of their class in ILGPU.
    /// </summary>
    private static Dictionary<string, AlgorithmTemplateSource> GetSourcesByClass(
        IReadOnlyList<AlgorithmTemplateSource> sources,
        CSharpParseOptions parseOptions)
    {
        var result = new Dictionary<string, AlgorithmTemplateSource>(
            StringComparer.Ordinal);
        foreach (var source in sources)
        {
            if (AlgorithmTemplateSources.Parse(source, parseOptions) is { } template &&
                template.MarkedMethods.Count > 0)
            {
                result.TryAdd(template.MetadataClassName, source);
            }
        }
        return result;
    }

    /// <summary>
    /// Verifies the final compilation: C# diagnostics in an algorithm tree, errors
    /// at a redirected call and copies that bind differently from their templates
    /// are reported as <see cref="BuildDiagnosticCodes.AlgorithmNotCompilable"/>
    /// at the call.
    /// </summary>
    private static void Verify(
        AlgorithmInstantiation instantiation,
        List<AlgorithmMonomorphizer> monomorphizers,
        List<BuildDiagnostic> diagnostics,
        CancellationToken ct)
    {
        var compilation = instantiation.Compilation;
        foreach (var call in instantiation.Calls)
        {
            var model = compilation.GetSemanticModel(call.Tree);
            var inner = model.GetDiagnostics(cancellationToken: ct)
                .Where(d => d.Severity is DiagnosticSeverity.Error or
                    DiagnosticSeverity.Warning && !d.IsSuppressed)
                .ToList();
            if (inner.Count > 0)
            {
                var first = inner[0];
                diagnostics.Add(AlgorithmInstantiation.CreateNotCompilable(
                    call,
                    AlgorithmInstantiation.FormatInner(
                        first.Id,
                        instantiation.MapNames(first.GetMessage(
                            System.Globalization.CultureInfo.InvariantCulture)),
                        first.Location)));
                continue;
            }
            if (AlgorithmRebindChecker.Check(
                compilation,
                call.Tree,
                monomorphizers[call.Index].Items) is { } mismatch)
            {
                diagnostics.Add(AlgorithmInstantiation.CreateNotCompilable(
                    call,
                    $"internal error in ILGPU algorithm template: {mismatch}"));
            }
        }

        // Errors at the redirected calls (C# errors of the user's code elsewhere are
        // reported by the C# compiler)
        foreach (var tree in instantiation.RedirectedTrees)
        {
            var errors = compilation.GetSemanticModel(tree)
                .GetDiagnostics(cancellationToken: ct)
                .Where(d => d.Severity == DiagnosticSeverity.Error);
            foreach (var error in errors)
            {
                var call = instantiation.Calls.FirstOrDefault(c =>
                    c.Invocation.SyntaxTree == tree &&
                    c.Invocation.Span.Contains(error.Location.SourceSpan));
                if (call is null)
                    continue;
                diagnostics.Add(AlgorithmInstantiation.CreateNotCompilable(
                    call,
                    $"{error.Id}: " + instantiation.MapNames(error.GetMessage(
                        System.Globalization.CultureInfo.InvariantCulture))));
            }
        }
    }

    #endregion
}
