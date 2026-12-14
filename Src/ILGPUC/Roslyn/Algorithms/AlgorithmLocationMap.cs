// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AlgorithmLocationMap.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using System.Collections.Generic;
using System.Linq;

namespace ILGPUC.Roslyn.Algorithms;

/// <summary>
/// A text change of a redirected consumer tree: the call prefix of an algorithm call
/// that the instantiator replaced.
/// </summary>
/// <param name="OriginalSpan">The replaced span in the original tree.</param>
/// <param name="NewLength">The length of the replacement text.</param>
readonly record struct AlgorithmTextChange(TextSpan OriginalSpan, int NewLength);

/// <summary>
/// Maps locations in the consumer trees whose algorithm calls the instantiator
/// redirected back to the same code in the original trees. The redirect keeps the
/// line structure, so only the columns after a replaced call prefix on the same line
/// move; this map restores them for every diagnostic that ILGPUC reports.
/// </summary>
sealed class AlgorithmLocationMap
{
    /// <summary>
    /// The original tree and the sorted text changes of each redirected tree.
    /// </summary>
    private readonly Dictionary<SyntaxTree, (SyntaxTree Original,
        AlgorithmTextChange[] Changes)> _trees = [];

    /// <summary>
    /// Returns the redirected trees.
    /// </summary>
    public IEnumerable<SyntaxTree> RedirectedTrees => _trees.Keys;

    /// <summary>
    /// Registers a redirected tree with its original tree and its text changes.
    /// </summary>
    /// <param name="redirected">The redirected tree.</param>
    /// <param name="original">The original tree.</param>
    /// <param name="changes">The text changes, in any order.</param>
    public void Add(
        SyntaxTree redirected,
        SyntaxTree original,
        IEnumerable<AlgorithmTextChange> changes) =>
        _trees[redirected] = (
            original,
            [.. changes.OrderBy(c => c.OriginalSpan.Start)]);

    /// <summary>
    /// Returns the original tree of the given redirected tree, or null if the tree
    /// was not redirected.
    /// </summary>
    /// <param name="tree">The tree.</param>
    public SyntaxTree? GetOriginalTree(SyntaxTree tree) =>
        _trees.TryGetValue(tree, out var entry) ? entry.Original : null;

    /// <summary>
    /// Maps a location in a redirected consumer tree to the same code in the
    /// original tree; returns every other location unchanged. A position inside a
    /// replaced call prefix maps to the start of the call.
    /// </summary>
    /// <param name="location">The location to map.</param>
    /// <returns>The location in the original tree.</returns>
    public Location MapToOriginal(Location location)
    {
        if (location is not { IsInSource: true, SourceTree: { } tree })
            return MapFileLocation(location);
        if (!_trees.TryGetValue(tree, out var entry))
            return location;
        var span = location.SourceSpan;
        int start = MapPosition(entry.Changes, span.Start);
        int end = MapPosition(entry.Changes, span.End);
        if (end < start)
            end = start;
        return Location.Create(entry.Original, TextSpan.FromBounds(start, end));
    }

    /// <summary>
    /// Maps a location given by a file path and line positions (such as the
    /// location of an error in kernel code, which comes from debug information) in
    /// the file of a redirected tree to the original tree; returns every other
    /// location unchanged.
    /// </summary>
    /// <param name="location">The location to map.</param>
    /// <returns>The location in the original tree.</returns>
    private Location MapFileLocation(Location location)
    {
        if (location.Kind != LocationKind.ExternalFile)
            return location;
        var lineSpan = location.GetLineSpan();
        foreach (var (tree, entry) in _trees)
        {
            if (!string.Equals(
                tree.FilePath,
                lineSpan.Path,
                System.StringComparison.Ordinal))
                continue;
            var text = tree.GetText();
            if (lineSpan.EndLinePosition.Line >= text.Lines.Count)
                return location;
            int start = text.Lines.GetPosition(Clamp(text, lineSpan.StartLinePosition));
            int end = text.Lines.GetPosition(Clamp(text, lineSpan.EndLinePosition));
            return MapToOriginal(Location.Create(
                tree,
                TextSpan.FromBounds(start, System.Math.Max(start, end))));
        }
        return location;
    }

    /// <summary>
    /// Clamps a line position to the length of its line.
    /// </summary>
    private static LinePosition Clamp(SourceText text, LinePosition position) =>
        new(
            position.Line,
            System.Math.Min(position.Character, text.Lines[position.Line].Span.Length));

    /// <summary>
    /// Maps a position of a redirected tree to its original tree.
    /// </summary>
    /// <param name="changes">The sorted text changes of the tree.</param>
    /// <param name="position">The position in the redirected tree.</param>
    /// <returns>The position in the original tree.</returns>
    public static int MapPosition(AlgorithmTextChange[] changes, int position)
    {
        int delta = 0;
        foreach (var change in changes)
        {
            int newStart = change.OriginalSpan.Start + delta;
            if (position < newStart)
                break;
            if (position < newStart + change.NewLength)
                return change.OriginalSpan.Start;
            delta += change.NewLength - change.OriginalSpan.Length;
        }
        return position - delta;
    }
}
