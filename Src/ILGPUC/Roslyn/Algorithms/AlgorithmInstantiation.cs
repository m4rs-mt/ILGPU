// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AlgorithmInstantiation.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Roslyn.Analysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ILGPUC.Roslyn.Algorithms;

/// <summary>
/// A user call of an ILGPU algorithm, the call site of the algorithm's kernels.
/// </summary>
/// <param name="Index">The number k of the call.</param>
/// <param name="Location">The location of the call in the original tree.</param>
/// <param name="OriginalDocId">
/// The documentation id of the algorithm method the call invokes.
/// </param>
/// <param name="DisplayName">
/// The public name of the algorithm method with the closed type arguments of the
/// call, such as <c>ILGPU.Initialization.Transformer.Transform&lt;int, float&gt;</c>.
/// </param>
/// <param name="Tree">The algorithm tree with the copies of the call.</param>
/// <param name="Invocation">The redirected invocation of the call.</param>
sealed record AlgorithmCall(
    int Index,
    Location Location,
    string OriginalDocId,
    string DisplayName,
    SyntaxTree Tree,
    InvocationExpressionSyntax Invocation)
{
    /// <summary>
    /// Returns the public name of the call for diagnostics, with the location of
    /// the call, such as
    /// <c>ILGPU.ScanReduce.Reduction.Reduce&lt;int&gt;' (call at Program.cs(39,13))</c>.
    /// </summary>
    public string DiagnosticName
    {
        get
        {
            var span = Location.GetMappedLineSpan();
            var file = System.IO.Path.GetFileName(span.Path);
            return $"{DisplayName}' (call at {file}({span.StartLinePosition.Line + 1}," +
                $"{span.StartLinePosition.Character + 1}))";
        }
    }
}

/// <summary>
/// The result of <see cref="AlgorithmInstantiator.Instantiate"/>: the compilation in
/// which every user call of an ILGPU algorithm calls its own copies of the
/// algorithm's template methods, and the maps that report diagnostics of that
/// compilation at the user's original code.
/// </summary>
sealed class AlgorithmInstantiation
{
    /// <summary>
    /// Creates an instantiation.
    /// </summary>
    public AlgorithmInstantiation(
        CSharpCompilation compilation,
        IReadOnlySet<SyntaxTree> redirectedTrees,
        IReadOnlySet<SyntaxTree> algorithmTrees,
        IReadOnlyList<AlgorithmCall> calls,
        IReadOnlyDictionary<string, string> copyDisplayNames,
        IReadOnlyList<BuildDiagnostic> diagnostics,
        AlgorithmLocationMap locationMap)
    {
        Compilation = compilation;
        RedirectedTrees = redirectedTrees;
        AlgorithmTrees = algorithmTrees;
        Calls = calls;
        CopyDisplayNames = copyDisplayNames;
        Diagnostics = diagnostics;
        LocationMap = locationMap;
        _callsByTree = calls.ToDictionary(c => c.Tree);
    }

    /// <summary>
    /// Creates the instantiation of a compilation without algorithm calls.
    /// </summary>
    /// <param name="compilation">The compilation.</param>
    /// <param name="diagnostics">The diagnostics found.</param>
    public static AlgorithmInstantiation Unchanged(
        CSharpCompilation compilation,
        IReadOnlyList<BuildDiagnostic>? diagnostics = null) =>
        new(
            compilation,
            new HashSet<SyntaxTree>(),
            new HashSet<SyntaxTree>(),
            [],
            new Dictionary<string, string>(),
            diagnostics ?? [],
            new AlgorithmLocationMap());

    private readonly Dictionary<SyntaxTree, AlgorithmCall> _callsByTree;

    /// <summary>
    /// Returns the compilation with the redirected consumer trees and the algorithm
    /// trees.
    /// </summary>
    public CSharpCompilation Compilation { get; }

    /// <summary>
    /// Returns the consumer trees whose algorithm calls were redirected.
    /// </summary>
    public IReadOnlySet<SyntaxTree> RedirectedTrees { get; }

    /// <summary>
    /// Returns the generated trees with the copies, one per call.
    /// </summary>
    public IReadOnlySet<SyntaxTree> AlgorithmTrees { get; }

    /// <summary>
    /// Returns the redirected calls, by their number.
    /// </summary>
    public IReadOnlyList<AlgorithmCall> Calls { get; }

    /// <summary>
    /// Returns the public names of the copies by the display names that ILGPUC
    /// uses for them in diagnostics.
    /// </summary>
    public IReadOnlyDictionary<string, string> CopyDisplayNames { get; }

    /// <summary>
    /// Returns the diagnostics of the instantiation, at the original locations.
    /// </summary>
    public IReadOnlyList<BuildDiagnostic> Diagnostics { get; }

