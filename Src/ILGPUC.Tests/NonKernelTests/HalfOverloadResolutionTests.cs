// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: HalfOverloadResolutionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPUC.Tests.Framework;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Compiles calls of <see cref="XMath"/> and <see cref="Interop"/> with Roslyn and
/// checks the overloads they resolve to. System.Half converts implicitly from byte
/// and sbyte, so byte and sbyte values and small integer constants also convert to
/// the Half overloads, which made calls such as <c>XMath.Exp(2)</c> ambiguous
/// (CS0121) unless the Half overloads have a lower overload resolution priority.
/// </summary>
public sealed class HalfOverloadResolutionTests
{
    /// <summary>
    /// The parameters of the method that holds each call: the argument kinds the
    /// calls use.
    /// </summary>
    private const string CallParameters = "byte b, sbyte sb, ushort us, Half h";

    /// <summary>
    /// Compiles one call per expression and returns the method each call resolves
    /// to, or the IDs of its compile errors.
    /// </summary>
    private static (IMethodSymbol? Method, string[] Errors)[] Resolve(
        IReadOnlyList<string> expressions)
    {
        var methods = expressions.Select((expression, i) => $$"""
                static void Call{{i}}({{CallParameters}})
                {
                    var result = {{expression}};
                }
            """);
        var source = $$"""
            using System;
            using ILGPU;

            static class Probe
            {
            {{string.Join("\n", methods)}}
            }
            """;

        var compilation = RoslynCompiler.CreateCompilation(
            [source],
            "HalfOverloadProbe",
            OutputKind.DynamicallyLinkedLibrary);
        var tree = compilation.SyntaxTrees.Single();
        var model = compilation.GetSemanticModel(tree);
        var errors = compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();

        return [.. tree.GetRoot()
            .DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Select(declaration =>
            {
                var call = declaration.DescendantNodes()
                    .OfType<InvocationExpressionSyntax>()
                    .First();
                var callErrors = errors
                    .Where(d => declaration.Span.Contains(d.Location.SourceSpan))
                    .Select(d => d.Id)
                    .Distinct()
                    .ToArray();
                return (
                    model.GetSymbolInfo(call).Symbol as IMethodSymbol,
                    callErrors);
            })];
    }

    /// <summary>
    /// Formats a resolved method as <c>Type.Name(parameters) -> return type</c>.
    /// </summary>
    private static string Format(IMethodSymbol method) =>
        $"{method.ContainingType.Name}.{method.Name}(" +
        string.Join(", ", method.Parameters.Select(p => p.Type.ToDisplayString())) +
        $") -> {method.ReturnType.ToDisplayString()}";

    [Theory]
    // Small integer constants convert to byte and sbyte and so to Half
    [InlineData("XMath.Exp(2)", "XMath.Exp(float) -> float")]
    [InlineData("XMath.Sin(1)", "XMath.Sin(float) -> float")]
    [InlineData("XMath.Pow(2, 3)", "XMath.Pow(float, float) -> float")]
    [InlineData("XMath.Round(2, 1)", "XMath.Round(float, int) -> float")]
    [InlineData("XMath.IsNaN(0)", "XMath.IsNaN(float) -> bool")]
    [InlineData("Interop.FloatAsInt(0)", "Interop.FloatAsInt(float) -> uint")]
    // byte and sbyte values
    [InlineData("XMath.Exp(b)", "XMath.Exp(float) -> float")]
    [InlineData("XMath.Sqrt(b)", "XMath.Sqrt(float) -> float")]
    [InlineData("XMath.Abs(b)", "XMath.Abs(short) -> short")]
    [InlineData("XMath.Abs(sb)", "XMath.Abs(sbyte) -> sbyte")]
    [InlineData("XMath.Sin(sb)", "XMath.Sin(float) -> float")]
    [InlineData("Interop.FloatAsInt(b)", "Interop.FloatAsInt(float) -> uint")]
    // Half values still select the Half overloads
    [InlineData("XMath.Exp(h)", "XMath.Exp(System.Half) -> System.Half")]
    [InlineData("XMath.Abs(h)", "XMath.Abs(System.Half) -> System.Half")]
    [InlineData("XMath.Min(h, h)", "XMath.Min(System.Half, System.Half) -> System.Half")]
    [InlineData(
        "XMath.Round(h, 1)",
        "XMath.Round(System.Half, int) -> System.Half")]
    [InlineData(
        "XMath.SinCos(h)",
        "XMath.SinCos(System.Half) -> (System.Half, System.Half)")]
    [InlineData("Interop.FloatAsInt(h)", "Interop.FloatAsInt(System.Half) -> ushort")]
    // The Half bit cast keeps the default priority: ushort values select it
    [InlineData("Interop.IntAsFloat(us)", "Interop.IntAsFloat(ushort) -> System.Half")]
    [InlineData(
        "Interop.IntAsFloat((ushort)0x3C00)",
        "Interop.IntAsFloat(ushort) -> System.Half")]
    [InlineData("Interop.IntAsFloat(0u)", "Interop.IntAsFloat(uint) -> float")]
    public void Call_ResolvesToExpectedOverload(string expression, string expected)
    {
        var (method, errors) = Resolve([expression]).Single();

        Assert.Empty(errors);
        Assert.NotNull(method);
        Assert.Equal(expected, Format(method));
    }

