// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AlgorithmMonomorphizer.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;

namespace ILGPUC.Roslyn.Algorithms;

/// <summary>
/// One closed, non-generic copy of a template method within one algorithm call.
/// </summary>
/// <param name="Key">
/// The key of the copy within its call: the template method and the closed type
/// arguments.
/// </param>
/// <param name="Template">The template method in the scratch compilation.</param>
/// <param name="TypeArguments">
/// The closed type arguments, formatted as fully qualified C# types.
/// </param>
/// <param name="Family">The algorithm family of the template class.</param>
/// <param name="ClassName">The name of the template class.</param>
/// <param name="CopyName">The name of the copy method.</param>
/// <param name="Reference">
/// The fully qualified expression that refers to the copy method.
/// </param>
sealed record AlgorithmCopyItem(
    string Key,
    IMethodSymbol Template,
    ImmutableArray<string> TypeArguments,
    string Family,
    string ClassName,
    string CopyName,
    string Reference)
{
    /// <summary>
    /// Returns the source text of the copy, once it is generated.
    /// </summary>
    public string? Text { get; set; }

    /// <summary>
    /// Returns the bindings that the copy must have, in the order of the checked
    /// nodes of its body (see <see cref="AlgorithmRebindChecker"/>).
    /// </summary>
    public List<string> ExpectedBindings { get; } = [];
}

/// <summary>
/// Generates the closed, non-generic copies of the template methods that one call
/// of an ILGPU algorithm reaches. Starting with the method the call invokes, it
/// copies every reached generic template method and every reached method marked
/// with <c>[CompiledAtCallSite]</c> once per distinct list of closed type arguments,
/// replaces every type that contains a type parameter with the closed type, and
/// redirects every invocation of such a method to its copy. Non-generic members of
/// the template classes that the copies reach are copied once, with the same
/// rewrite.
/// </summary>
sealed class AlgorithmMonomorphizer
{
    /// <summary>
    /// The full name of the class whose not-compiled check the copies drop.
    /// </summary>
    public const string SupportClassName =
        "ILGPU.CodeGeneration.Algorithms.AlgorithmSupport";

    /// <summary>
    /// The full name of the attribute that marks algorithm methods.
    /// </summary>
    public const string MarkerAttributeName =
        "ILGPU.CodeGeneration.CompiledAtCallSiteAttribute";

    private readonly CSharpCompilation _scratch;
    private readonly IReadOnlyDictionary<SyntaxTree, AlgorithmTemplate> _templatesByTree;
    private readonly IReadOnlyDictionary<string, AlgorithmTemplateSource>
        _sourcesByClass;
    private readonly Dictionary<string, AlgorithmTemplate> _loadedByClass;
    private readonly Dictionary<SyntaxTree, SemanticModel> _models = [];
    private readonly Dictionary<string, AlgorithmCopyItem> _items = [];
    private readonly Queue<AlgorithmCopyItem> _queue = new();
    private readonly Dictionary<string, int> _numCopiesPerClass = [];
    private readonly Dictionary<ISymbol, AlgorithmTemplate> _reachedMembers =
        new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ISymbol, string> _memberTexts =
        new(SymbolEqualityComparer.Default);

    /// <summary>
    /// Creates a monomorphizer for one algorithm call.
    /// </summary>
    /// <param name="scratch">
    /// The scratch compilation: the consumer compilation with the loaded templates.
    /// </param>
    /// <param name="templatesByTree">The loaded templates by scratch tree.</param>
    /// <param name="sourcesByClass">
    /// All template sources by the full name of their class in ILGPU.
    /// </param>
    /// <param name="callNamespace">
    /// The last part of the namespace of the copies of this call
    /// (<c>ILGPUC_&lt;tag&gt;_Call&lt;k&gt;</c>).
    /// </param>
    public AlgorithmMonomorphizer(
        CSharpCompilation scratch,
        IReadOnlyDictionary<SyntaxTree, AlgorithmTemplate> templatesByTree,
        IReadOnlyDictionary<string, AlgorithmTemplateSource> sourcesByClass,
        string callNamespace)
    {
        _scratch = scratch;
        _templatesByTree = templatesByTree;
        _sourcesByClass = sourcesByClass;
        _loadedByClass = templatesByTree.Values.ToDictionary(
            t => t.MetadataClassName,
            StringComparer.Ordinal);
        CallNamespace = callNamespace;
    }

