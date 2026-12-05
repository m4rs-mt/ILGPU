// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CpuSourceCompiler.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Roslyn.Analysis;
using ILGPUC.Roslyn.Generation;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;

namespace ILGPUC.Tests.Framework;

/// <summary>
/// Compiles the C# that the CPU backend generates for a kernel (the kernel
/// class and its launcher) in-process, with the references and options of the
/// test programs. Like a project that compiles the sources of the build
/// command, the compilation sees the kernels and their parameter types.
/// </summary>
static class CpuSourceCompiler
{
    /// <summary>
    /// The name of the compiled assembly, which the test assembly grants access
    /// to its internal kernel classes and parameter types.
    /// </summary>
    public const string AssemblyName = "ILGPUC.Tests.CpuKernels";

    /// <summary>
    /// The compilation without sources that every kernel source is added to:
    /// compilations derived from it share its bound references.
    /// </summary>
    private static readonly Lazy<CSharpCompilation> s_compilation = new(() =>
        CSharpCompilation.Create(
            AssemblyName,
            [],
            [
                .. RoslynCompiler.GetDefaultReferences(),
                MetadataReference.CreateFromFile(
                    typeof(CpuSourceCompiler).Assembly.Location),
            ],
            RoslynCompiler.CreateOptions(OutputKind.DynamicallyLinkedLibrary)
                .WithWarningLevel(9999)));

    /// <summary>
    /// Returns the launch of <paramref name="kernel"/> and the type names and
    /// struct field accessors of its launch parameters, as the build command
    /// derives them from a launch site that passes the kernel as a method
    /// group.
    /// </summary>
    public static (
        EntryPointLaunch Launch,
        string[] TypeNames,
        string[]?[] FieldAccessors) GetLaunch(MethodInfo kernel)
    {
        var symbol = GetSymbol(kernel);
        var launchParameters = KernelExtractor.GetLaunchParameters(symbol);
        return (
            KernelExtractor.GetMethodGroupLaunch(symbol),
            [.. launchParameters.Select(p =>
                LauncherStubGenerator.FormatTypeNamePublic(p.Type))],
            [.. launchParameters.Select(p =>
                LauncherStubGenerator.ExtractFieldAccessors(p.Type))]);
    }

    /// <summary>
    /// The warnings that the generated C# may cause, and why. Every other
    /// warning fails the backend tests, as it fails the builds of projects with
    /// TreatWarningsAsErrors.
    /// </summary>
    private static readonly Dictionary<string, string> s_allowedWarnings = new()
    {
        // Converting null to a non-nullable type
        ["CS8600"] =
            "CPU kernels initialize their string and array temporaries with " +
            "default, which nullable reference types report",
    };

    /// <summary>
    /// Compiles <paramref name="source"/> and returns its errors and the
    /// warnings that are not allowed, at the highest warning level.
    /// </summary>
    public static ImmutableArray<Diagnostic> GetDiagnostics(string source)
    {
        var tree = CSharpSyntaxTree.ParseText(
            source,
            RoslynCompiler.ParseOptions,
            path: "Kernel.cs");
        return
        [
            .. s_compilation.Value.AddSyntaxTrees(tree).GetDiagnostics()
                .Where(d =>
                    d.Severity == DiagnosticSeverity.Error ||
                    (d.Severity == DiagnosticSeverity.Warning &&
                        !s_allowedWarnings.ContainsKey(d.Id))),
        ];
    }

    /// <summary>
    /// Formats <paramref name="diagnostics"/> with the source lines they refer
    /// to.
    /// </summary>
    public static string Format(IEnumerable<Diagnostic> diagnostics) =>
        string.Join(
            Environment.NewLine,
            diagnostics.Select(e =>
            {
                var span = e.Location.GetLineSpan();
                var line = e.Location.SourceTree?.GetText()
                    .Lines[span.StartLinePosition.Line].ToString().Trim();
                return $"{e}{Environment.NewLine}    {line}";
            }));

    /// <summary>
    /// Returns the symbol of <paramref name="kernel"/> in the test assembly.
    /// </summary>
    private static IMethodSymbol GetSymbol(MethodInfo kernel)
    {
        var definition = kernel.IsGenericMethod
            ? kernel.GetGenericMethodDefinition()
            : kernel;
        var symbol = GetType(kernel.DeclaringType!).GetMembers(kernel.Name)
            .OfType<IMethodSymbol>()
            .Single(m => m.MetadataToken == definition.MetadataToken);
        return kernel.IsGenericMethod
            ? symbol.Construct(
                [.. kernel.GetGenericArguments().Select(GetType)])
            : symbol;
    }

    /// <summary>
    /// Returns the symbol of <paramref name="type"/>.
    /// </summary>
    private static INamedTypeSymbol GetType(Type type)
    {
        var definition = type.IsGenericType ? type.GetGenericTypeDefinition() : type;
        var symbol = s_compilation.Value.GetTypeByMetadataName(definition.FullName!)
            ?? throw new InvalidOperationException(
                $"Type '{definition.FullName}' not found.");
        return type.IsGenericType
            ? symbol.Construct([.. type.GetGenericArguments().Select(GetType)])
            : symbol;
    }
}
