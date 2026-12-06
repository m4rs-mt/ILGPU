// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CallSiteRewriter.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Roslyn.Analysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using System.Collections.Generic;
using System.Linq;

namespace ILGPUC.Roslyn.Generation;

/// <summary>
/// Rewrites Launch call sites to use generated CompiledKernel.Launch methods.
///
/// Before:
///   stream.Launch(1024, _ => MainKernel(a.View, b.View, c.View));
/// After:
///   {
///     AcceleratorStream _ilgpuc_stream = stream;
///     Index1D _ilgpuc_extent = 1024;
///     MainKernel_CompiledKernel.Launch(
///       _ilgpuc_stream,
///       _ilgpuc_stream.ComputeKernelConfig(_ilgpuc_extent),
///       (long)(int)_ilgpuc_extent,
///       a.View,
///       b.View,
///       c.View);
///   }
///
/// Implicitly grouped launches bind the stream and the extent to locals, so the
/// launch site evaluates them once and in their original order, and converts
/// the extent to the type of the launch parameter, as the original call did.
///
/// Inline lambda kernels are launched the same way with their captured
/// values as arguments. When lifting is enabled, the launch is additionally
/// wrapped in a block that declares the lambda body as a static local
/// function, which makes the kernel resolvable from the emitted assembly,
/// followed by the lifted kernels binding its captured delegates. The lifted
/// bodies map back to their lambdas with <c>#line</c> directives, and the
/// code after each of them maps back to the line of the launch.
///
/// Delegates passed to delegate parameters captured by inline kernels are
/// registered under the keys of their targets at their call sites:
///   Host.UnaryOp(stream, view, v => -v);
/// After:
///   Host.UnaryOp(stream, view,
///     global::ILGPU.Runtime.KernelDelegates.Register&lt;...&gt;(
///       v => -v, "Program:Host.UnaryOp.op#0"));
/// </summary>
sealed class CallSiteRewriter : CSharpSyntaxRewriter
{
    /// <summary>
    /// The local of the stream of an implicitly grouped launch.
    /// </summary>
    private const string StreamLocal = "_ilgpuc_stream";

    /// <summary>
    /// The local of the extent of an implicitly grouped launch.
    /// </summary>
    private const string ExtentLocal = "_ilgpuc_extent";

    /// <summary>
    /// Marks the block of a rewritten launch whose statements are moved into the
    /// enclosing block, since expression variables of the launch are in scope
    /// after it.
    /// </summary>
    private static readonly SyntaxAnnotation SpliceAnnotation = new("ILGPUC.Splice");

    private readonly Dictionary<SyntaxNode, KernelDescriptor> _launchSiteMap = [];
    private readonly Dictionary<SyntaxNode, List<KernelDescriptor>> _boundKernels =
        [];
    private readonly Dictionary<ArgumentSyntax, DelegateRegistration> _registrations;
    private readonly bool _emitLineDirectives;
    private readonly bool _liftInlineKernels;
    private int _spliceCount;

    /// <summary>
    /// Initializes a new <see cref="CallSiteRewriter"/> that rewrites all launch
    /// call sites for the supplied kernels.
    /// </summary>
    /// <param name="analysis">
    /// The analysis results whose launch sites and delegate registrations will
    /// be rewritten.
    /// </param>
    /// <param name="emitLineDirectives">
    /// When <see langword="true"/>, emits <c>#line</c> directives so the rewritten
    /// code maps back to the original source for debugging.
    /// </param>
    /// <param name="liftInlineKernels">
    /// When <see langword="true"/>, declares the lifted body of each inline
    /// lambda kernel as a static local function next to its launch site.
    /// </param>
    public CallSiteRewriter(
        AnalysisResult analysis,
        bool emitLineDirectives = false,
        bool liftInlineKernels = false)
    {
        _emitLineDirectives = emitLineDirectives;
        _liftInlineKernels = liftInlineKernels;
        _registrations = analysis.DelegateRegistrations;
        foreach (var kernel in analysis.AllKernels)
            _launchSiteMap[kernel.LaunchInfo.Invocation] = kernel;
        foreach (var kernel in analysis.UniqueKernels)
        {
            if (kernel.DelegateKeys is null || kernel.LiftedKernel is null)
                continue;
            var invocation = kernel.LaunchInfo.Invocation;
            if (!_boundKernels.TryGetValue(invocation, out var bound))
                _boundKernels.Add(invocation, bound = []);
            bound.Add(kernel);
        }
    }

