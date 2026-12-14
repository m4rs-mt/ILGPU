// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: DiagnosticLocationAssert.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Roslyn.Algorithms;
using Microsoft.CodeAnalysis;
using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace ILGPUC.Tests.Framework;

/// <summary>
/// Assertions of the locations of the diagnostics that ILGPUC reports for calls of
/// ILGPU algorithms: every reported location is the user's original line and column,
/// never a position in a redirected or generated tree.
/// </summary>
public static class DiagnosticLocationAssert
{
    /// <summary>
    /// Asserts that the given location is the given one-based line and column of the
    /// file with the given name.
    /// </summary>
    /// <param name="location">The location.</param>
    /// <param name="file">The file name.</param>
    /// <param name="line">The one-based line.</param>
    /// <param name="column">The one-based column.</param>
    public static void At(Location? location, string file, int line, int column)
    {
        Assert.NotNull(location);
        var span = location.GetMappedLineSpan();
        Assert.True(span.IsValid, $"Invalid location {location}");
        Assert.Equal(file, Path.GetFileName(span.Path));
        Assert.Equal(
            (line, column),
            (span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1));
    }

    /// <summary>
    /// Returns the one-based line and column of the first occurrence of the given
    /// marker in the given source.
    /// </summary>
    /// <param name="source">The source.</param>
    /// <param name="marker">The marker text.</param>
    /// <param name="occurrence">The zero-based occurrence of the marker.</param>
    public static (int Line, int Column) Find(
        string source,
        string marker,
        int occurrence = 0)
    {
        int index = -1;
        for (int i = 0; i <= occurrence; ++i)
        {
            index = source.IndexOf(marker, index + 1, StringComparison.Ordinal);
            Assert.True(index >= 0, $"Marker '{marker}' not found");
        }
        int line = 1;
        int lineStart = 0;
        for (int i = 0; i < index; ++i)
        {
            if (source[i] == '\n')
            {
                ++line;
                lineStart = i + 1;
            }
        }
        return (line, index - lineStart + 1);
    }

    /// <summary>
    /// Asserts that no given location lies in a redirected consumer tree or in an
    /// algorithm tree of the given instantiation.
    /// </summary>
    /// <param name="instantiation">The instantiation.</param>
    /// <param name="locations">The reported locations.</param>
    internal static void NoneInGeneratedTrees(
        AlgorithmInstantiation instantiation,
        IEnumerable<Location?> locations)
    {
        foreach (var location in locations)
        {
            if (location?.SourceTree is not { } tree)
                continue;
            Assert.False(
                instantiation.RedirectedTrees.Contains(tree),
                $"Location {location} lies in a redirected tree");
            Assert.False(
                instantiation.AlgorithmTrees.Contains(tree),
                $"Location {location} lies in an algorithm tree");
        }
    }
}