    /// <summary>
    /// Returns true if the type is Half or a reference to a Half.
    /// </summary>
    private static bool IsHalf(Type type) =>
        (type.IsByRef ? type.GetElementType() : type) == typeof(Half);

    /// <summary>
    /// Returns the argument modifier that the by-reference parameter requires.
    /// </summary>
    private static string GetModifier(ParameterInfo parameter) =>
        !parameter.ParameterType.IsByRef ? string.Empty :
        parameter.IsOut ? "out " :
        parameter.IsIn ? "in " : "ref ";

    /// <summary>
    /// Every XMath and Interop overload with a Half parameter, called with byte
    /// values, sbyte values and an integer constant in place of its Half
    /// arguments, resolves to an overload without Half parameters; called with
    /// Half arguments, it resolves to itself.
    /// </summary>
    [Fact]
    public void EveryHalfOverload_DefersToOtherOverloadsUnlessCalledWithHalf()
    {
        var halfOverloads = new[] { typeof(XMath), typeof(Interop) }
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(m => !m.IsGenericMethod &&
                m.GetParameters().Any(p => IsHalf(p.ParameterType)))
            .ToArray();
        Assert.NotEmpty(halfOverloads);

        // A by-reference Half parameter only takes a Half variable
        string[] kinds = ["b", "sb", "1", "h"];
        var calls = halfOverloads
            .SelectMany(m => kinds.Select(kind => (Method: m, Kind: kind)))
            .Where(call => call.Kind == "h" || !call.Method.GetParameters().Any(
                p => p.ParameterType.IsByRef && IsHalf(p.ParameterType)))
            .ToArray();
        var expressions = calls.Select(call =>
        {
            var arguments = call.Method.GetParameters().Select(p =>
                IsHalf(p.ParameterType)
                    ? GetModifier(p) + call.Kind
                    : $"default({p.ParameterType.FullName})");
            return $"{call.Method.DeclaringType!.Name}.{call.Method.Name}(" +
                $"{string.Join(", ", arguments)})";
        }).ToArray();

        var results = Resolve(expressions);
        var failures = new List<string>();
        for (int i = 0; i < calls.Length; ++i)
        {
            var (method, errors) = results[i];
            var halfParameters = calls[i].Method.GetParameters()
                .Select(p => IsHalf(p.ParameterType));
            bool ok = errors.Length == 0 && method is not null &&
                (calls[i].Kind == "h"
                    ? method.Parameters
                        .Select(p => p.Type.ToDisplayString() == "System.Half")
                        .SequenceEqual(halfParameters)
                    : method.Parameters.All(
                        p => p.Type.ToDisplayString() != "System.Half"));
            if (!ok)
            {
                var resolved = errors.Length > 0
                    ? string.Join(", ", errors)
                    : method is null ? "nothing" : Format(method);
                failures.Add($"{expressions[i]}: {resolved}");
            }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
}