    /// <summary>
    /// Visits an expression statement and rewrites it if it is a recognized
    /// kernel launch call site.
    /// </summary>
    public override SyntaxNode? VisitExpressionStatement(
        ExpressionStatementSyntax node)
    {
        if (node.Expression is InvocationExpressionSyntax invocation
            && _launchSiteMap.TryGetValue(invocation, out var kernel))
        {
            // { static void InlineKernel_...(...) { ... } locals; Launch(...); }
            var statements = new List<StatementSyntax>();
            if (_liftInlineKernels && kernel.LiftedKernel is not null)
            {
                statements.Add(kernel.LiftedKernel);
                if (_boundKernels.TryGetValue(invocation, out var bound))
                    statements.AddRange(bound.Select(k => k.LiftedKernel!));
            }
            var launchInfo = kernel.LaunchInfo;
            string suffix = "";
            if (DeclaresVariables(launchInfo.StreamExpression)
                || DeclaresVariables(launchInfo.ExtentOrConfig))
            {
                suffix = (++_spliceCount).ToString();
            }
            var launch = RewriteLaunchCall(
                node, kernel, statements, suffix, _emitLineDirectives);
            if (_emitLineDirectives)
                launch = PrependLineDirective(launch, node);
            return launch;
        }

        return base.VisitExpressionStatement(node);
    }

    /// <summary>
    /// Visits a block and moves the statements of rewritten launches that
    /// declare expression variables into it, so that the variables stay in
    /// scope after the launch like in the original statement.
    /// </summary>
    public override SyntaxNode? VisitBlock(BlockSyntax node)
    {
        var visited = (BlockSyntax)base.VisitBlock(node)!;
        // Unchanged blocks stay as they are, so that the trees without a
        // rewritten launch (such as generated sources) are not rewritten
        return visited.Statements.Any(s => s.HasAnnotation(SpliceAnnotation))
            ? visited.WithStatements(SyntaxFactory.List(Splice(visited.Statements)))
            : visited;
    }

    /// <summary>
    /// Visits a switch section like <see cref="VisitBlock(BlockSyntax)"/>.
    /// </summary>
    public override SyntaxNode? VisitSwitchSection(SwitchSectionSyntax node)
    {
        var visited = (SwitchSectionSyntax)base.VisitSwitchSection(node)!;
        return visited.Statements.Any(s => s.HasAnnotation(SpliceAnnotation))
            ? visited.WithStatements(SyntaxFactory.List(Splice(visited.Statements)))
            : visited;
    }

    /// <summary>
    /// Replaces each block marked by <see cref="SpliceAnnotation"/> by its
    /// statements.
    /// </summary>
    private static IEnumerable<StatementSyntax> Splice(
        SyntaxList<StatementSyntax> statements)
    {
        foreach (var statement in statements)
        {
            if (!statement.HasAnnotation(SpliceAnnotation)
                || statement is not BlockSyntax block
                || block.Statements.Count == 0)
            {
                yield return statement;
                continue;
            }

            var inner = block.Statements;
            yield return inner[0].WithLeadingTrivia(
                block.GetLeadingTrivia().AddRange(inner[0].GetLeadingTrivia()));
            for (int i = 1; i < inner.Count - 1; ++i)
                yield return inner[i];
            if (inner.Count > 1)
            {
                yield return inner[^1].WithTrailingTrivia(
                    inner[^1].GetTrailingTrivia().AddRange(block.GetTrailingTrivia()));
            }
        }
    }

    /// <summary>
    /// Returns true if the given expression declares an expression variable
    /// (out variable, pattern variable or deconstruction), whose scope extends to
    /// the enclosing block of the statement.
    /// </summary>
    private static bool DeclaresVariables(ExpressionSyntax expression) =>
        expression.DescendantNodesAndSelf().Any(
            n => n is DeclarationExpressionSyntax or DeclarationPatternSyntax
                or RecursivePatternSyntax { Designation: not null }
                or ListPatternSyntax { Designation: not null }
                or VarPatternSyntax);

