// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LineDirectivePaths.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Buffers;

namespace ILGPUC.Roslyn.Analysis;

/// <summary>
/// The source paths that <c>#line</c> directives can name.
/// </summary>
static class LineDirectivePaths
{
    /// <summary>
    /// The characters that end the file name of a #line directive: the quote
    /// and the line breaks of C#.
    /// </summary>
    private static readonly SearchValues<char> UnnameableChars =
        SearchValues.Create("\"\r\n\u0085\u2028\u2029");

    /// <summary>
    /// Returns whether a #line directive can name the given path. A directive
    /// takes its file name as it is, without escapes, up to the next quote or
    /// line break, so the lines of a file whose path contains one are not
    /// mapped.
    /// </summary>
    public static bool CanName(string? path) =>
        !string.IsNullOrEmpty(path) &&
        !path.AsSpan().ContainsAny(UnnameableChars);
}
