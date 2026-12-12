// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AlgorithmCallRedirector.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ILGPUC.Roslyn.Algorithms;

/// <summary>
/// Redirects user calls of ILGPU algorithms to their copies. The call prefix
/// <c>recv.M&lt;…&gt;(</c> becomes <c>global::…M__0(recv, </c> (and <c>C.M(</c>
/// becomes <c>global::…M__0(</c>), while the argument syntax and every line
/// break and comment between the removed tokens are kept, so every line of a
/// redirected tree is the same line of the original.
/// </summary>
static class AlgorithmCallRedirector
{
    /// <summary>
    /// Returns the text change that redirects the given call to the given copy.
    /// </summary>
    /// <param name="invocation">The user call.</param>
    /// <param name="method">The algorithm method the call invokes.</param>
    /// <param name="reference">The fully qualified reference to the copy.</param>
    /// <returns>The text change.</returns>
    public static TextChange GetChange(
        InvocationExpressionSyntax invocation,
        IMethodSymbol method,
        string reference)
    {
        var arguments = invocation.ArgumentList.Arguments;
        int end = arguments.Count > 0
            ? arguments[0].SpanStart
            : invocation.ArgumentList.CloseParenToken.SpanStart;
        var span = TextSpan.FromBounds(invocation.SpanStart, end);

        // Extension calls pass their receiver as the first argument
        ExpressionSyntax? receiver = method.ReducedFrom is not null &&
            invocation.Expression is MemberAccessExpressionSyntax access
            ? access.Expression
            : null;

        var text = new StringBuilder();
        text.Append(reference).Append('(');
        if (receiver is not null)
        {
            text.Append(receiver.ToString());
            if (arguments.Count > 0)
                text.Append(", ");
        }

        // Keep the trivia of the removed tokens, so that lines stay where they are
        foreach (var trivia in GetTrivia(invocation, span))
        {
            if (receiver is not null && receiver.Span.Contains(trivia.Span))
                continue;
            text.Append(trivia.ToFullString());
        }
        return new TextChange(span, text.ToString());
    }

    /// <summary>
    /// Returns all trivia within the given span of the invocation, including the
    /// leading trivia of the first argument.
    /// </summary>
    private static IEnumerable<SyntaxTrivia> GetTrivia(
        InvocationExpressionSyntax invocation,
        TextSpan span) =>
        invocation.DescendantTokens(span)
            .SelectMany(token => token.LeadingTrivia.Concat(token.TrailingTrivia))
            .Where(trivia => span.Contains(trivia.FullSpan))
            .Distinct();
}
