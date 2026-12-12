// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AlgorithmTemplateSources.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;

namespace ILGPUC.Roslyn.Algorithms;

/// <summary>
/// The source of one ILGPU algorithm template, embedded in ILGPU.
/// </summary>
/// <param name="Family">
/// The algorithm family, the last part of the namespace of the template class
/// (<c>Initialization</c> for <c>ILGPU.Initialization</c>).
/// </param>
/// <param name="FileName">The file name of the template.</param>
/// <param name="Text">The source text.</param>
sealed record AlgorithmTemplateSource(string Family, string FileName, string Text)
{
    /// <summary>
    /// Returns the namespace of the template class.
    /// </summary>
    public string Namespace => $"ILGPU.{Family}";
}

/// <summary>
/// A template parsed for the scratch compilation, in which ILGPUC binds the template
/// code: its class lives in the namespace
/// <c>ILGPU.&lt;Family&gt;.ILGPUC_Template</c>, with the using directives of the
/// template inside the namespace (qualified with <c>global::</c>), so that the
/// template neither clashes with the class in ILGPU nor sees the types and global
/// using directives of the consumer before its own names.
/// </summary>
/// <param name="Source">The template source.</param>
/// <param name="ClassName">The name of the template class.</param>
/// <param name="Usings">The using directives of the template.</param>
/// <param name="Tree">The scratch tree of the template.</param>
/// <param name="MarkedMethods">
/// The names of the methods of the template marked with
/// <c>[CompiledAtCallSite]</c>.
/// </param>
sealed record AlgorithmTemplate(
    AlgorithmTemplateSource Source,
    string ClassName,
    IReadOnlyList<string> Usings,
    SyntaxTree Tree,
    IReadOnlySet<string> MarkedMethods)
{
    /// <summary>
    /// The last part of the namespace of the scratch template classes.
    /// </summary>
    public const string TemplateNamespaceSuffix = "ILGPUC_Template";

    /// <summary>
    /// Returns the namespace of the scratch template class.
    /// </summary>
    public string TemplateNamespace =>
        $"{Source.Namespace}.{TemplateNamespaceSuffix}";

    /// <summary>
    /// Returns the full name of the template class in ILGPU.
    /// </summary>
    public string MetadataClassName => $"{Source.Namespace}.{ClassName}";

    /// <summary>
    /// Returns the class declaration of the template in its scratch tree.
    /// </summary>
    public ClassDeclarationSyntax GetClass() =>
        Tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>().First();
}

/// <summary>
/// Reads the sources of the ILGPU algorithm templates from the ILGPU assembly that
/// ILGPUC ships with (reference assemblies carry no resources).
/// </summary>
static class AlgorithmTemplateSources
{
    /// <summary>
    /// The prefix of the logical names of the embedded templates.
    /// </summary>
    public const string ResourcePrefix = "ILGPU.AlgorithmTemplates/";

    /// <summary>
    /// The cached template sources.
    /// </summary>
    private static readonly Lazy<IReadOnlyList<AlgorithmTemplateSource>> Sources =
        new(LoadSources, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// Returns the sources of all algorithm templates embedded in ILGPU.
    /// </summary>
    public static IReadOnlyList<AlgorithmTemplateSource> All => Sources.Value;

    /// <summary>
    /// Loads the embedded template sources from ILGPU.
    /// </summary>
    private static List<AlgorithmTemplateSource> LoadSources()
    {
        var assembly = typeof(ILGPU.Grid).Assembly;
        var result = new List<AlgorithmTemplateSource>();
        foreach (var name in assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            .OrderBy(n => n, StringComparer.Ordinal))
        {
            var parts = name[ResourcePrefix.Length..].Split('/');
            if (parts.Length != 2)
                continue;
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            result.Add(new AlgorithmTemplateSource(
                parts[0],
                parts[1],
                reader.ReadToEnd()));
        }
        return result;
    }

    /// <summary>
    /// Returns the version of the ILGPU assembly whose templates ILGPUC compiles.
    /// </summary>
    public static Version? Version => typeof(ILGPU.Grid).Assembly.GetName().Version;

    /// <summary>
    /// Parses the given template for the scratch compilation.
    /// </summary>
    /// <param name="source">The template source.</param>
    /// <param name="parseOptions">The parse options of the consumer.</param>
    /// <returns>The parsed template, or null if it has no template class.</returns>
    public static AlgorithmTemplate? Parse(
        AlgorithmTemplateSource source,
        CSharpParseOptions parseOptions)
    {
        var original = CSharpSyntaxTree.ParseText(source.Text, parseOptions);
        var root = (CompilationUnitSyntax)original.GetRoot();
        if (root.Members.FirstOrDefault() is not BaseNamespaceDeclarationSyntax ns ||
            ns.Members.OfType<ClassDeclarationSyntax>().FirstOrDefault() is not { } cls)
        {
            return null;
        }

        var usings = root.Usings.Concat(ns.Usings).Select(FormatUsing).ToList();
        var marked = cls.Members.OfType<MethodDeclarationSyntax>()
            .Where(IsMarked)
            .Select(m => m.Identifier.ValueText)
            .ToHashSet(StringComparer.Ordinal);

        var text = new StringBuilder();
        text.Append("namespace ").Append(source.Namespace).Append('.')
            .Append(AlgorithmTemplate.TemplateNamespaceSuffix).AppendLine();
        text.AppendLine("{");
        foreach (var directive in usings)
            text.Append("    ").AppendLine(directive);
        text.AppendLine(cls.ToFullString());
        text.AppendLine("}");
        var tree = CSharpSyntaxTree.ParseText(
            text.ToString(),
            parseOptions,
            path: $"ILGPU.AlgorithmTemplates/{source.Family}/{source.FileName}",
            encoding: Encoding.UTF8);
        return new AlgorithmTemplate(
            source,
            cls.Identifier.ValueText,
            usings,
            tree,
            marked);
    }

    /// <summary>
    /// Returns true if the given method declaration carries the
    /// <c>[CompiledAtCallSite]</c> attribute.
    /// </summary>
    /// <param name="method">The method declaration.</param>
    public static bool IsMarked(MethodDeclarationSyntax method) =>
        method.AttributeLists
            .SelectMany(list => list.Attributes)
            .Any(attribute => attribute.Name.ToString() is
                "CompiledAtCallSite" or "CompiledAtCallSiteAttribute" or
                "ILGPU.CodeGeneration.CompiledAtCallSite" or
                "ILGPU.CodeGeneration.CompiledAtCallSiteAttribute");

    /// <summary>
    /// Formats a using directive with a <c>global::</c>-qualified name, so that it
    /// resolves the same inside any namespace.
    /// </summary>
    /// <param name="directive">The using directive.</param>
    /// <returns>The directive as text.</returns>
    private static string FormatUsing(UsingDirectiveSyntax directive)
    {
        var name = directive.NamespaceOrType.ToString();
        if (!name.StartsWith("global::", StringComparison.Ordinal))
            name = "global::" + name;
        var prefix = directive.StaticKeyword.IsKind(SyntaxKind.StaticKeyword)
            ? "static "
            : directive.Alias is { } alias ? $"{alias.Name} = " : string.Empty;
        return $"using {prefix}{name};";
    }
}
