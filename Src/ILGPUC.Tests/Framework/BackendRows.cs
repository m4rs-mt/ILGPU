// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BackendRows.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ILGPUC.Tests.Framework;

/// <summary>
/// Selects the rows of one backend from the data of a theory over several GPU
/// backends. Traits apply to methods, not to theory rows, so such a theory has
/// one method per backend, whose <c>Backend</c> trait runs it in the CI job of
/// that backend (see tests.md), and each method takes the rows of its backend.
/// </summary>
static class BackendRows
{
    /// <summary>
    /// Returns the rows of the given data whose first value is the given backend.
    /// </summary>
    public static IEnumerable<object?[]> Select(
        IEnumerable<object?[]> rows,
        BackendType backend) =>
        Select(rows, row => row[0] is BackendType rowBackend && rowBackend == backend);

    /// <summary>
    /// Returns the rows of the given data that the given predicate selects, for
    /// rows that name their backend in another way.
    /// </summary>
    public static IEnumerable<object?[]> Select(
        IEnumerable<object?[]> rows,
        Func<object?[], bool> predicate)
    {
        var selected = rows.Where(predicate).ToArray();
        if (selected.Length == 0)
        {
            throw new InvalidOperationException(
                "The backend has no rows, so its test method would run nothing");
        }
        return selected;
    }
}