    /// <summary>
    /// Returns the last part of the namespace of the copies of this call.
    /// </summary>
    public string CallNamespace { get; }

    /// <summary>
    /// Returns the templates that the copies reach but that are not loaded into the
    /// scratch compilation yet.
    /// </summary>
    public HashSet<AlgorithmTemplateSource> MissingTemplates { get; } = [];

    /// <summary>
    /// Returns the errors found in the templates (violations of the template
    /// rules), which are internal errors of ILGPU.
    /// </summary>
    public List<string> Errors { get; } = [];

    /// <summary>
    /// Returns all copies of this call, in the order of their first use.
    /// </summary>
    public IReadOnlyCollection<AlgorithmCopyItem> Items => _items.Values;

    /// <summary>
    /// Returns the loaded templates whose members this call copies.
    /// </summary>
    public IEnumerable<AlgorithmTemplate> UsedTemplates =>
        _items.Values.Select(i => _templatesByTree[GetTree(i.Template)])
            .Concat(_reachedMembers.Values)
            .Distinct();

    #region Seeding and running

    /// <summary>
    /// Adds the copy of the algorithm method that a user call invokes.
    /// </summary>
    /// <param name="method">
    /// The method of ILGPU that the user calls, with its closed type arguments.
    /// </param>
    /// <returns>The copy, or null if its template is not loaded.</returns>
    public AlgorithmCopyItem? Seed(IMethodSymbol method)
    {
        var full = GetFullMethod(method);
        var template = ResolveTemplate(full);
        if (template is null)
            return null;
        var typeArguments = full.TypeArguments
            .Select(t => FormatType(t, EmptyMap))
            .ToImmutableArray();
        return Enqueue(template, typeArguments);
    }

    /// <summary>
    /// Generates all copies reached from the seeds.
    /// </summary>
    public void Run()
    {
        // Copies may reach members, and members further copies and members
        while (_queue.Count > 0 ||
            _reachedMembers.Keys.Any(member => !_memberTexts.ContainsKey(member)))
        {
            while (_queue.Count > 0)
                Generate(_queue.Dequeue());
            foreach (var (member, template) in _reachedMembers.ToList())
            {
                if (!_memberTexts.ContainsKey(member))
                    GenerateMember(member, template);
            }
        }
    }

    /// <summary>
    /// Returns the copy of the given template method with the given closed type
    /// arguments, and queues it if it is new.
    /// </summary>
    internal AlgorithmCopyItem Enqueue(
        IMethodSymbol template,
        ImmutableArray<string> typeArguments)
    {
        var key = GetKey(template, typeArguments);
        if (_items.TryGetValue(key, out var existing))
            return existing;

        var templateInfo = _templatesByTree[GetTree(template)];
        var className = template.ContainingType.Name;
        var classKey = $"{templateInfo.Source.Family}.{className}";
        _numCopiesPerClass.TryGetValue(classKey, out int index);
        _numCopiesPerClass[classKey] = index + 1;
        var copyName = $"{template.Name}__{index}";
        var item = new AlgorithmCopyItem(
            key,
            template,
            typeArguments,
            templateInfo.Source.Family,
            className,
            copyName,
            $"global::ILGPU.{templateInfo.Source.Family}.{CallNamespace}." +
                $"{className}.{copyName}");
        _items.Add(key, item);
        _queue.Enqueue(item);
        return item;
    }

    /// <summary>
    /// Returns the key of a copy.
    /// </summary>
    private static string GetKey(IMethodSymbol template, ImmutableArray<string> args) =>
        $"{template.GetDocumentationCommentId()}<{string.Join(", ", args)}>";

    #endregion

    #region Templates

    /// <summary>
    /// Returns the unreduced, constructed form of the given method.
    /// </summary>
    public static IMethodSymbol GetFullMethod(IMethodSymbol method) =>
        method.ReducedFrom is not null
            ? method.GetConstructedReducedFrom() ?? method
            : method;

