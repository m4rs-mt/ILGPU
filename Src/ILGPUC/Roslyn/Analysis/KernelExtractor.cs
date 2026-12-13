// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelExtractor.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
using ILGPUC.Backends;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;

namespace ILGPUC.Roslyn.Analysis;

/// <summary>
/// Extracts kernel descriptors from launch sites by analyzing
/// lambdas, method groups, and captured parameters.
/// </summary>
sealed class KernelExtractor(
    CSharpCompilation compilation,
    SemanticModelCache? models = null)
{
    /// <summary>
    /// Returns all diagnostics reported while extracting kernels.
    /// </summary>
    public List<KernelDiagnostic> Diagnostics { get; } = [];

    /// <summary>
    /// Extracts a <see cref="KernelDescriptor"/> from the given launch site by
    /// dispatching on the kernel argument syntax (lambda, simple lambda, or method group).
    /// Returns null if the kernel argument is not supported, which is reported.
    /// </summary>
    public KernelDescriptor? Extract(KernelLaunchInfo launchInfo)
    {
        var tree = launchInfo.Invocation.SyntaxTree;
        var model = models?[tree] ?? compilation.GetSemanticModel(tree);

        // Launches are replaced statement by statement, a launch nested in an
        // expression (e.g. an expression-bodied member) would remain unrewritten
        if (launchInfo.Invocation.Parent is not ExpressionStatementSyntax)
        {
            Diagnostics.Add(new KernelDiagnostic(
                KernelDiagnostic.LaunchNotStatementId,
                $"Kernel launch '{launchInfo.Invocation.Expression}' must be a " +
                $"statement of its own to be compiled. Use a block body " +
                $"instead of an expression body.",
                launchInfo.Invocation.GetLocation()));
        }

        return launchInfo.KernelArgument switch
        {
            ParenthesizedLambdaExpressionSyntax lambda =>
                ExtractFromLambda(model, lambda, launchInfo, Diagnostics),
            SimpleLambdaExpressionSyntax lambda =>
                ExtractFromSimpleLambda(model, lambda, launchInfo, Diagnostics),
            IdentifierNameSyntax or MemberAccessExpressionSyntax
                when model.GetSymbolInfo(launchInfo.KernelArgument).Symbol
                    is IMethodSymbol =>
                ExtractFromMethodGroup(
                    model,
                    (ExpressionSyntax)launchInfo.KernelArgument,
                    launchInfo,
                    Diagnostics),
            _ => ReportUnsupportedKernel(model, launchInfo),
        };
    }

    /// <summary>
    /// Reports a kernel argument that is neither a lambda expression nor a
    /// method group, such as an anonymous method, a delegate variable or a
    /// conditional expression. Its target is only known at runtime (or not
    /// supported), so no kernel can be compiled for it.
    /// </summary>
    private KernelDescriptor? ReportUnsupportedKernel(
        SemanticModel model,
        KernelLaunchInfo launchInfo)
    {
        const string PassDirectly =
            "Pass a lambda expression or a method group directly at the launch.";
        var argument = launchInfo.KernelArgument;
        var (description, hint) = argument switch
        {
            AnonymousMethodExpressionSyntax =>
                ("an anonymous method", "Write it as a lambda expression instead."),
            ConditionalExpressionSyntax =>
                ("a conditional expression",
                    "Launch each kernel in a branch of its own instead."),
            _ => model.GetSymbolInfo(argument).Symbol switch
            {
                ILocalSymbol local => ($"the delegate variable '{local.Name}'", PassDirectly),
                IParameterSymbol param =>
                    ($"the delegate parameter '{param.Name}'", PassDirectly),
                IFieldSymbol or IPropertySymbol =>
                    ($"the delegate stored in '{argument}'", PassDirectly),
                _ => ($"the expression '{argument}'", PassDirectly),
            },
        };
        Diagnostics.Add(new KernelDiagnostic(
            KernelDiagnostic.UnsupportedKernelArgumentId,
            $"The kernel passed to '{launchInfo.Invocation.Expression}' must be a " +
            $"lambda expression or a method group; {description} is not " +
            $"supported. {hint}",
            argument.GetLocation()));
        return null;
    }

    /// <summary>
    /// Handles a simple lambda (e.g., <c>_ =&gt; MainKernel(...)</c>):
    /// delegates to <see cref="CreateFromMethodCall"/> if the body is a direct
    /// call of a method without delegate parameters, otherwise falls back to
    /// <see cref="CreateFromInlineBody"/>.
    /// </summary>
    private static KernelDescriptor? ExtractFromSimpleLambda(
        SemanticModel model,
        SimpleLambdaExpressionSyntax lambda,
        KernelLaunchInfo launchInfo,
        List<KernelDiagnostic> diagnostics)
    {
        // Simple lambda: _ => MainKernel(a.View, b.View, c.View)
        // or: index => { output[index] = input[index] * scalar; }
        var body = lambda.Body;

        // Check if body is a single method invocation
        if (TryExtractMethodCall(model, body, out var methodSymbol,
                out var invocation)
            && !HasDelegateParameters(methodSymbol!)
            && !UsesLambdaParameter(
                model,
                lambda,
                invocation!.ArgumentList.Arguments))
        {
            return CreateFromMethodCall(
                model, methodSymbol!, invocation!, launchInfo, diagnostics);
        }

        // Inline kernel — extract captured variables
        return CreateFromInlineBody(model, lambda, body, launchInfo, diagnostics);
    }

    /// <summary>
    /// Handles a parenthesized lambda (e.g., <c>(index, x) =&gt; ...</c>):
    /// delegates to <see cref="CreateFromMethodCall"/> if the body is a direct
    /// call of a method without delegate parameters, otherwise falls back to
    /// <see cref="CreateFromInlineBody"/>.
    /// </summary>
    private static KernelDescriptor? ExtractFromLambda(
        SemanticModel model,
        ParenthesizedLambdaExpressionSyntax lambda,
        KernelLaunchInfo launchInfo,
        List<KernelDiagnostic> diagnostics)
    {
        var body = lambda.Body;

        if (TryExtractMethodCall(model, body, out var methodSymbol,
                out var invocation)
            && !HasDelegateParameters(methodSymbol!)
            && !UsesLambdaParameter(
                model,
                lambda,
                invocation!.ArgumentList.Arguments))
        {
            return CreateFromMethodCall(
                model, methodSymbol!, invocation!, launchInfo, diagnostics);
        }

        return CreateFromInlineBody(model, lambda, body, launchInfo, diagnostics);
    }

    /// <summary>
    /// Handles a method-group argument (e.g., <c>MyKernel</c> or <c>Obj.MyKernel</c>):
    /// derives parameters from the method's parameter list, skipping the first
    /// (thread-index) parameter.
    /// </summary>
    private static KernelDescriptor ExtractFromMethodGroup(
        SemanticModel model,
        ExpressionSyntax methodRef,
        KernelLaunchInfo launchInfo,
        List<KernelDiagnostic> diagnostics)
    {
        var symbolInfo = model.GetSymbolInfo(methodRef);
        if (symbolInfo.Symbol is not IMethodSymbol method)
        {
            throw new InvalidOperationException(
                $"Could not resolve method group: {methodRef}");
        }
        ValidateLocalFunctionKernel(model, method, diagnostics);

        // For method groups, parameters come from the method signature.
        // Skip the first parameter if it's an index type (Index1D,
        // LongIndex1D, Index2D, Index3D, KernelIndex) — these are
        // provided by the runtime, not captured from the call site.
        var parameters = ImmutableArray.CreateBuilder<CapturedParameterInfo>();
        foreach (var param in GetLaunchParameters(method))
        {
            var kind = Classify(param.Type);
            parameters.Add(new CapturedParameterInfo(
                Name: param.Name,
                SourceExpression: SyntaxFactory.IdentifierName(param.Name),
                Type: param.Type,
                Kind: kind));
        }

        return new KernelDescriptor(
            KernelName: method.Name,
            KernelMethod: method,
            KernelBody: null,
            Parameters: parameters.ToImmutable(),
            Variant: launchInfo.Variant,
            LaunchInfo: launchInfo);
    }

    /// <summary>
    /// Reports a local function used as a kernel that cannot be compiled as
    /// one: it captures variables of its enclosing method, which the compiler
    /// passes through a hidden closure parameter.
    /// </summary>
    private static void ValidateLocalFunctionKernel(
        SemanticModel model,
        IMethodSymbol method,
        List<KernelDiagnostic> diagnostics)
    {
        if (method.MethodKind != MethodKind.LocalFunction
            || method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax()
                is not LocalFunctionStatementSyntax syntax)
        {
            return;
        }

        var localModel = model.Compilation.GetSemanticModel(syntax.SyntaxTree);
        var operation = localModel.GetOperation(syntax);
        if (operation is null)
            return;

        var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var (symbol, reference) in EnumerateOuterReferences(operation, syntax))
        {
            // Captures of called local functions are captured by the kernel
            var callee = symbol as IMethodSymbol;
            var captured = callee is null
                ? symbol
                : FindLocalFunctionCapture(model.Compilation, callee);
            if (captured is null || !seen.Add(captured))
                continue;

            var through = callee is null
                ? ""
                : $" through the local function '{callee.Name}'";
            diagnostics.Add(new KernelDiagnostic(
                KernelDiagnostic.LocalFunctionCapturesId,
                $"Local function '{method.Name}' cannot be used as a kernel " +
                $"because it captures '{GetCaptureName(captured)}' from its " +
                $"enclosing scope{through}. Make it static and pass the value " +
                $"as a parameter instead.",
                reference.GetLocation()));
        }
    }

    /// <summary>
    /// Attempts to unwrap a lambda body to a single method-call invocation.
    /// Handles expression bodies, expression-statement bodies, and single-statement
    /// block bodies.
    /// </summary>
    /// <param name="model">
    /// The semantic model for the syntax tree containing the body.
    /// </param>
    /// <param name="body">The lambda body node to inspect.</param>
    /// <param name="method">The resolved method symbol if successful.</param>
    /// <param name="invocation">The invocation if successful.</param>
    /// <returns>
    /// <see langword="true"/> if the body is a direct method call and the symbol
    /// could be resolved; otherwise <see langword="false"/>.
    /// </returns>
    private static bool TryExtractMethodCall(
        SemanticModel model,
        SyntaxNode body,
        out IMethodSymbol? method,
        out InvocationExpressionSyntax? invocation)
    {
        method = null;

        // Unwrap block body with single expression statement
        invocation = body switch
        {
            InvocationExpressionSyntax inv => inv,
            ExpressionStatementSyntax { Expression: InvocationExpressionSyntax inv }
                => inv,
            BlockSyntax
            {
                Statements: [ExpressionStatementSyntax
                { Expression: InvocationExpressionSyntax inv }]
            } => inv,
            _ => null,
        };

        if (invocation == null)
            return false;

        var symbolInfo = model.GetSymbolInfo(invocation);
        if (symbolInfo.Symbol is not IMethodSymbol resolved)
            return false;

        method = resolved;
        return true;
    }

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="method"/> takes a
    /// delegate. Delegates cannot be kernel arguments, so a launch lambda
    /// calling such a method is lifted as an inline kernel instead: the
    /// compiler then binds lambdas and method groups passed at the call, and
    /// captured delegate parameters of the launching method are bound to the
    /// targets passed by its callers.
    /// </summary>
    private static bool HasDelegateParameters(IMethodSymbol method) =>
        method.Parameters.Any(p => p.Type.TypeKind == TypeKind.Delegate);

    /// <summary>
    /// Returns <see langword="true"/> if an argument of the single call in a
    /// launch lambda uses the parameter of the lambda, other than passing it
    /// unchanged as the first argument (e.g. <c>index.GroupIndex</c>). The
    /// arguments of a direct call are evaluated at the launch site, where the
    /// parameter does not exist, so such a lambda is lifted as an inline
    /// kernel instead.
    /// </summary>
    private static bool UsesLambdaParameter(
        SemanticModel model,
        LambdaExpressionSyntax lambda,
        SeparatedSyntaxList<ArgumentSyntax> arguments)
    {
        if (model.GetSymbolInfo(lambda).Symbol is not IMethodSymbol lambdaSymbol)
            return false;

        bool IsLambdaParameter(SyntaxNode node) =>
            node is IdentifierNameSyntax
            && model.GetSymbolInfo(node).Symbol is IParameterSymbol parameter
            && lambdaSymbol.Parameters.Contains(
                parameter,
                SymbolEqualityComparer.Default);

        for (int i = 0; i < arguments.Count; i++)
        {
            var expression = arguments[i].Expression;
            if (i == 0 && IsLambdaParameter(expression))
                continue;
            if (expression.DescendantNodesAndSelf().Any(IsLambdaParameter))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Returns the path of the first delegate field of the given value type,
    /// also in nested structs (e.g. <c>Inner.Op</c>), or null if it has none.
    /// Fields of views are not inspected.
    /// </summary>
    internal static string? FindDelegateField(
        ITypeSymbol type,
        HashSet<ITypeSymbol>? visited = null)
    {
        if (!type.IsValueType || IsViewType(type) || IsPrimitiveType(type))
            return null;
        visited ??= new(SymbolEqualityComparer.Default);
        if (!visited.Add(type))
            return null;

        foreach (var field in type.GetMembers().OfType<IFieldSymbol>())
        {
            if (field.IsStatic || field.IsConst)
                continue;
            var name = field.AssociatedSymbol?.Name ?? field.Name;
            if (field.Type.TypeKind == TypeKind.Delegate)
                return name;
            if (FindDelegateField(field.Type, visited) is { } nested)
                return $"{name}.{nested}";
        }
        return null;
    }

    /// <summary>
    /// Builds a <see cref="KernelDescriptor"/> for a kernel identified as a
    /// direct method call inside a lambda body. Parameters are derived from the
    /// arguments passed to that call, in the order of the kernel's parameters.
    /// </summary>
    /// <remarks>
    /// Arguments are bound to parameters through the invocation operation, so
    /// named arguments in any order and omitted optional arguments map to the
    /// right parameters. The first parameter is supplied by the runtime when the
    /// lambda forwards its own index parameter to it. Each captured parameter
    /// has the type of its kernel parameter, which an argument of another type
    /// converts to implicitly, such as an int literal passed to a float. Calls
    /// that cannot be bound to the kernel's parameters (e.g. through a
    /// <c>params</c> array) are reported and yield <see langword="null"/>.
    /// </remarks>
    private static KernelDescriptor? CreateFromMethodCall(
        SemanticModel model,
        IMethodSymbol method,
        InvocationExpressionSyntax invocation,
        KernelLaunchInfo launchInfo,
        List<KernelDiagnostic> diagnostics)
    {
        ValidateLocalFunctionKernel(model, method, diagnostics);
        var parameters = ImmutableArray.CreateBuilder<CapturedParameterInfo>();
        if (model.GetOperation(invocation) is not IInvocationOperation operation)
        {
            ReportUnsupportedKernelCall(
                diagnostics,
                invocation.GetLocation(),
                $"The call '{invocation}' cannot be bound to the parameters of " +
                $"kernel '{method.Name}'.");
            return null;
        }

        foreach (var argument in operation.Arguments
            .OrderBy(a => a.Parameter?.Ordinal ?? int.MaxValue))
        {
            var location = argument.Syntax.GetLocation();
            if (argument.Parameter is not { } parameter)
            {
                ReportUnsupportedKernelCall(
                    diagnostics,
                    location,
                    $"An argument of the call '{invocation}' cannot be bound to " +
                    $"a parameter of kernel '{method.Name}'.");
                return null;
            }

            // The lambda's own index parameter is supplied by the runtime, but it
            // cannot be passed by reference either
            if (parameter.Ordinal == 0 &&
                argument.ArgumentKind == ArgumentKind.Explicit &&
                IsLambdaParameterReference(argument.Value, launchInfo))
            {
                if (FindUnsupportedParameter(method, parameter) is { } unsupportedIndex)
                {
                    var indexExpression = argument.Syntax is ArgumentSyntax indexSyntax
                        ? indexSyntax.Expression
                        : argument.Syntax;
                    diagnostics.Add(new KernelDiagnostic(
                        KernelDiagnostic.UnsupportedArgumentId,
                        unsupportedIndex,
                        indexExpression.GetLocation()));
                }
                continue;
            }

            ExpressionSyntax sourceExpression;
            ITypeSymbol type;
            switch (argument.ArgumentKind)
            {
                case ArgumentKind.Explicit:
                    sourceExpression = argument.Syntax is ArgumentSyntax syntax
                        ? syntax.Expression
                        : (ExpressionSyntax)argument.Syntax;
                    // The launcher takes the type of the parameter, not that of
                    // the argument, so the argument converts to it at the launch
                    // as it does in the call of the kernel
                    type = parameter.Type;
                    break;
                case ArgumentKind.DefaultValue:
                    sourceExpression = CreateDefaultValueExpression(parameter);
                    type = parameter.Type;
                    break;
                default:
                    ReportUnsupportedKernelCall(
                        diagnostics,
                        location,
                        $"The argument for parameter '{parameter.Name}' of kernel " +
                        $"'{method.Name}' is passed as {argument.ArgumentKind}, " +
                        $"which is not supported. Pass an explicit argument, " +
                        $"e.g. an array instead of the elements of a params " +
                        $"parameter.");
                    return null;
            }

            if (FindUnsupportedArgument(
                $"{sourceExpression}",
                parameter.Type) is { } message)
            {
                diagnostics.Add(new KernelDiagnostic(
                    KernelDiagnostic.UnsupportedArgumentId,
                    message,
                    sourceExpression.GetLocation()));
            }

            if (FindUnsupportedParameter(method, parameter) is { } unsupported)
            {
                var unsupportedLocation = argument.ArgumentKind == ArgumentKind.Explicit
                    ? sourceExpression.GetLocation()
                    : invocation.GetLocation();
                diagnostics.Add(new KernelDiagnostic(
                    KernelDiagnostic.UnsupportedArgumentId,
                    unsupported,
                    unsupportedLocation));
            }

            parameters.Add(new CapturedParameterInfo(
                Name: parameter.Name,
                SourceExpression: sourceExpression,
                Type: type,
                Kind: Classify(type)));
        }

        return new KernelDescriptor(
            KernelName: method.Name,
            KernelMethod: method,
            KernelBody: null,
            Parameters: parameters.ToImmutable(),
            Variant: launchInfo.Variant,
            LaunchInfo: launchInfo);
    }

    /// <summary>
    /// Reports a kernel call whose arguments cannot be turned into kernel
    /// parameters.
    /// </summary>
    private static void ReportUnsupportedKernelCall(
        List<KernelDiagnostic> diagnostics,
        Location location,
        string message) =>
        diagnostics.Add(new KernelDiagnostic(
            KernelDiagnostic.UnsupportedKernelCallId,
            message,
            location));

    /// <summary>
    /// Returns the message for a parameter of a kernel method called by a launch
    /// lambda that no launcher can pass, or null if it can be passed: launchers
    /// copy each argument by value, so parameters passed by reference
    /// (<c>ref</c>, <c>out</c>, <c>in</c>, <c>ref readonly</c>) and
    /// <see cref="Nullable{T}"/> parameters or fields, whose fields launchers
    /// cannot access, are not supported.
    /// </summary>
    private static string? FindUnsupportedParameter(
        IMethodSymbol method,
        IParameterSymbol parameter)
    {
        var name = $"Kernel parameter '{parameter.Name}' of '{method.Name}'";
        string? modifier = parameter.RefKind switch
        {
            RefKind.None => null,
            RefKind.Ref => "ref",
            RefKind.Out => "out",
            RefKind.In => "in",
            _ => "ref readonly",
        };
        if (modifier is not null)
        {
            return $"{name} is declared '{modifier}', which cannot be passed to a " +
                $"kernel: kernel arguments are copied by value. Declare it without " +
                $"'{modifier}', and write results to a view.";
        }
        return FindNullableParameter(method.Name, parameter.Name, parameter.Type);
    }

    /// <summary>
    /// Returns the message for a parameter of a kernel method of type
    /// <paramref name="type"/> that is a <see cref="Nullable{T}"/> or has one as
    /// a field, also in nested structs, or null if it has none. Launchers cannot
    /// access the fields of <see cref="Nullable{T}"/>.
    /// </summary>
    /// <param name="kernel">The name of the kernel method.</param>
    /// <param name="parameter">The name of the parameter.</param>
    /// <param name="type">The type of the parameter.</param>
    /// <param name="instantiation">
    /// Names the type arguments of the kernel if the launch site does not show
    /// them, e.g. <c>" with type arguments &lt;int?&gt;"</c>.
    /// </param>
    internal static string? FindNullableParameter(
        string kernel,
        string parameter,
        ITypeSymbol type,
        string instantiation = "")
    {
        var name = $"Kernel parameter '{parameter}' of '{kernel}'{instantiation}";
        if (IsNullableType(type))
        {
            return $"{name} has the nullable type '{type}', which cannot " +
                $"be passed to a kernel. Pass the value and a separate flag that " +
                $"tells whether it is set instead.";
        }
        if (FindNullableField(type) is { } field)
        {
            return $"{name} has the type '{type}', whose field '{field.Path}' " +
                $"has the nullable type '{field.Type}', which cannot be passed to " +
                $"a kernel. Store the value and a separate flag that tells whether " +
                $"it is set instead.";
        }
        return null;
    }

    /// <summary>
    /// Returns the message for a variable of type <paramref name="type"/>
    /// captured by an inline kernel that is a <see cref="Nullable{T}"/> or has
    /// one as a field, also in nested structs, or null if it has none.
    /// </summary>
    /// <param name="capture">The name of the captured variable.</param>
    /// <param name="type">The type of the captured variable.</param>
    /// <param name="instantiation">
    /// Names the type arguments of the kernel if the launch site does not show
    /// them, e.g. <c>" with type arguments &lt;int?&gt;"</c>.
    /// </param>
    internal static string? FindNullableCapture(
        string capture,
        ITypeSymbol type,
        string instantiation = "")
    {
        var kernel = $"Inline kernel{instantiation}";
        if (IsNullableType(type))
        {
            return $"{kernel} captures '{capture}' of nullable type '{type}', " +
                $"which cannot be passed to a kernel. Capture the value and a " +
                $"separate flag that tells whether it is set instead.";
        }
        if (FindNullableField(type) is { } field)
        {
            return $"{kernel} captures '{capture}' of type '{type}', whose field " +
                $"'{field.Path}' has the nullable type '{field.Type}', which cannot " +
                $"be passed to a kernel. Store the value and a separate flag that " +
                $"tells whether it is set instead.";
        }
        return null;
    }

    /// <summary>
    /// The advice of the messages about delegates that cannot be passed to a
    /// kernel, which continues "Pass " or "; pass ".
    /// </summary>
    internal const string DelegateAdvice =
        "a lambda expression or a static method directly at the call inside the " +
        "kernel, or use a generic struct implementing an interface instead.";

    /// <summary>
    /// Returns the message for an argument passed to a kernel method by a launch
    /// lambda whose parameter has the type <paramref name="type"/>, if launchers
    /// cannot pass it: a reference type (a class, a string, an array or an
    /// interface), or a struct with a delegate field or a field of a reference
    /// type, also in nested structs. Returns null if it can be passed. Delegates
    /// are not reported: a launch site that shows them lifts the call into an
    /// inline kernel, which binds them.
    /// </summary>
    /// <param name="argument">The argument at the launch site.</param>
    /// <param name="type">The type of the parameter.</param>
    /// <param name="kernel">
    /// Names the kernel and its type arguments if the launch site does not show
    /// them, e.g. <c>" of 'Kernel' with type arguments &lt;Func&lt;int&gt;&gt;"</c>.
    /// </param>
    internal static string? FindUnsupportedArgument(
        string argument,
        ITypeSymbol type,
        string kernel = "")
    {
        if (type.IsReferenceType && type.TypeKind != TypeKind.Delegate)
        {
            return $"Kernel argument '{argument}'{kernel} has the reference type " +
                $"'{type}', which cannot be passed to a kernel. Pass a view or a " +
                $"value type instead.";
        }
        var name = kernel.Length > 0
            ? $"Kernel argument '{argument}'{kernel} has the type '{type}' with"
            : $"Kernel argument '{argument}' of type '{type}' has";
        if (FindDelegateField(type) is { } field)
        {
            return $"{name} the delegate field '{field}'. Delegates cannot be " +
                $"kernel arguments; pass the other fields separately and the " +
                $"delegate as a delegate parameter of the kernel method.";
        }
        if (FindReferenceField(type) is { } reference)
        {
            return $"{name} the field '{reference.Path}' of reference type " +
                $"'{reference.Type}', which cannot be passed to a kernel. Pass the " +
                $"other fields separately instead.";
        }
        return null;
    }

    /// <summary>
    /// Returns the message for a variable of type <paramref name="type"/>
    /// captured by an inline kernel that cannot be passed to a kernel, other
    /// than a delegate: a ref struct, a reference type (except buffers, which
    /// are passed as their views, if <paramref name="lowersBuffers"/> is set), a
    /// <see cref="Nullable{T}"/> or a struct with a nullable or a delegate
    /// field or a field of a reference type. Returns null if it can be passed.
    /// </summary>
    /// <param name="capture">The name of the captured variable.</param>
    /// <param name="type">The type of the captured variable.</param>
    /// <param name="instantiation">
    /// Names the type arguments of the kernel if the launch site does not show
    /// them, e.g. <c>" with type arguments &lt;string&gt;"</c>.
    /// </param>
    /// <param name="lowersBuffers">
    /// True if a captured buffer is passed as its view, which needs the buffer
    /// type at the launch site.
    /// </param>
    internal static string? FindUnsupportedCapture(
        string capture,
        ITypeSymbol type,
        string instantiation = "",
        bool lowersBuffers = true)
    {
        var kernel = $"Inline kernel{instantiation}";
        if (type.IsRefLikeType)
        {
            return $"{kernel} captures '{capture}' of ref struct type '{type}', " +
                $"which cannot be passed to a kernel.";
        }
        if (type.TypeKind != TypeKind.Delegate
            && type.IsReferenceType
            && !(lowersBuffers && TryGetBufferViewType(type, out _)))
        {
            return $"{kernel} captures '{capture}' of reference type '{type}', " +
                $"which cannot be passed to a kernel. Capture a view or a value " +
                $"type instead.";
        }
        if (FindNullableCapture(capture, type, instantiation) is { } nullable)
            return nullable;
        if (FindDelegateField(type) is { } delegateField)
        {
            return $"{kernel} captures '{capture}' of type '{type}', whose field " +
                $"'{delegateField}' is a delegate. Delegates cannot be kernel " +
                $"arguments; capture the other fields separately and pass the " +
                $"delegate as a parameter of the launching method.";
        }
        if (FindReferenceField(type) is { } reference)
        {
            return $"{kernel} captures '{capture}' of type '{type}', whose field " +
                $"'{reference.Path}' has the reference type '{reference.Type}', " +
                $"which cannot be passed to a kernel. Capture the other fields " +
                $"separately instead.";
        }
        return null;
    }

    /// <summary>
    /// Returns the path and type of the first field of the given value type
    /// that has a reference type other than a delegate (which
    /// <see cref="FindDelegateField"/> finds), also in nested structs (e.g.
    /// <c>Inner.Name</c>), or null if it has none. Fields of views are not
    /// inspected.
    /// </summary>
    private static (string Path, ITypeSymbol Type)? FindReferenceField(
        ITypeSymbol type,
        HashSet<ITypeSymbol>? visited = null)
    {
        if (!type.IsValueType || IsViewType(type) || IsPrimitiveType(type))
            return null;
        visited ??= new(SymbolEqualityComparer.Default);
        if (!visited.Add(type))
            return null;

        foreach (var field in type.GetMembers().OfType<IFieldSymbol>())
        {
            if (field.IsStatic || field.IsConst)
                continue;
            var name = field.AssociatedSymbol?.Name ?? field.Name;
            if (field.Type.IsReferenceType && field.Type.TypeKind != TypeKind.Delegate)
                return (name, field.Type);
            if (FindReferenceField(field.Type, visited) is { } nested)
                return ($"{name}.{nested.Path}", nested.Type);
        }
        return null;
    }

    /// <summary>
    /// Returns true if <paramref name="type"/> is a <see cref="Nullable{T}"/>.
    /// </summary>
    private static bool IsNullableType(ITypeSymbol type) =>
        type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;

    /// <summary>
    /// Returns the path and type of the first <see cref="Nullable{T}"/> field of
    /// the given value type, also in nested structs (e.g. <c>Inner.Value</c>),
    /// or null if it has none. Fields of views are not inspected.
    /// </summary>
    private static (string Path, ITypeSymbol Type)? FindNullableField(
        ITypeSymbol type,
        HashSet<ITypeSymbol>? visited = null)
    {
        if (!type.IsValueType || IsViewType(type) || IsPrimitiveType(type))
            return null;
        visited ??= new(SymbolEqualityComparer.Default);
        if (!visited.Add(type))
            return null;

        foreach (var field in type.GetMembers().OfType<IFieldSymbol>())
        {
            if (field.IsStatic || field.IsConst)
                continue;
            var name = field.AssociatedSymbol?.Name ?? field.Name;
            if (IsNullableType(field.Type))
                return (name, field.Type);
            if (FindNullableField(field.Type, visited) is { } nested)
                return ($"{name}.{nested.Path}", nested.Type);
        }
        return null;
    }

    /// <summary>
    /// Returns true if <paramref name="value"/> refers to a parameter of the
    /// launch site's lambda, possibly through an implicit conversion.
    /// </summary>
    private static bool IsLambdaParameterReference(
        IOperation value,
        KernelLaunchInfo launchInfo)
    {
        while (value is IConversionOperation { IsImplicit: true } conversion)
            value = conversion.Operand;
        return value is IParameterReferenceOperation reference &&
            IsLambdaParameterName(launchInfo, reference.Parameter.Name);
    }

    /// <summary>
    /// Creates an expression for the default value of an optional parameter.
    /// </summary>
    private static ExpressionSyntax CreateDefaultValueExpression(
        IParameterSymbol parameter)
    {
        var typeName = parameter.Type.ToDisplayString(
            SymbolDisplayFormat.FullyQualifiedFormat);
        if (!parameter.HasExplicitDefaultValue || parameter.ExplicitDefaultValue is null)
            return SyntaxFactory.ParseExpression($"default({typeName})");

        var literal = SymbolDisplay.FormatPrimitive(
            parameter.ExplicitDefaultValue,
            quoteStrings: true,
            useHexadecimalNumbers: false);
        return SyntaxFactory.ParseExpression($"({typeName})({literal})");
    }

    /// <summary>
    /// Builds a <see cref="KernelDescriptor"/> for an inline lambda kernel.
    /// Every variable of the enclosing method that the lambda uses becomes a
    /// kernel parameter, and the lambda body is lifted into a static local
    /// function next to the launch site taking the index and those values.
    /// Captures that cannot be passed to a kernel are reported as diagnostics.
    /// </summary>
    private static KernelDescriptor CreateFromInlineBody(
        SemanticModel model,
        LambdaExpressionSyntax lambda,
        SyntaxNode body,
        KernelLaunchInfo launchInfo,
        List<KernelDiagnostic> diagnostics)
    {
        var lambdaSymbol = model.GetSymbolInfo(lambda).Symbol as IMethodSymbol;
        var operation = model.GetOperation(lambda);
        var kernelName = GetInlineKernelName(lambda);
        var parameters = ImmutableArray.CreateBuilder<CapturedParameterInfo>();
        var delegateCaptures = ImmutableArray.CreateBuilder<DelegateCapture>();
        var bufferViewAccesses = new Dictionary<SyntaxNode, string>();

        bool isValid = lambdaSymbol is { Parameters.Length: 1 } && operation is not null;
        bool callsLocalFunctions = false;
        if (isValid)
        {
            isValid &= ValidateInstanceUses(
                lambda, lambdaSymbol!, operation!, diagnostics);
            isValid &= ValidateLocalFunctionUses(
                model.Compilation,
                lambda,
                operation!,
                diagnostics,
                out callsLocalFunctions);
        }

        var dataFlow = model.AnalyzeDataFlow(lambda);
        var written = dataFlow is { Succeeded: true }
            ? new HashSet<ISymbol>(dataFlow.WrittenInside, SymbolEqualityComparer.Default)
            : new HashSet<ISymbol>(SymbolEqualityComparer.Default);

        foreach (var (captured, reference) in CollectCaptures(lambda, operation))
        {
            var type = captured switch
            {
                ILocalSymbol local => local.Type,
                IParameterSymbol param => param.Type,
                _ => null,
            };
            if (type is null)
                continue;

            if (!ValidateCapture(
                model.Compilation,
                lambda,
                captured,
                type,
                reference,
                written,
                diagnostics))
            {
                isValid = false;
                continue;
            }

            // Delegate parameters of the launching method are bound to the
            // targets passed by its callers, one kernel for each target
            if (type.TypeKind == TypeKind.Delegate)
            {
                if (!ValidateDelegateCaptureContext(
                    lambdaSymbol,
                    (IParameterSymbol)captured,
                    reference,
                    diagnostics))
                {
                    isValid = false;
                    continue;
                }
                delegateCaptures.Add(new DelegateCapture(
                    parameters.Count,
                    (IParameterSymbol)captured,
                    reference));
            }

            // If the captured variable is a MemoryBuffer, lower it to its
            // .View (ArrayView) — buffers are reference types that cannot be
            // kernel parameters, but their views can.
            var name = captured.Name;
            ExpressionSyntax sourceExpr;
            ITypeSymbol effectiveType;
            if (TryGetBufferViewType(type, out var viewType))
            {
                sourceExpr = SyntaxFactory.MemberAccessExpression(
                    SyntaxKind.SimpleMemberAccessExpression,
                    SyntaxFactory.IdentifierName(CreateIdentifier(name)),
                    SyntaxFactory.IdentifierName("View"));
                effectiveType = viewType!;
                foreach (var access in FindViewAccesses(operation!, captured))
                    bufferViewAccesses[access] = name;
            }
            else
            {
                sourceExpr = SyntaxFactory.IdentifierName(CreateIdentifier(name));
                effectiveType = type;
            }

            var kind = Classify(effectiveType);
            parameters.Add(new CapturedParameterInfo(
                Name: captured.Name,
                SourceExpression: sourceExpr,
                Type: effectiveType,
                Kind: kind));
        }

        var liftedKernel = isValid
            ? LiftInlineKernel(
                lambda,
                lambdaSymbol!,
                kernelName,
                parameters,
                bufferViewAccesses,
                isStatic: !callsLocalFunctions)
            : null;

        return new KernelDescriptor(
            KernelName: kernelName,
            KernelMethod: null,
            KernelBody: body,
            Parameters: parameters.ToImmutable(),
            Variant: launchInfo.Variant,
            LaunchInfo: launchInfo,
            LiftedKernel: liftedKernel,
            DelegateCaptures: delegateCaptures.Count > 0
                ? delegateCaptures.ToImmutable()
                : null,
            InlineKernelSymbol: lambdaSymbol);
    }

    /// <summary>
    /// Reports an inline kernel capturing a delegate parameter that is declared
    /// inside a generic method or type. Its kernels are bound to the targets
    /// passed by the callers of the launching method, which are not compiled
    /// for each instantiation of the generic code.
    /// </summary>
    private static bool ValidateDelegateCaptureContext(
        IMethodSymbol? lambdaSymbol,
        IParameterSymbol parameter,
        SyntaxNode reference,
        List<KernelDiagnostic> diagnostics)
    {
        if (DelegateTargetDiscoverer.FindGenericContainer(
            lambdaSymbol?.ContainingSymbol) is not { } generic)
        {
            return true;
        }

        var method = DelegateTargetDiscoverer.GetDisplayName(
            (IMethodSymbol)parameter.ContainingSymbol);
        diagnostics.Add(new KernelDiagnostic(
            KernelDiagnostic.GenericContextId,
            $"Inline kernel captures the delegate parameter '{parameter.Name}' " +
            $"of '{method}', but it is declared inside the generic " +
            $"{(generic is IMethodSymbol ? "method" : "type")} " +
            $"'{generic.ToDisplayString()}', so it cannot be bound to the " +
            $"delegates passed by the callers. Launch it from a non-generic " +
            $"method, or pass the operation as a generic struct implementing " +
            $"an interface.",
            reference.GetLocation()));
        return false;
    }

    /// <summary>
    /// Returns the name of an inline kernel, derived from the file and the
    /// position of its lambda (e.g. <c>InlineKernel_Program_L12_C31</c>).
    /// </summary>
    private static string GetInlineKernelName(LambdaExpressionSyntax lambda)
    {
        var span = lambda.GetLocation().GetLineSpan();
        var position = span.StartLinePosition;
        var file = new string(Path.GetFileNameWithoutExtension(span.Path ?? "")
            .Select(c => char.IsLetterOrDigit(c) ? c : '_')
            .ToArray());
        var prefix = file.Length > 0 ? $"InlineKernel_{file}" : "InlineKernel";
        return $"{prefix}_L{position.Line + 1}_C{position.Character + 1}";
    }

    /// <summary>
    /// Returns every variable of the enclosing scopes that the given lambda
    /// (or a function nested in it) refers to, in source order, together with
    /// its first reference. Constants are not captures and are skipped.
    /// </summary>
    private static List<(ISymbol Symbol, SyntaxNode Reference)> CollectCaptures(
        LambdaExpressionSyntax lambda,
        IOperation? operation)
    {
        var captures = new List<(ISymbol, SyntaxNode)>();
        if (operation is null)
            return captures;

        var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var (symbol, reference) in EnumerateOuterReferences(operation, lambda))
        {
            if (symbol is ILocalSymbol or IParameterSymbol && seen.Add(symbol))
                captures.Add((symbol, reference));
        }
        return captures;
    }

    /// <summary>
    /// Returns the references of <paramref name="operation"/> to symbols declared
    /// outside of <paramref name="scope"/> in source order: non-constant locals
    /// and parameters, the enclosing instance (as its type), and non-static
    /// local functions, which may capture variables themselves.
    /// </summary>
    internal static IEnumerable<(ISymbol Symbol, SyntaxNode Reference)>
        EnumerateOuterReferences(IOperation operation, SyntaxNode scope)
    {
        foreach (var op in operation.Descendants().OrderBy(o => o.Syntax.SpanStart))
        {
            ISymbol? symbol = op switch
            {
                ILocalReferenceOperation { Local.IsConst: false } local => local.Local,
                IParameterReferenceOperation param => param.Parameter,
                IInstanceReferenceOperation
                {
                    ReferenceKind: InstanceReferenceKind.ContainingTypeInstance,
                } instance => instance.Type,
                IInvocationOperation invocation =>
                    AsNonStaticLocalFunction(invocation.TargetMethod),
                IMethodReferenceOperation reference =>
                    AsNonStaticLocalFunction(reference.Method),
                _ => null,
            };
            if (symbol is null
                || symbol is not ITypeSymbol && IsDeclaredInside(symbol, scope))
            {
                continue;
            }
            yield return (symbol, op.Syntax);
        }
    }

    /// <summary>
    /// Returns the definition of <paramref name="method"/> if it is a local
    /// function that is not declared <see langword="static"/>.
    /// </summary>
    private static IMethodSymbol? AsNonStaticLocalFunction(IMethodSymbol method) =>
        method.OriginalDefinition is
        {
            MethodKind: MethodKind.LocalFunction,
            IsStatic: false,
        } definition
            ? definition
            : null;

    /// <summary>
    /// Returns the first variable of an enclosing scope, or the type of the
    /// enclosing instance, that the given non-static local function uses,
    /// directly or through the local functions it calls. Returns
    /// <see langword="null"/> if the local function captures nothing.
    /// </summary>
    internal static ISymbol? FindLocalFunctionCapture(
        Compilation compilation,
        IMethodSymbol function,
        HashSet<ISymbol>? visited = null)
    {
        visited ??= new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        if (!visited.Add(function)
            || function.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax()
                is not LocalFunctionStatementSyntax syntax
            || compilation.GetSemanticModel(syntax.SyntaxTree).GetOperation(syntax)
                is not { } operation)
        {
            return null;
        }

        foreach (var (symbol, _) in EnumerateOuterReferences(operation, syntax))
        {
            var captured = symbol is IMethodSymbol callee
                ? FindLocalFunctionCapture(compilation, callee, visited)
                : symbol;
            if (captured is not null)
                return captured;
        }
        return null;
    }

    /// <summary>
    /// Returns the name of a captured symbol for diagnostics, which is
    /// <c>this</c> for the enclosing instance.
    /// </summary>
    internal static string GetCaptureName(ISymbol captured) =>
        captured is ITypeSymbol ? "this" : captured.Name;

    /// <summary>
    /// Reports the non-static local functions of the enclosing scopes called by
    /// an inline kernel that capture variables: the lifted kernel cannot pass
    /// them on. Non-capturing ones can be called, but only from a lifted
    /// kernel that is not declared static itself.
    /// </summary>
    private static bool ValidateLocalFunctionUses(
        Compilation compilation,
        LambdaExpressionSyntax lambda,
        IOperation operation,
        List<KernelDiagnostic> diagnostics,
        out bool callsLocalFunctions)
    {
        callsLocalFunctions = false;
        bool isValid = true;
        var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var (symbol, reference) in EnumerateOuterReferences(operation, lambda))
        {
            if (symbol is not IMethodSymbol function || !seen.Add(function))
                continue;

            callsLocalFunctions = true;
            if (FindLocalFunctionCapture(compilation, function) is not { } captured)
                continue;

            diagnostics.Add(new KernelDiagnostic(
                KernelDiagnostic.LocalFunctionCapturesId,
                $"Inline kernel calls the local function '{function.Name}', which " +
                $"captures '{GetCaptureName(captured)}' from its enclosing scope. " +
                $"Make it static and pass the value as a parameter instead.",
                reference.GetLocation()));
            isValid = false;
        }
        return isValid;
    }

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="symbol"/> is declared
    /// within <paramref name="node"/> (a parameter or local of the function
    /// itself or of a function nested in it).
    /// </summary>
    private static bool IsDeclaredInside(ISymbol symbol, SyntaxNode node) =>
        symbol.DeclaringSyntaxReferences.Any(r =>
            r.SyntaxTree == node.SyntaxTree && node.Span.Contains(r.Span));

    /// <summary>
    /// Reports every use of the enclosing instance (<c>this</c>, <c>base</c>,
    /// or an instance member accessed through them) inside an inline kernel.
    /// </summary>
    private static bool ValidateInstanceUses(
        LambdaExpressionSyntax lambda,
        IMethodSymbol lambdaSymbol,
        IOperation operation,
        List<KernelDiagnostic> diagnostics)
    {
        bool isValid = true;
        foreach (var op in operation.Descendants())
        {
            if (op is not IInstanceReferenceOperation
                {
                    ReferenceKind: InstanceReferenceKind.ContainingTypeInstance,
                } instance)
            {
                continue;
            }

            // Report the member access instead of its implicit receiver
            var syntax = instance.IsImplicit && instance.Parent is not null
                ? instance.Parent.Syntax
                : instance.Syntax;
            diagnostics.Add(new KernelDiagnostic(
                KernelDiagnostic.CapturesThisId,
                $"Inline kernel uses the enclosing instance in '{syntax}'. " +
                $"Kernels cannot capture 'this'; copy the value into a local " +
                $"variable before the launch.",
                syntax.GetLocation()));
            isValid = false;
        }

        // Primary-constructor parameters used outside of the constructor are
        // stored on the instance as well
        foreach (var (captured, reference) in CollectCaptures(lambda, operation))
        {
            if (captured is IParameterSymbol param
                && param.ContainingSymbol is IMethodSymbol
                {
                    MethodKind: MethodKind.Constructor,
                } constructor
                && !IsContainedIn(lambdaSymbol, constructor))
            {
                diagnostics.Add(new KernelDiagnostic(
                    KernelDiagnostic.CapturesThisId,
                    $"Inline kernel uses the primary constructor parameter " +
                    $"'{param.Name}', which is stored in the enclosing " +
                    $"instance. Kernels cannot capture 'this'; copy the value " +
                    $"into a local variable before the launch.",
                    reference.GetLocation()));
                isValid = false;
            }
        }
        return isValid;
    }

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="container"/> is one of
    /// the symbols containing <paramref name="symbol"/>.
    /// </summary>
    private static bool IsContainedIn(ISymbol symbol, ISymbol container)
    {
        for (var current = symbol.ContainingSymbol; current is not null;
            current = current.ContainingSymbol)
        {
            if (SymbolEqualityComparer.Default.Equals(current, container))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Validates a single captured variable of an inline kernel: it must not
    /// be assigned inside the kernel and its type must be passable as a kernel
    /// argument (a value type that neither is nor has a field of type
    /// <see cref="Nullable{T}"/>, or a buffer that is lowered to its view), or it
    /// must be a delegate parameter of the launching method that is bound to
    /// the targets its callers pass.
    /// </summary>
    private static bool ValidateCapture(
        Compilation compilation,
        LambdaExpressionSyntax lambda,
        ISymbol captured,
        ITypeSymbol type,
        SyntaxNode reference,
        HashSet<ISymbol> written,
        List<KernelDiagnostic> diagnostics)
    {
        var location = reference.GetLocation();
        bool isByRef = captured switch
        {
            ILocalSymbol local => local.IsRef,
            IParameterSymbol param => param.RefKind != RefKind.None,
            _ => false,
        };

        string? message = null;
        string id = KernelDiagnostic.UnsupportedArgumentId;
        if (isByRef)
        {
            message =
                $"Inline kernel captures '{captured.Name}' by reference, which " +
                $"cannot be passed to a kernel.";
        }
        else if (type.TypeKind == TypeKind.Delegate
            && !DelegateTargetDiscoverer.IsBindableParameter(compilation, captured))
        {
            message =
                $"Inline kernel captures the delegate '{captured.Name}', which " +
                $"cannot be passed to a kernel. Only delegate parameters of the " +
                $"launching method that it does not assign can be captured; pass " +
                DelegateAdvice;
        }
        else if (FindUnsupportedCapture(captured.Name, type) is { } unsupported)
        {
            message = unsupported;
        }
        else if (written.Contains(captured))
        {
            id = KernelDiagnostic.AssignsCaptureId;
            message =
                $"Inline kernel assigns the captured variable " +
                $"'{captured.Name}'. Kernels receive captured values by copy, " +
                $"so the assignment would not be visible outside the kernel; " +
                $"write results to a view instead.";
            location = FindAssignment(lambda, captured, reference)
                .GetLocation();
        }

        if (message is null)
            return true;
        diagnostics.Add(new KernelDiagnostic(id, message, location));
        return false;
    }

    /// <summary>
    /// Returns the first identifier inside <paramref name="lambda"/> that names
    /// <paramref name="symbol"/> and is the target of a write, falling back to
    /// <paramref name="fallback"/>.
    /// </summary>
    private static SyntaxNode FindAssignment(
        LambdaExpressionSyntax lambda,
        ISymbol symbol,
        SyntaxNode fallback)
    {
        foreach (var id in lambda.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (id.Identifier.ValueText != symbol.Name)
                continue;
            var target = id.Parent is MemberAccessExpressionSyntax access
                && access.Expression == id ? (ExpressionSyntax)access : id;
            bool isWrite = target.Parent switch
            {
                AssignmentExpressionSyntax assignment => assignment.Left == target,
                PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax => true,
                ArgumentSyntax argument =>
                    !argument.RefKindKeyword.IsKind(SyntaxKind.None),
                _ => false,
            };
            if (isWrite)
                return id;
        }
        return fallback;
    }

    /// <summary>
    /// Returns the <c>buffer.View</c> accesses of a captured buffer inside an
    /// inline kernel. The lifted kernel receives the view itself under the
    /// buffer's name, so these accesses are replaced by the bare name.
    /// </summary>
    private static IEnumerable<SyntaxNode> FindViewAccesses(
        IOperation operation,
        ISymbol buffer) =>
        operation.Descendants()
            .OfType<IPropertyReferenceOperation>()
            .Where(p => p.Property.Name == "View"
                && p.Instance switch
                {
                    ILocalReferenceOperation local =>
                        SymbolEqualityComparer.Default.Equals(local.Local, buffer),
                    IParameterReferenceOperation param =>
                        SymbolEqualityComparer.Default.Equals(param.Parameter, buffer),
                    _ => false,
                })
            .Select(p => p.Syntax);

    /// <summary>
    /// Lifts the body of an inline kernel into a local function that takes the
    /// kernel index followed by all captured values:
    /// <code>
    /// static void InlineKernel_Program_L12_C31(
    ///     global::ILGPU.Index1D index, int offset) { ... }
    /// </code>
    /// Declared next to the launch site, the body keeps its lexical scope
    /// (usings, helpers and nested types of the enclosing type), while the
    /// parameters shadow the captured variables they replace. The function is
    /// declared <see langword="static"/> unless it calls (non-capturing) local
    /// functions of the enclosing scopes that are not static themselves.
    /// </summary>
    private static LocalFunctionStatementSyntax LiftInlineKernel(
        LambdaExpressionSyntax lambda,
        IMethodSymbol lambdaSymbol,
        string kernelName,
        IEnumerable<CapturedParameterInfo> parameters,
        Dictionary<SyntaxNode, string> bufferViewAccesses,
        bool isStatic)
    {
        var indexParameter = lambdaSymbol.Parameters[0];
        var parameterList = new List<ParameterSyntax>
        {
            CreateParameter(indexParameter.Name, indexParameter.Type),
        };
        foreach (var param in parameters)
            parameterList.Add(CreateParameter(param.Name, param.Type));

        var function = SyntaxFactory.LocalFunctionStatement(
                SyntaxFactory.PredefinedType(
                    SyntaxFactory.Token(SyntaxKind.VoidKeyword)),
                SyntaxFactory.Identifier(kernelName))
            .WithParameterList(SyntaxFactory.ParameterList(
                SyntaxFactory.SeparatedList(parameterList)));
        if (isStatic)
        {
            function = function.WithModifiers(SyntaxFactory.TokenList(
                SyntaxFactory.Token(SyntaxKind.StaticKeyword)));
        }

        var body = lambda.Body.ReplaceNodes(
            bufferViewAccesses.Keys,
            (original, _) => SyntaxFactory.IdentifierName(
                    CreateIdentifier(bufferViewAccesses[original]))
                .WithTriviaFrom(original));
        function = body switch
        {
            BlockSyntax block => function.WithBody(block),
            ExpressionSyntax expression => function
                .WithExpressionBody(SyntaxFactory.ArrowExpressionClause(expression))
                .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken)),
            _ => throw new InvalidOperationException(
                $"Unsupported inline kernel body: {body.Kind()}"),
        };
        return function.NormalizeWhitespace();
    }

    /// <summary>
    /// Creates a parameter declaration with a fully qualified type, so it
    /// binds independently of the using directives of the launch site.
    /// </summary>
    private static ParameterSyntax CreateParameter(string name, ITypeSymbol type) =>
        SyntaxFactory.Parameter(CreateIdentifier(name))
            .WithType(SyntaxFactory.ParseTypeName(
                type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)));

    /// <summary>
    /// Creates an identifier token for <paramref name="name"/>, written as a
    /// verbatim <c>@</c> identifier if the name is a C# keyword.
    /// </summary>
    private static SyntaxToken CreateIdentifier(string name) =>
        SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None
            ? SyntaxFactory.ParseToken($"@{name}")
            : SyntaxFactory.Identifier(name);

    /// <summary>
    /// Returns <see langword="true"/> if the type is a known ILGPU index type.
    /// </summary>
    private static bool IsIndexType(ITypeSymbol type) =>
        GetIndexVariant(type) is not null;

    /// <summary>
    /// Returns the launch variant that passes an index of the given type to
    /// its kernel, or null if <paramref name="type"/> is not an ILGPU index
    /// type.
    /// </summary>
    private static LaunchVariant? GetIndexVariant(ITypeSymbol type) =>
        type.Name switch
        {
            "Index1D" => LaunchVariant.Auto1D,
            "LongIndex1D" => LaunchVariant.AutoLong1D,
            "Index2D" => LaunchVariant.Auto2D,
            "LongIndex2D" => LaunchVariant.AutoLong2D,
            "Index3D" => LaunchVariant.Auto3D,
            "LongIndex3D" => LaunchVariant.AutoLong3D,
            "KernelIndex" => LaunchVariant.Grouped,
            _ => null,
        };

    /// <summary>
    /// Returns the launch of a kernel method that is launched as a method
    /// group: implicitly grouped if it takes an index type that the runtime
    /// passes, explicitly grouped otherwise.
    /// </summary>
    /// <param name="kernel">The kernel method.</param>
    public static EntryPointLaunch GetMethodGroupLaunch(IMethodSymbol kernel) =>
        KernelDescriptor.GetEntryPointLaunch(
            kernel.Parameters.Length > 0
                ? GetIndexVariant(kernel.Parameters[0].Type)
                    ?? LaunchVariant.Grouped
                : LaunchVariant.Grouped,
            hasKernelIndex: kernel.Parameters.Length > 0
                && kernel.Parameters[0].Type.Name is "KernelIndex");

    /// <summary>
    /// Returns the parameters of a kernel method that a launch passes,
    /// without the index parameter that the runtime passes.
    /// </summary>
    /// <param name="kernel">The kernel method.</param>
    public static IEnumerable<IParameterSymbol> GetLaunchParameters(
        IMethodSymbol kernel) =>
        kernel.Parameters.Skip(
            kernel.Parameters.Length > 0
                && IsIndexType(kernel.Parameters[0].Type)
                ? 1 : 0);

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="name"/> matches a lambda
    /// parameter declared in the kernel argument of the launch site.
    /// </summary>
    private static bool IsLambdaParameterName(
        KernelLaunchInfo launchInfo, string name)
    {
        return launchInfo.KernelArgument switch
        {
            SimpleLambdaExpressionSyntax simple =>
                simple.Parameter.Identifier.Text == name,
            ParenthesizedLambdaExpressionSyntax paren =>
                paren.ParameterList.Parameters
                    .Any(p => p.Identifier.Text == name),
            _ => false,
        };
    }

    #region Parameter Classification

    /// <summary>
    /// Classifies a type symbol into a <see cref="ParameterKind"/> for
    /// use in kernel parameter generation.
    /// </summary>
    internal static ParameterKind Classify(ITypeSymbol type)
    {
        // Check for ArrayView<T> and derived types (ArrayView1D, ArrayView2D, etc.)
        if (IsViewType(type))
            return ParameterKind.View;

        // Check for pointer types
        if (type.TypeKind == TypeKind.Pointer)
            return ParameterKind.Pointer;
        if (type.Name == "IntPtr" || type.Name == "UIntPtr")
            return ParameterKind.Pointer;

        // Check if it's a value type / struct
        if (type.IsValueType && type.TypeKind == TypeKind.Struct)
        {
            // Primitive types are special-named structs in .NET
            if (IsPrimitiveType(type))
                return ParameterKind.Primitive;

            if (ContainsViewField(type))
                return ParameterKind.StructWithViews;
            return ParameterKind.StructPlain;
        }

        // Enums, etc.
        if (type.TypeKind == TypeKind.Enum)
            return ParameterKind.Primitive;

        return ParameterKind.Primitive;
    }

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="type"/> is a known
    /// .NET primitive numeric or boolean type, including <c>Half</c>,
    /// <c>Int128</c>, and <c>UInt128</c>.
    /// </summary>
    private static bool IsPrimitiveType(ITypeSymbol type) =>
        type.SpecialType switch
        {
            SpecialType.System_Boolean => true,
            SpecialType.System_Byte => true,
            SpecialType.System_SByte => true,
            SpecialType.System_Int16 => true,
            SpecialType.System_UInt16 => true,
            SpecialType.System_Int32 => true,
            SpecialType.System_UInt32 => true,
            SpecialType.System_Int64 => true,
            SpecialType.System_UInt64 => true,
            SpecialType.System_Single => true,
            SpecialType.System_Double => true,
            SpecialType.System_Char => true,
            _ => type.Name is "Half" or "Int128" or "UInt128" &&
                type.ContainingNamespace is
                { Name: "System", ContainingNamespace.IsGlobalNamespace: true },
        };

    /// <summary>
    /// Returns true if the type is ArrayView&lt;T&gt; or a derived view type
    /// (ArrayView1D, ArrayView2D, ArrayView3D).
    /// </summary>
    private static bool IsViewType(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named && named.IsGenericType)
        {
            if (named.Name is "ArrayView" or "ArrayView1D" or "ArrayView2D"
                or "ArrayView3D")
                return true;
        }
        return false;
    }

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="type"/> is a struct
    /// that directly or transitively contains an ILGPU view field.
    /// Cycle-safe via <paramref name="visited"/>.
    /// </summary>
    private static bool ContainsViewField(
        ITypeSymbol type,
        HashSet<ITypeSymbol>? visited = null)
    {
        visited ??= new(SymbolEqualityComparer.Default);
        if (!visited.Add(type))
            return false;

        foreach (var member in type.GetMembers())
        {
            if (member is IFieldSymbol field && !field.IsStatic)
            {
                if (IsViewType(field.Type))
                    return true;
                if (field.Type.IsValueType && field.Type.TypeKind == TypeKind.Struct
                    && !IsPrimitiveType(field.Type))
                {
                    if (ContainsViewField(field.Type, visited))
                        return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// If <paramref name="type"/> is a MemoryBuffer type
    /// (<c>MemoryBuffer1D</c>, <c>MemoryBuffer2D</c>, <c>MemoryBuffer3D</c>),
    /// extracts the corresponding <c>ArrayView</c> type from the
    /// <c>MemoryBuffer&lt;TView&gt;</c> base class and returns it via
    /// <paramref name="viewType"/>.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> if the type is a known MemoryBuffer and
    /// the view type was successfully extracted.
    /// </returns>
    private static bool TryGetBufferViewType(
        ITypeSymbol type,
        out ITypeSymbol? viewType)
    {
        viewType = null;

        if (type is not INamedTypeSymbol named || !named.IsGenericType)
            return false;

        if (named.Name is not ("MemoryBuffer1D" or "MemoryBuffer2D"
            or "MemoryBuffer3D"))
            return false;

        // Walk the base type chain to find MemoryBuffer<TView>
        // and extract TView (the ArrayView type).
        var current = named.BaseType;
        while (current != null)
        {
            if (current is { IsGenericType: true, Name: "MemoryBuffer" }
                && current.TypeArguments.Length == 1)
            {
                viewType = current.TypeArguments[0];
                return true;
            }
            current = current.BaseType;
        }

        return false;
    }

    #endregion
}
