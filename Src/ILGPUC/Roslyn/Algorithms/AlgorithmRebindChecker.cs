// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AlgorithmRebindChecker.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Collections.Generic;
using System.Linq;

namespace ILGPUC.Roslyn.Algorithms;

/// <summary>
/// Checks that the copies of an algorithm call bind exactly like their templates:
/// every invocation, object creation and property or field access of a copy binds to
/// the same definition as in the template, and every redirected invocation to the
/// copy that the monomorphizer created for it. A copy placed in the consumer's
/// compilation could otherwise bind to a consumer type or method of the same name.
/// </summary>
static class AlgorithmRebindChecker
{
    /// <summary>
    /// Returns the bindings of the checked nodes of the given copy method, in the
    /// order of the nodes.
    /// </summary>
    /// <param name="model">The semantic model of the algorithm tree.</param>
    /// <param name="method">The copy method.</param>
    public static List<string> GetBindings(
        SemanticModel model,
        MethodDeclarationSyntax method)
    {
        var bindings = new List<string>();
        SyntaxNode? body = (SyntaxNode?)method.Body ?? method.ExpressionBody;
        if (body is null)
            return bindings;
        foreach (var node in body.DescendantNodesAndSelf())
        {
            switch (node)
            {
                case InvocationExpressionSyntax invocation:
                    // Invocations without a symbol (nameof) are not checked, an
                    // unbound call is a C# error reported for the copy
                    if (model.GetSymbolInfo(invocation).Symbol is { } target)
                        bindings.Add(AlgorithmMonomorphizer.GetBindingKey(target));
                    break;
                case ObjectCreationExpressionSyntax creation:
                    if (model.GetSymbolInfo(creation).Symbol is { } constructor)
                        bindings.Add(AlgorithmMonomorphizer.GetBindingKey(constructor));
                    break;
                case MemberAccessExpressionSyntax access:
                    if (model.GetSymbolInfo(access).Symbol is
                        (IPropertySymbol or IFieldSymbol) and var member)
                    {
                        bindings.Add(AlgorithmMonomorphizer.GetBindingKey(member));
                    }
                    break;
            }
        }
        return bindings;
    }

    /// <summary>
    /// Checks the copies of one call and returns a description of the first
    /// mismatch, or null if every copy binds like its template.
    /// </summary>
    /// <param name="compilation">The final compilation.</param>
    /// <param name="tree">The algorithm tree of the call.</param>
    /// <param name="items">The copies of the call.</param>
    public static string? Check(
        Compilation compilation,
        SyntaxTree tree,
        IEnumerable<AlgorithmCopyItem> items)
    {
        var model = compilation.GetSemanticModel(tree);
        var methods = tree.GetRoot().DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .ToList();
        foreach (var item in items)
        {
            var method = methods.FirstOrDefault(m =>
                m.Identifier.ValueText == item.CopyName &&
                m.Parent is ClassDeclarationSyntax cls &&
                cls.Identifier.ValueText == item.ClassName &&
                cls.Parent is BaseNamespaceDeclarationSyntax ns &&
                ns.Name.ToString().StartsWith(
                    $"ILGPU.{item.Family}.",
                    System.StringComparison.Ordinal));
            if (method is null)
                return $"the copy '{item.CopyName}' is missing";
            var actual = GetBindings(model, method);
            var expected = item.ExpectedBindings;
            for (int i = 0; i < System.Math.Max(actual.Count, expected.Count); ++i)
            {
                var want = i < expected.Count ? expected[i] : "(nothing)";
                var have = i < actual.Count ? actual[i] : "(nothing)";
                if (want != have)
                {
                    return $"'{item.CopyName}' binds to '{have}' instead of " +
                        $"'{want}'";
                }
            }
        }
        return null;
    }
}