    /// <summary>
    /// Returns true if the given method definition carries the
    /// <c>[CompiledAtCallSite]</c> attribute.
    /// </summary>
    public static bool IsMarked(IMethodSymbol method) =>
        method.OriginalDefinition.GetAttributes().Any(a =>
            a.AttributeClass?.ToDisplayString() == MarkerAttributeName);

    /// <summary>
    /// Returns the tree that declares the given source method.
    /// </summary>
    private static SyntaxTree GetTree(IMethodSymbol method) =>
        method.DeclaringSyntaxReferences[0].SyntaxTree;

    /// <summary>
    /// Returns true if the given symbol is declared in a loaded template.
    /// </summary>
    private bool IsTemplateMember(ISymbol symbol) =>
        symbol.DeclaringSyntaxReferences.Length > 0 &&
        _templatesByTree.ContainsKey(symbol.DeclaringSyntaxReferences[0].SyntaxTree);

    /// <summary>
    /// Returns the template method definition that a call of the given method
    /// is copied from: the method itself if it is a generic or marked method of a
    /// template, or the template of a marked method of ILGPU. Returns null for
    /// other methods, and for marked methods whose template is not loaded yet
    /// (recorded in <see cref="MissingTemplates"/>).
    /// </summary>
    /// <param name="method">The unreduced method.</param>
    public IMethodSymbol? ResolveTemplate(IMethodSymbol method)
    {
        var definition = method.OriginalDefinition;
        if (IsTemplateMember(definition))
        {
            return definition.IsGenericMethod || IsMarked(definition)
                ? definition
                : null;
        }
        if (!IsMarked(definition))
            return null;

        // A marked method of ILGPU maps to the declaration in its template
        var className = definition.ContainingType.ToDisplayString();
        if (!_loadedByClass.TryGetValue(className, out var template))
        {
            if (_sourcesByClass.TryGetValue(className, out var source))
                MissingTemplates.Add(source);
            else
                Errors.Add($"no template declares '{definition.ToDisplayString()}'");
            return null;
        }
        var id = definition.GetDocumentationCommentId();
        if (id is null)
            return null;
        // Only the declaring type of the member is replaced; the parameters keep
        // their types in ILGPU (such as nested delegate types of the class)
        var declaringType = $"M:{template.Source.Namespace}.{template.ClassName}.";
        if (!id.StartsWith(declaringType, StringComparison.Ordinal))
            return null;
        var templateId = $"M:{template.TemplateNamespace}.{template.ClassName}." +
            id[declaringType.Length..];
        if (DocumentationCommentId.GetFirstSymbolForDeclarationId(templateId, _scratch)
            is IMethodSymbol templateMethod)
        {
            return templateMethod;
        }
        Errors.Add(
            $"the template of '{definition.ToDisplayString()}' does not declare it");
        return null;
    }

    /// <summary>
    /// Returns the semantic model of the given scratch tree.
    /// </summary>
    private SemanticModel GetModel(SyntaxTree tree)
    {
        if (!_models.TryGetValue(tree, out var model))
        {
            model = _scratch.GetSemanticModel(tree);
            _models.Add(tree, model);
        }
        return model;
    }

    #endregion

    #region Types

    /// <summary>
    /// The map of a method without type parameters.
    /// </summary>
    private static readonly IReadOnlyDictionary<ITypeParameterSymbol, string> EmptyMap =
        new Dictionary<ITypeParameterSymbol, string>(SymbolEqualityComparer.Default);

    /// <summary>
    /// Returns true if the given type contains a type parameter.
    /// </summary>
    public static bool ContainsTypeParameter(ITypeSymbol type) =>
        type switch
        {
            ITypeParameterSymbol => true,
            IArrayTypeSymbol array => ContainsTypeParameter(array.ElementType),
            IPointerTypeSymbol pointer => ContainsTypeParameter(pointer.PointedAtType),
            INamedTypeSymbol named => named.TypeArguments.Any(ContainsTypeParameter) ||
                named.ContainingType is { } outer && ContainsTypeParameter(outer),
            _ => false,
        };