    /// <summary>
    /// Visits an argument and registers the delegate it passes under the keys
    /// of its target if it is passed to a delegate parameter captured by an
    /// inline kernel.
    /// </summary>
    public override SyntaxNode? VisitArgument(ArgumentSyntax node)
    {
        var visited = (ArgumentSyntax)base.VisitArgument(node)!;
        if (!_registrations.TryGetValue(node, out var registration))
            return visited;

        // KernelDelegates.Register<TDelegate>(..., "key") for each key
        var delegateType = SyntaxFactory.ParseTypeName(
            registration.DelegateType.ToDisplayString(
                SymbolDisplayFormat.FullyQualifiedFormat));
        var expression = visited.Expression.WithoutTrivia();
        foreach (var key in registration.Keys)
        {
            expression = SyntaxFactory.InvocationExpression(
                SyntaxFactory.MemberAccessExpression(
                    SyntaxKind.SimpleMemberAccessExpression,
                    SyntaxFactory.ParseExpression(
                        "global::ILGPU.Runtime.KernelDelegates"),
                    SyntaxFactory.GenericName(
                        SyntaxFactory.Identifier("Register"),
                        SyntaxFactory.TypeArgumentList(
                            SyntaxFactory.SingletonSeparatedList(delegateType)))),
                SyntaxFactory.ArgumentList(SyntaxFactory.SeparatedList(
                [
                    SyntaxFactory.Argument(expression),
                    SyntaxFactory.Argument(SyntaxFactory.LiteralExpression(
                        SyntaxKind.StringLiteralExpression,
                        SyntaxFactory.Literal(key))),
                ])));
        }
        return visited.WithExpression(
            expression.WithTriviaFrom(visited.Expression));
    }

    /// <summary>
    /// Rewrites a single kernel launch call site to call the generated
    /// <c>*_CompiledKernel.Launch</c> static method. Implicitly grouped launches
    /// are preceded by the locals of their stream and extent, and are returned in
    /// a block together with the given statements, if any. A non-empty suffix
    /// is appended to the names of the locals and marks the block to be spliced
    /// into the enclosing block. If <paramref name="mapLiftedKernels"/> is set,
    /// the code after the lifted kernels among these statements maps back to the
    /// line of the launch.
    /// </summary>
    private static StatementSyntax RewriteLaunchCall(
        ExpressionStatementSyntax originalStmt,
        KernelDescriptor kernel,
        List<StatementSyntax> statements,
        string suffix,
        bool mapLiftedKernels)
    {
        var launchInfo = kernel.LaunchInfo;
        string streamLocal = StreamLocal + suffix;
        string extentLocal = ExtentLocal + suffix;
        var lifted = suffix.Length > 0 ? statements.ToList() : [];
        if (lifted.Count > 0)
        {
            // Keep the lifted kernels in a block of their own, so that
            // their names cannot clash in the enclosing block
            statements.Clear();
            statements.Add(SyntaxFactory.Block(lifted));
        }

        // Build: KernelName_CompiledKernel.Launch[<T, ...>](stream, config, args...)
        SimpleNameSyntax launchName;
        if (kernel.DispatchTypeArguments is { } dispatchTypeArguments)
        {
            // Forward the launch site's type arguments, including those of the
            // kernel's containing types, to the dispatch stub's Launch method
            var typeArgs = new List<TypeSyntax>();
            // Fully qualified, so that names in the launch site's own namespace
            // cannot shadow them and no using directive is needed
            foreach (var ta in dispatchTypeArguments)
            {
                typeArgs.Add(SyntaxFactory.ParseTypeName(
                    ta.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)));
            }
            launchName = SyntaxFactory.GenericName(
                SyntaxFactory.Identifier("Launch"),
                SyntaxFactory.TypeArgumentList(
                    SyntaxFactory.SeparatedList(typeArgs)));
        }
        else
        {
            launchName = SyntaxFactory.IdentifierName("Launch");
        }
        var targetExpr = SyntaxFactory.MemberAccessExpression(
            SyntaxKind.SimpleMemberAccessExpression,
            SyntaxFactory.IdentifierName($"{kernel.KernelName}_CompiledKernel"),
            launchName);

        var arguments = new List<ArgumentSyntax>();

        // First arg: the stream expression. As the first token of the launch
        // statement it carries the statement's leading trivia (comments,
        // directives), which must not be repeated inside the argument list.
        var streamExpr = launchInfo.StreamExpression.WithoutTrivia();
        var extentOrConfig = launchInfo.ExtentOrConfig;