    /// <summary>
    /// Returns true if the instantiation found an error.
    /// </summary>
    public bool HasErrors => Diagnostics.Any(d => d.IsError);

    /// <summary>
    /// Returns the location map of the redirected trees.
    /// </summary>
    public AlgorithmLocationMap LocationMap { get; }

    /// <summary>
    /// Maps a location in a redirected consumer tree to the same code in the
    /// original tree; returns every other location unchanged.
    /// </summary>
    /// <param name="location">The location.</param>
    public Location MapToOriginal(Location location) =>
        LocationMap.MapToOriginal(location);

    /// <summary>
    /// Returns the call whose copies the given tree holds, or null if the tree is
    /// not an algorithm tree.
    /// </summary>
    /// <param name="tree">The tree.</param>
    public AlgorithmCall? GetCall(SyntaxTree? tree) =>
        tree is not null && _callsByTree.TryGetValue(tree, out var call) ? call : null;

    /// <summary>
    /// Replaces the names of copies in the given message with the public names of
    /// their algorithms.
    /// </summary>
    /// <param name="message">The message.</param>
    public string MapNames(string message)
    {
        // Quoted names first, which are followed by the location of the call
        foreach (var (copy, name) in CopyDisplayNames.OrderByDescending(
            entry => entry.Key.Length))
        {
            message = message.Replace(copy, name, StringComparison.Ordinal);
        }
        return message;
    }

    /// <summary>
    /// Creates the error for a call whose copies cannot be compiled.
    /// </summary>
    /// <param name="call">The call.</param>
    /// <param name="cause">The inner cause.</param>
    public static BuildDiagnostic CreateNotCompilable(AlgorithmCall call, string cause) =>
        BuildDiagnostic.Error(
            BuildDiagnosticCodes.AlgorithmNotCompilable,
            call.Location,
            $"ILGPU algorithm '{call.DiagnosticName} cannot be compiled for this " +
            $"call: {cause}");

    /// <summary>
    /// Formats an inner diagnostic for the message of another diagnostic.
    /// </summary>
    /// <param name="id">The id of the inner diagnostic.</param>
    /// <param name="message">The message of the inner diagnostic.</param>
    /// <param name="location">The location of the inner diagnostic, if any.</param>
    public static string FormatInner(string id, string message, Location? location)
    {
        if (location?.GetMappedLineSpan() is { IsValid: true, Path.Length: > 0 } span)
        {
            return $"{id}: {message} (at {System.IO.Path.GetFileName(span.Path)}(" +
                $"{span.StartLinePosition.Line + 1}," +
                $"{span.StartLinePosition.Character + 1}))";
        }
        return $"{id}: {message}";
    }

    /// <summary>
    /// Maps a diagnostic of the analysis to the user's code: errors located in an
    /// algorithm tree become <see cref="BuildDiagnosticCodes.AlgorithmNotCompilable"/>
    /// at the call, warnings there are reported at the call, every other location
    /// is mapped to the original tree, and the names of copies become public names.
    /// </summary>
    /// <param name="diagnostic">The diagnostic.</param>
    /// <returns>The mapped diagnostic.</returns>
    public BuildDiagnostic Map(BuildDiagnostic diagnostic)
    {
        if (GetCall(diagnostic.Location?.SourceTree) is { } call)
        {
            var inner = FormatInner(
                diagnostic.Code,
                MapNames(diagnostic.Message),
                diagnostic.Location);
            return diagnostic.IsError
                ? CreateNotCompilable(call, inner)
                : diagnostic with
                {
                    Location = call.Location,
                    Message = $"In ILGPU algorithm '{call.DiagnosticName}: {inner}",
                };
        }
        return diagnostic with
        {
            Location = diagnostic.Location is { } location
                ? MapToOriginal(location)
                : null,
            Message = MapNames(diagnostic.Message),
        };
    }

    /// <summary>
    /// Maps a kernel diagnostic to the user's code, like
    /// <see cref="Map(BuildDiagnostic)"/>.
    /// </summary>
    /// <param name="diagnostic">The diagnostic.</param>
    /// <returns>The mapped diagnostic.</returns>
    public KernelDiagnostic Map(KernelDiagnostic diagnostic)
    {
        if (GetCall(diagnostic.Location.SourceTree) is { } call)
        {
            var mapped = CreateNotCompilable(
                call,
                FormatInner(
                    diagnostic.Id,
                    MapNames(diagnostic.Message),
                    diagnostic.Location));
            return new KernelDiagnostic(
                mapped.Code,
                mapped.Message,
                call.Location);
        }
        return diagnostic with
        {
            Location = MapToOriginal(diagnostic.Location),
            Message = MapNames(diagnostic.Message),
        };
    }
}