    /// <summary>
    /// Formats the given type as a fully qualified C# type, with the type
    /// parameters of a template method replaced by their closed types.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <param name="map">The closed types of the type parameters.</param>
    /// <returns>The fully qualified type.</returns>
    public static string FormatType(
        ITypeSymbol type,
        IReadOnlyDictionary<ITypeParameterSymbol, string> map)
    {
        if (!ContainsTypeParameter(type))
            return type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        switch (type)
        {
            case ITypeParameterSymbol parameter:
                return map.TryGetValue(parameter, out var closed)
                    ? closed
                    : throw new InvalidOperationException(
                        $"type parameter '{parameter.Name}' has no closed type");
            case IArrayTypeSymbol array:
                return $"{FormatType(array.ElementType, map)}" +
                    $"[{new string(',', array.Rank - 1)}]";
            case IPointerTypeSymbol pointer:
                return $"{FormatType(pointer.PointedAtType, map)}*";
            case INamedTypeSymbol named:
                var definition = named.IsTupleType && named.TupleUnderlyingType is { }
                    underlying
                    ? underlying
                    : named;
                string prefix = definition.ContainingType is { } outer
                    ? FormatType(outer, map)
                    : definition.ContainingNamespace is { IsGlobalNamespace: false } ns
                        ? ns.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
                        : "global::";
                var name = prefix.EndsWith("::", StringComparison.Ordinal)
                    ? prefix + definition.Name
                    : $"{prefix}.{definition.Name}";
                if (definition.TypeArguments.Length == 0)
                    return name;
                return $"{name}<" +
                    string.Join(
                        ", ",
                        definition.TypeArguments.Select(a => FormatType(a, map))) +
                    ">";
            default:
                throw new InvalidOperationException(
                    $"type '{type}' cannot be copied");
        }
    }

    #endregion

    #region Generation

    /// <summary>
    /// Generates the source text of a copy.
    /// </summary>
    private void Generate(AlgorithmCopyItem item)
    {
        var template = item.Template;
        if (template.DeclaringSyntaxReferences[0].GetSyntax() is not
            MethodDeclarationSyntax declaration)
        {
            Errors.Add($"'{template.ToDisplayString()}' is not a method declaration");
            item.Text = string.Empty;
            return;
        }

        var map = new Dictionary<ITypeParameterSymbol, string>(
            SymbolEqualityComparer.Default);
        for (int i = 0; i < template.TypeParameters.Length; ++i)
            map[template.TypeParameters[i]] = item.TypeArguments[i];

        // The rebind check compares the bodies only, so the signature records no
        // expected bindings
        var model = GetModel(declaration.SyntaxTree);
        var signatureRewriter = new CopyRewriter(this, model, map, null);
        var returnType = ((TypeSyntax)signatureRewriter.Visit(declaration.ReturnType)!)
            .ToString();
        var parameters = declaration.ParameterList.Parameters.Select(p =>
            FormatParameter((ParameterSyntax)signatureRewriter.Visit(p)!)).ToList();
        var rewriter = new CopyRewriter(this, model, map, item);
        var text = new StringBuilder();
        text.Append("        internal static ").Append(returnType).Append(' ')
            .Append(item.CopyName).Append('(')
            .Append(string.Join(", ", parameters)).Append(')');
        AppendBody(text, rewriter, declaration.Body, declaration.ExpressionBody);
        item.Text = text.ToString();
    }