        // Implicitly grouped launches use the stream and the extent several
        // times. Bind them to locals in their original order, the extent with
        // the type of the launch parameter, which also converts tuples and
        // target-typed expressions to the index type.
        int localCount = 0;
        if (kernel.Variant != LaunchVariant.Grouped)
        {
            statements.Add(DeclareLocal(
                launchInfo.LaunchMethod.ContainingType,
                streamLocal,
                streamExpr));
            statements.Add(DeclareLocal(
                launchInfo.LaunchMethod.Parameters[0].Type,
                extentLocal,
                extentOrConfig.WithoutTrivia()));
            streamExpr = SyntaxFactory.IdentifierName(streamLocal);
            extentOrConfig = SyntaxFactory.IdentifierName(extentLocal);
            localCount = 2;
        }
        arguments.Add(SyntaxFactory.Argument(streamExpr));

        // Second arg: kernel config
        var configExpr = BuildConfigExpression(
            streamExpr,
            extentOrConfig,
            kernel.Variant);
        arguments.Add(SyntaxFactory.Argument(configExpr));

        // Third arg: userExtent (the actual number of data elements)
        var userExtentExpr = BuildUserExtentExpression(
            extentOrConfig,
            kernel.Variant);
        arguments.Add(SyntaxFactory.Argument(userExtentExpr));

        // For multi-dim launches, pass per-dimension sizes so the CPU
        // launcher can reconstruct Index2D/Index3D from linear indices.
        AddDimensionArguments(arguments, extentOrConfig, kernel.Variant);

        // Remaining args: kernel parameters (the captured args from the lambda)
        foreach (var param in kernel.Parameters)
        {
            arguments.Add(SyntaxFactory.Argument(param.SourceExpression));
        }

        var argList = SyntaxFactory.ArgumentList(
            SyntaxFactory.SeparatedList(arguments))
            .NormalizeWhitespace();

        var newInvocation = SyntaxFactory.InvocationExpression(targetExpr, argList);

        var launch = SyntaxFactory.ExpressionStatement(newInvocation)
            .WithSemicolonToken(originalStmt.SemicolonToken);
        if (statements.Count == 0)
        {
            return launch
                .WithLeadingTrivia(originalStmt.GetLeadingTrivia())
                .WithTrailingTrivia(originalStmt.GetTrailingTrivia());
        }

        // { locals; Launch(...); } on the line of the launch. Lifted kernels
        // keep their own lines.
        var space = SyntaxFactory.TriviaList(SyntaxFactory.Space);
        statements.Add(launch.WithoutTrivia());
        int liftedCount = statements.Count - localCount - 1;
        for (int i = liftedCount; i < statements.Count; ++i)
            statements[i] = statements[i].WithLeadingTrivia(space);