    /// <summary>
    /// Generates the source text of a reached non-generic member of a template
    /// class.
    /// </summary>
    private void GenerateMember(ISymbol member, AlgorithmTemplate template)
    {
        var syntax = member.DeclaringSyntaxReferences[0].GetSyntax();
        var declaration = syntax.FirstAncestorOrSelf<MemberDeclarationSyntax>();
        if (declaration is null)
        {
            _memberTexts[member] = string.Empty;
            return;
        }
        var rewriter = new CopyRewriter(
            this,
            GetModel(declaration.SyntaxTree),
            EmptyMap,
            null);
        var rewritten = (MemberDeclarationSyntax)rewriter.Visit(declaration)!;
        var modifiers = SyntaxFactory.TokenList(
            rewritten.Modifiers
                .Where(m => !m.IsKind(SyntaxKind.PublicKeyword) &&
                    !m.IsKind(SyntaxKind.PrivateKeyword) &&
                    !m.IsKind(SyntaxKind.ProtectedKeyword) &&
                    !m.IsKind(SyntaxKind.InternalKeyword))
                .Prepend(SyntaxFactory.Token(SyntaxKind.InternalKeyword)
                    .WithTrailingTrivia(SyntaxFactory.Space))
                .Select(m => m.WithLeadingTrivia()
                    .WithTrailingTrivia(SyntaxFactory.Space)));
        rewritten = rewritten
            .WithAttributeLists(default)
            .WithModifiers(modifiers);
        if (rewritten is MethodDeclarationSyntax method)
        {
            rewritten = method.WithParameterList(method.ParameterList.WithParameters(
                SyntaxFactory.SeparatedList(method.ParameterList.Parameters.Select(
                    p => p.WithModifiers(SyntaxFactory.TokenList(p.Modifiers.Where(
                        m => !m.IsKind(SyntaxKind.ThisKeyword))))))));
        }
        _memberTexts[member] = "        " +
            rewritten.WithLeadingTrivia().ToFullString().TrimEnd() + Environment.NewLine;
    }

    /// <summary>
    /// Formats a parameter of a copy: without the <c>this</c> modifier and
    /// attributes, with its name and default value.
    /// </summary>
    private static string FormatParameter(ParameterSyntax parameter)
    {
        var modifiers = parameter.Modifiers
            .Where(m => !m.IsKind(SyntaxKind.ThisKeyword))
            .Select(m => m.ValueText);
        var text = new StringBuilder();
        foreach (var modifier in modifiers)
            text.Append(modifier).Append(' ');
        text.Append(parameter.Type?.ToString().Trim()).Append(' ')
            .Append(parameter.Identifier.ValueText);
        if (parameter.Default is { } defaultValue)
            text.Append(" = ").Append(defaultValue.Value.ToString().Trim());
        return text.ToString();
    }

    /// <summary>
    /// Appends the rewritten body of a method.
    /// </summary>
    private static void AppendBody(
        StringBuilder text,
        CopyRewriter rewriter,
        BlockSyntax? body,
        ArrowExpressionClauseSyntax? expressionBody)
    {
        if (body is not null)
        {
            text.AppendLine();
            text.Append(((BlockSyntax)rewriter.Visit(body)!).ToFullString().TrimEnd());
            text.AppendLine();
        }
        else if (expressionBody is not null)
        {
            text.Append(" => ")
                .Append(((ExpressionSyntax)rewriter.Visit(expressionBody.Expression)!)
                    .ToFullString().Trim())
                .AppendLine(";");
        }
        else
        {
            text.AppendLine(";");
        }
    }

    /// <summary>
    /// Returns the source text of the copies of this call, one namespace per
    /// algorithm family with one class per template class.
    /// </summary>
    /// <param name="header">The comment lines at the top of the file.</param>
    /// <returns>The source text.</returns>
    public string GetSourceText(IEnumerable<string> header)
    {
        var text = new StringBuilder();
        text.AppendLine("// <auto-generated/>");
        foreach (var line in header)
            text.Append("// ").AppendLine(line);
        text.AppendLine("#nullable enable");
        text.AppendLine();

        var members = _items.Values
            .Select(i => (
                Template: _templatesByTree[GetTree(i.Template)],
                i.ClassName,
                Text: i.Text ?? string.Empty))
            .Concat(_reachedMembers.Select(m => (
                Template: m.Value,
                ClassName: m.Key.ContainingType.Name,
                Text: _memberTexts.GetValueOrDefault(m.Key, string.Empty))));
        foreach (var family in members.GroupBy(m => m.Template.Source.Family)
            .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            text.Append("namespace ILGPU.").Append(family.Key).Append('.')
                .AppendLine(CallNamespace);
            text.AppendLine("{");
            var usings = family.SelectMany(m => m.Template.Usings)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(u => u, StringComparer.Ordinal);
            foreach (var directive in usings)
                text.Append("    ").AppendLine(directive);
            foreach (var cls in family.GroupBy(m => m.ClassName))
            {
                text.AppendLine();
                text.Append("    internal static class ").AppendLine(cls.Key);
                text.AppendLine("    {");
                bool first = true;
                foreach (var member in cls)
                {
                    if (!first)
                        text.AppendLine();
                    first = false;
                    text.Append(member.Text);
                }
                text.AppendLine("    }");
            }
            text.AppendLine("}");
            text.AppendLine();
        }
        return text.ToString();
    }

    #endregion

    #region Rewriter

    /// <summary>
    /// Returns the binding key of a symbol for the rebind check: copies and copied
    /// members by their class and name, other symbols by the documentation id of
    /// their definition.
    /// </summary>
    /// <param name="symbol">The symbol.</param>
    public static string GetBindingKey(ISymbol symbol)
    {
        if (symbol is IMethodSymbol method)
            symbol = GetFullMethod(method).OriginalDefinition;
        else
            symbol = symbol.OriginalDefinition;
        if (symbol.ContainingType is { } type &&
            type.ContainingNamespace is { } ns &&
            ns.Name.StartsWith("ILGPUC_", StringComparison.Ordinal))
        {
            return $"local:{type.Name}.{symbol.Name}";
        }
        return symbol.GetDocumentationCommentId() ?? symbol.ToDisplayString();
    }

    /// <summary>
    /// Rewrites the body of a template method into its copy.
    /// </summary>
    /// <param name="owner">The monomorphizer.</param>
    /// <param name="model">The semantic model of the template tree.</param>
    /// <param name="map">The closed types of the type parameters.</param>
    /// <param name="item">The copy, or null for copied members.</param>
    private sealed class CopyRewriter(
        AlgorithmMonomorphizer owner,
        SemanticModel model,
        IReadOnlyDictionary<ITypeParameterSymbol, string> map,
        AlgorithmCopyItem? item) : CSharpSyntaxRewriter
    {
        /// <summary>
        /// Records an expected binding of a checked node.
        /// </summary>
        private void Expect(string key) => item?.ExpectedBindings.Add(key);

        /// <inheritdoc/>
        public override SyntaxNode? Visit(SyntaxNode? node)
        {
            if (node is TypeSyntax type and not PredefinedTypeSyntax &&
                model.GetSymbolInfo(type).Symbol is ITypeSymbol symbol &&
                ContainsTypeParameter(symbol))
            {
                return SyntaxFactory.ParseTypeName(FormatType(symbol, map))
                    .WithTriviaFrom(type);
            }
            if (node is IdentifierNameSyntax identifier)
                RecordMember(model.GetSymbolInfo(identifier).Symbol);
            return base.Visit(node);
        }

        /// <summary>
        /// Records a non-generic member of a template class that the copy reaches.
        /// </summary>
        private void RecordMember(ISymbol? symbol)
        {
            if (symbol is null or ITypeSymbol or INamespaceSymbol or ILocalSymbol or
                IParameterSymbol or IRangeVariableSymbol)
            {
                return;
            }
            if (symbol is IMethodSymbol method)
            {
                method = GetFullMethod(method).OriginalDefinition;
                if (method.MethodKind is not MethodKind.Ordinary ||
                    method.IsGenericMethod || IsMarked(method))
                {
                    return;
                }
                symbol = method;
            }
            if (symbol.ContainingType is null ||
                !owner.IsTemplateMember(symbol) ||
                symbol.ContainingType.ContainingType is not null)
            {
                return;
            }
            var template = owner._templatesByTree[
                symbol.DeclaringSyntaxReferences[0].SyntaxTree];
            owner._reachedMembers.TryAdd(symbol.OriginalDefinition, template);
        }

        /// <inheritdoc/>
        public override SyntaxNode? VisitExpressionStatement(
            ExpressionStatementSyntax node)
        {
            // The not-compiled check of the public method does not belong to the copy
            if (node.Expression is InvocationExpressionSyntax invocation &&
                model.GetSymbolInfo(invocation).Symbol is IMethodSymbol
                {
                    Name: "ThrowNotCompiled",
                } method &&
                method.ContainingType.ToDisplayString() == SupportClassName)
            {
                return null;
            }
            return base.VisitExpressionStatement(node);
        }

        /// <inheritdoc/>
        public override SyntaxNode? VisitInvocationExpression(
            InvocationExpressionSyntax node)
        {
            if (model.GetSymbolInfo(node).Symbol is not IMethodSymbol method)
                return base.VisitInvocationExpression(node);

            var full = GetFullMethod(method);
            var template = owner.ResolveTemplate(full);
            if (template is null)
            {
                Expect(GetBindingKey(method));
                CheckLaunch(node, method);
                return base.VisitInvocationExpression(node);
            }

            var typeArguments = full.TypeArguments
                .Select(t => FormatType(t, map))
                .ToImmutableArray();
            var copy = owner.Enqueue(template, typeArguments);
            Expect($"local:{copy.ClassName}.{copy.CopyName}");

            var arguments = new List<ArgumentSyntax>();
            if (method.ReducedFrom is not null &&
                node.Expression is MemberAccessExpressionSyntax access)
            {
                arguments.Add(SyntaxFactory.Argument(
                    ((ExpressionSyntax)Visit(access.Expression)!).WithoutTrivia()));
            }
            foreach (var argument in node.ArgumentList.Arguments)
                arguments.Add((ArgumentSyntax)Visit(argument)!);
            return SyntaxFactory.InvocationExpression(
                    SyntaxFactory.ParseExpression(copy.Reference),
                    SyntaxFactory.ArgumentList(SyntaxFactory.SeparatedList(
                        arguments,
                        arguments.Skip(1).Select(_ => SyntaxFactory.Token(
                            SyntaxKind.CommaToken).WithTrailingTrivia(
                                SyntaxFactory.Space)))))
                .WithTriviaFrom(node);
        }

        /// <summary>
        /// Checks the kernel of a launch in a template (rule T6: an inline lambda).
        /// </summary>
        private void CheckLaunch(InvocationExpressionSyntax node, IMethodSymbol method)
        {
            if (method.Name != "Launch" ||
                method.ContainingType.ToDisplayString() !=
                    "ILGPU.Runtime.AcceleratorStream" ||
                node.ArgumentList.Arguments.Count < 2)
            {
                return;
            }
            var kernel = node.ArgumentList.Arguments[1].Expression;
            if (kernel is not LambdaExpressionSyntax)
            {
                owner.Errors.Add(
                    $"the kernel '{kernel}' launched in " +
                    $"'{model.GetEnclosingSymbol(node.SpanStart)}' is not an inline " +
                    $"lambda (rule T6)");
            }
            if (node.Parent is not ExpressionStatementSyntax)
            {
                owner.Errors.Add(
                    $"the launch in '{model.GetEnclosingSymbol(node.SpanStart)}' is " +
                    $"not a statement of its own (rule T2)");
            }
        }

        /// <inheritdoc/>
        public override SyntaxNode? VisitObjectCreationExpression(
            ObjectCreationExpressionSyntax node)
        {
            if (model.GetSymbolInfo(node).Symbol is { } symbol)
                Expect(GetBindingKey(symbol));
            return base.VisitObjectCreationExpression(node);
        }

        /// <inheritdoc/>
        public override SyntaxNode? VisitMemberAccessExpression(
            MemberAccessExpressionSyntax node)
        {
            var symbol = model.GetSymbolInfo(node).Symbol;
            if (symbol is IPropertySymbol or IFieldSymbol)
                Expect(GetBindingKey(symbol));
            RecordMember(symbol);
            return base.VisitMemberAccessExpression(node);
        }

        /// <inheritdoc/>
        public override SyntaxNode? VisitLocalFunctionStatement(
            LocalFunctionStatementSyntax node)
        {
            if (node.TypeParameterList is not null)
            {
                owner.Errors.Add(
                    $"the local function '{node.Identifier.ValueText}' is generic " +
                    $"(rule T5)");
            }
            return base.VisitLocalFunctionStatement(node);
        }
    }

    #endregion
}