        // The lifted bodies map to their lambdas, so the statements after them
        // map back to the line of the launch, or, if the file of the launch has
        // a path that a directive cannot name, to their own lines of the
        // rewritten file: the lambda of a kernel may be in another file than
        // the launch
        if (liftedCount > 0 && mapLiftedKernels)
        {
            var directive = BuildLaunchLineDirective(originalStmt)
                ?? SyntaxFactory.ParseLeadingTrivia("\n#line default\n");
            for (int i = 1; i <= liftedCount; ++i)
            {
                statements[i] = statements[i].WithLeadingTrivia(
                    directive.AddRange(statements[i].GetLeadingTrivia()));
            }
        }
        var block = SyntaxFactory.Block(
                SyntaxFactory.Token(SyntaxKind.OpenBraceToken),
                SyntaxFactory.List(statements),
                SyntaxFactory.Token(space, SyntaxKind.CloseBraceToken, default))
            .WithLeadingTrivia(originalStmt.GetLeadingTrivia())
            .WithTrailingTrivia(originalStmt.GetTrailingTrivia());
        return suffix.Length > 0
            ? block.WithAdditionalAnnotations(SpliceAnnotation)
            : block;
    }

    /// <summary>
    /// Builds the declaration <c>type name = value;</c> of a local of the
    /// rewritten launch site.
    /// </summary>
    private static LocalDeclarationStatementSyntax DeclareLocal(
        ITypeSymbol type,
        string name,
        ExpressionSyntax value)
    {
        return SyntaxFactory.LocalDeclarationStatement(
            SyntaxFactory.VariableDeclaration(
                SyntaxFactory.ParseTypeName(
                    type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)),
                SyntaxFactory.SingletonSeparatedList(
                    SyntaxFactory.VariableDeclarator(SyntaxFactory.Identifier(name))
                        .WithInitializer(SyntaxFactory.EqualsValueClause(value)))))
            .NormalizeWhitespace();
    }

    /// <summary>
    /// Builds the trivia of a <c>#line</c> directive, on a line of its own,
    /// that maps the next line to the line of the given launch statement.
    /// </summary>
    /// <returns>
    /// The trivia, or null if the launch is not in a file that a directive can
    /// name.
    /// </returns>
    private static SyntaxTriviaList? BuildLaunchLineDirective(
        ExpressionStatementSyntax originalStmt)
    {
        var span = originalStmt.SyntaxTree.GetLineSpan(originalStmt.Span);
        if (!span.IsValid || !LineDirectivePaths.CanName(span.Path))
            return null;

        var eol = SyntaxFactory.EndOfLine("\n");
        return SyntaxFactory.TriviaList(
            eol,
            SyntaxFactory.Trivia(BuildLineDirective(
                span.StartLinePosition.Line + 1,
                span.Path)),
            eol);
    }

    /// <summary>
    /// Surrounds a rewritten statement with #line directives that map it, and
    /// the code following it, back to their original source locations. The
    /// rewritten statement may span fewer lines than the original, so the
    /// mapping is restored right after it. Directives must start a line of
    /// their own, so line breaks are inserted where the statement shares its
    /// lines with other code.
    /// </summary>
    private static TNode PrependLineDirective<TNode>(
        TNode rewritten,
        ExpressionStatementSyntax originalStmt)
        where TNode : StatementSyntax
    {
        var tree = originalStmt.SyntaxTree;
        var fullSpan = originalStmt.FullSpan;
        var startSpan = tree.GetLineSpan(new TextSpan(fullSpan.Start, 0));
        var endSpan = tree.GetLineSpan(originalStmt.Span);
        if (!startSpan.IsValid || !endSpan.IsValid)
            return rewritten;

        var originalFile = startSpan.Path;
        if (!LineDirectivePaths.CanName(originalFile))
            return rewritten;

        // The leading trivia starts the line it is on (1-based) unless the
        // previous token ends on the same line
        var eol = SyntaxFactory.EndOfLine("\n");
        var previous = originalStmt.GetFirstToken().GetPreviousToken();
        bool atLineStart = previous == default
            || previous.TrailingTrivia.Any(SyntaxKind.EndOfLineTrivia);
        var leading = SyntaxFactory.TriviaList(
            SyntaxFactory.Trivia(BuildLineDirective(
                startSpan.StartLinePosition.Line + 1,
                originalFile)),
            eol);
        if (!atLineStart)
            leading = leading.Insert(0, eol);
        leading = leading.AddRange(rewritten.GetLeadingTrivia());

        // The code after the statement continues on the line after the end of
        // the statement, or on its last line if the statement does not end it
        var trailing = rewritten.GetTrailingTrivia();
        int endLine = endSpan.EndLinePosition.Line + 1;
        if (trailing.Any(SyntaxKind.EndOfLineTrivia))
            ++endLine;
        else
            trailing = trailing.Add(eol);
        trailing = trailing
            .Add(SyntaxFactory.Trivia(BuildLineDirective(endLine, originalFile)))
            .Add(eol);

        return rewritten
            .WithLeadingTrivia(leading)
            .WithTrailingTrivia(trailing);
    }

    /// <summary>
    /// Adds a #line 1 "originalPath" directive at the top of a syntax tree
    /// so the entire rewritten file maps back to the original source, unless
    /// no directive can name the path.
    /// </summary>
    public static SyntaxTree AddTopOfFileLineDirective(
        SyntaxTree tree, string originalFilePath)
    {
        var root = tree.GetRoot();
        var firstToken = root.GetFirstToken();
        if (firstToken == default || !LineDirectivePaths.CanName(originalFilePath))
            return tree;

        var directive = BuildLineDirective(1, originalFilePath);
        var lineTrivia = SyntaxFactory.Trivia(directive);
        var eol = SyntaxFactory.EndOfLine("\n");

        var existingTrivia = firstToken.LeadingTrivia;
        var newTrivia = SyntaxFactory.TriviaList(lineTrivia, eol)
            .AddRange(existingTrivia);

        var newRoot = root.ReplaceToken(
            firstToken, firstToken.WithLeadingTrivia(newTrivia));

        return tree.WithRootAndOptions(newRoot, tree.Options);
    }

    /// <summary>
    /// Builds a #line N "file" directive with correct whitespace between tokens.
    /// </summary>
    private static LineDirectiveTriviaSyntax BuildLineDirective(
        int lineNumber, string filePath)
    {
        var space = SyntaxFactory.TriviaList(SyntaxFactory.Space);

        var lineToken = SyntaxFactory.Literal(
            space, lineNumber.ToString(), lineNumber, SyntaxFactory.TriviaList());

        var fileToken = SyntaxFactory.Literal(
            space, $"\"{filePath}\"", filePath, SyntaxFactory.TriviaList());

        return SyntaxFactory.LineDirectiveTrivia(lineToken, fileToken, isActive: true);
    }

    /// <summary>
    /// Builds the kernel config argument: passes the extent through
    /// <c>stream.ComputeKernelConfig(extent)</c> for auto-size variants,
    /// or passes a pre-built <c>KernelConfig</c> directly for grouped launches.
    /// </summary>
    private static ExpressionSyntax BuildConfigExpression(
        ExpressionSyntax streamExpr,
        ExpressionSyntax extentOrConfig,
        LaunchVariant variant)
    {
        // For grouped launches, the config is passed directly
        if (variant == LaunchVariant.Grouped)
            return extentOrConfig;

        // For multi-dimensional auto launches, flatten the extent to
        // a scalar before passing to ComputeKernelConfig(long)
        var scalarExtent = BuildThreadCount(extentOrConfig, variant)
            ?? extentOrConfig;

        // stream.ComputeKernelConfig(scalarExtent)
        return SyntaxFactory.InvocationExpression(
            SyntaxFactory.MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                streamExpr,
                SyntaxFactory.IdentifierName("ComputeKernelConfig")),
            SyntaxFactory.ArgumentList(
                SyntaxFactory.SingletonSeparatedList(
                    SyntaxFactory.Argument(scalarExtent))));
    }

    /// <summary>
    /// Builds the <c>userExtent</c> argument that passes the original number of
    /// data elements to the generated Launch method. For auto-size variants this
    /// is the user's extent cast to <c>long</c>. Grouped launches pass 0: their
    /// launchers take the launch geometry from the launch configuration after
    /// its automatic group size is resolved, which the call site cannot know.
    /// </summary>
    private static ExpressionSyntax BuildUserExtentExpression(
        ExpressionSyntax extentOrConfig,
        LaunchVariant variant)
    {
        return variant switch
        {
            // 1D auto: (long)(int)(extent) — cast through int to avoid
            // ambiguous Index1D → long conversion (implicit int vs explicit uint)
            LaunchVariant.Auto1D =>
                CastToLong(CastToInt(extentOrConfig)),

            // 1D long auto: (long)(extent) — already long/LongIndex1D
            LaunchVariant.AutoLong1D =>
                CastToLong(extentOrConfig),

            // Grouped: 0L, unused by grouped launchers
            LaunchVariant.Grouped =>
                SyntaxFactory.LiteralExpression(
                    SyntaxKind.NumericLiteralExpression,
                    SyntaxFactory.Literal(0L)),

            // 2D and 3D auto: GetLaunchThreadCount(extent.X, extent.Y [, extent.Z])
            _ => (ExpressionSyntax?)BuildThreadCount(extentOrConfig, variant)
                ?? CastToLong(extentOrConfig),
        };
    }

    /// <summary>
    /// Builds the number of threads
    /// <c>AcceleratorStream.GetLaunchThreadCount(extent.X, extent.Y)</c> of a 2D
    /// launch, or <c>GetLaunchThreadCount(extent.X, extent.Y, extent.Z)</c> of a 3D
    /// launch. The product of the dimensions of an <c>Index2D</c>, <c>Index3D</c>
    /// or of a long index may exceed the range of <c>long</c>, which the call
    /// rejects instead of wrapping around.
    /// Returns <see langword="null"/> for 1D and grouped launches.
    /// </summary>
    private static InvocationExpressionSyntax? BuildThreadCount(
        ExpressionSyntax extent,
        LaunchVariant variant)
    {
        int dimensions = variant switch
        {
            LaunchVariant.Auto2D or LaunchVariant.AutoLong2D
                or LaunchVariant.Auto2DStride or LaunchVariant.AutoLong2DStride => 2,
            LaunchVariant.Auto3D or LaunchVariant.AutoLong3D
                or LaunchVariant.Auto3DStride or LaunchVariant.AutoLong3DStride => 3,
            _ => 0,
        };
        if (dimensions == 0)
            return null;

        var arguments = new List<ArgumentSyntax>
        {
            SyntaxFactory.Argument(MemberAccess(extent, "X")),
            SyntaxFactory.Argument(MemberAccess(extent, "Y")),
        };
        if (dimensions == 3)
            arguments.Add(SyntaxFactory.Argument(MemberAccess(extent, "Z")));
        return SyntaxFactory.InvocationExpression(
            SyntaxFactory.ParseExpression(
                "global::ILGPU.Runtime.AcceleratorStream.GetLaunchThreadCount"),
            SyntaxFactory.ArgumentList(SyntaxFactory.SeparatedList(arguments)));
    }

    /// <summary>
    /// Wraps an expression in <c>(int)(...)</c>.
    /// </summary>
    private static CastExpressionSyntax CastToInt(ExpressionSyntax expr)
    {
        return SyntaxFactory.CastExpression(
            SyntaxFactory.PredefinedType(
                SyntaxFactory.Token(SyntaxKind.IntKeyword)),
            SyntaxFactory.ParenthesizedExpression(expr));
    }

    /// <summary>
    /// Wraps an expression in <c>(long)(...)</c>.
    /// </summary>
    private static CastExpressionSyntax CastToLong(ExpressionSyntax expr)
    {
        return SyntaxFactory.CastExpression(
            SyntaxFactory.PredefinedType(
                SyntaxFactory.Token(SyntaxKind.LongKeyword)),
            SyntaxFactory.ParenthesizedExpression(expr));
    }

    /// <summary>
    /// Adds per-dimension size arguments for multi-dimensional launch variants.
    /// For 2D: adds the long extents X and Y, for 3D X, Y and Z, each with a
    /// check that it is not negative. Long extents may exceed the range of int.
    /// </summary>
    private static void AddDimensionArguments(
        List<ArgumentSyntax> arguments,
        ExpressionSyntax extentOrConfig,
        LaunchVariant variant)
    {
        switch (variant)
        {
            case LaunchVariant.Auto2D or LaunchVariant.AutoLong2D
                or LaunchVariant.Auto2DStride or LaunchVariant.AutoLong2DStride:
                arguments.Add(GetLaunchDimension(extentOrConfig, "X"));
                arguments.Add(GetLaunchDimension(extentOrConfig, "Y"));
                break;

            case LaunchVariant.Auto3D or LaunchVariant.AutoLong3D
                or LaunchVariant.Auto3DStride or LaunchVariant.AutoLong3DStride:
                arguments.Add(GetLaunchDimension(extentOrConfig, "X"));
                arguments.Add(GetLaunchDimension(extentOrConfig, "Y"));
                arguments.Add(GetLaunchDimension(extentOrConfig, "Z"));
                break;
        }
    }

    /// <summary>
    /// Builds the argument <c>AcceleratorStream.GetLaunchDimension(extent.member)</c>,
    /// which rejects negative extents.
    /// </summary>
    private static ArgumentSyntax GetLaunchDimension(
        ExpressionSyntax extent,
        string member)
    {
        return SyntaxFactory.Argument(SyntaxFactory.InvocationExpression(
            SyntaxFactory.ParseExpression(
                "global::ILGPU.Runtime.AcceleratorStream.GetLaunchDimension"),
            SyntaxFactory.ArgumentList(SyntaxFactory.SingletonSeparatedList(
                SyntaxFactory.Argument(MemberAccess(extent, member))))));
    }

    /// <summary>
    /// Builds a member access expression: <c>expr.member</c>.
    /// </summary>
    private static MemberAccessExpressionSyntax MemberAccess(
        ExpressionSyntax expr, string member)
    {
        return SyntaxFactory.MemberAccessExpression(
            SyntaxKind.SimpleMemberAccessExpression,
            expr,
            SyntaxFactory.IdentifierName(member));
    }
}
