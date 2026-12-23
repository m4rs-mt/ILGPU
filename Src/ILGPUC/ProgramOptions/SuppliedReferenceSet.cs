// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SuppliedReferenceSet.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;

namespace ILGPUC;

/// <summary>
/// The assembly references that one <c>build</c> invocation was handed, indexed by
/// identity.
/// </summary>
/// <remarks>
/// A set is immutable once created and belongs to a single invocation. It answers
/// assembly resolution only while it is active on the current asynchronous flow, so
/// overlapping invocations never mix their reference lists. Two different files that
/// supply the same identity are ambiguous, and <see cref="TryCreate"/> rejects them
/// before any compilation starts.
/// <para>
/// The SCOPE covers LOOKUPS, not loads. Assemblies reached through this set enter the
/// process-wide default load context, which holds one assembly per simple name for the
/// life of the process. A second build in the same process therefore observes the
/// first build's assemblies. The CLI sidesteps this by performing one build per
/// process, and the MSBuild integration likewise runs one <c>ilgpuc build</c> per
/// project. Isolating loads per build would need a collectible load context per
/// invocation, which would split ILGPU's own type identities and is out of scope here.
/// </para>
/// </remarks>
internal sealed class SuppliedReferenceSet
{
    private static readonly AsyncLocal<SuppliedReferenceSet?> Active = new();

    private readonly Dictionary<string, string> _pathsByIdentity;

    private SuppliedReferenceSet(Dictionary<string, string> pathsByIdentity)
    {
        // Copied, not adopted. Readers reach this through the resolver on every
        // Parallel.ForEach worker in the frontend, so retaining a caller-owned
        // dictionary would make the documented immutability a courtesy rather than a
        // guarantee.
        _pathsByIdentity = new Dictionary<string, string>(
            pathsByIdentity, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Gets the set active on the current asynchronous flow, or
    /// <see langword="null"/> when none is.
    /// </summary>
    public static SuppliedReferenceSet? Current => Active.Value;

    /// <summary>
    /// Creates a set from the identity and normalized full path of each reference.
    /// </summary>
    /// <param name="supplied">
    /// The simple name and normalized full path of each reference that could be read.
    /// </param>
    /// <param name="error">
    /// The diagnostic for an ambiguous set; otherwise <see langword="null"/>.
    /// </param>
    /// <returns>
    /// The new set, or <see langword="null"/> when two different files share an
    /// identity.
    /// </returns>
    public static SuppliedReferenceSet? TryCreate(
        IEnumerable<(string Identity, string FullPath)> supplied,
        out string? error)
    {
        // Simple names bind case-insensitively in the CLR, so 'Lib' and 'lib' are one
        // identity.
        var pathsByIdentity = new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var (identity, fullPath) in supplied)
        {
            if (!pathsByIdentity.TryGetValue(identity, out var recorded))
            {
                pathsByIdentity.Add(identity, fullPath);
                continue;
            }

            // Only the same normalized path counts as the same file. Differently spelled
            // paths may name one file (a case-insensitive volume, a symlink), but
            // guessing wrong would silently drop a reference, so they are refused.
            if (string.Equals(recorded, fullPath, StringComparison.Ordinal))
                continue;

            error =
                $"Error: Ambiguous reference for assembly '{identity}'. " +
                $"Supply one file per assembly identity:{Environment.NewLine}" +
                $"    '{recorded}'{Environment.NewLine}" +
                $"    '{fullPath}'";
            return null;
        }

        error = null;
        return new SuppliedReferenceSet(pathsByIdentity);
    }

    /// <summary>
    /// Makes <paramref name="set"/> the answer to assembly resolution on the current
    /// asynchronous flow until the returned scope is disposed.
    /// </summary>
    /// <param name="set">The set to activate, or <see langword="null"/> to clear.</param>
    /// <returns>A scope that restores the previously active set when disposed.</returns>
    public static IDisposable Activate(SuppliedReferenceSet? set)
    {
        var scope = new ActivationScope(Active.Value);
        Active.Value = set;
        return scope;
    }

    /// <summary>
    /// Finds the file this set supplied for a resolution request.
    /// </summary>
    /// <param name="requestedName">The requested assembly display name.</param>
    /// <returns>
    /// The normalized path of the supplied file, or <see langword="null"/> when the
    /// request names nothing this set supplied.
    /// </returns>
    /// <remarks>
    /// Matching goes through the identity alone. A request is reduced to its simple
    /// name, so a request never resolves a record keyed by a different identity, and a
    /// request that spells a path is not guessed at. Normal probing resumes when this
    /// returns <see langword="null"/>.
    /// </remarks>
    public string? Find(string requestedName)
    {
        var simpleName = SimpleNameOf(requestedName);

        // A file deleted after the set was built degrades to ordinary probing rather
        // than surfacing as a load failure blamed on whoever tripped the probe.
        return _pathsByIdentity.TryGetValue(simpleName, out var mapped) &&
               File.Exists(mapped)
            ? mapped
            : null;
    }

    /// <summary>
    /// Reads the simple name out of a display name, honouring escaped commas.
    /// </summary>
    /// <param name="requestedName">The display name, or a bare path.</param>
    /// <returns>
    /// The simple name, or the request unchanged when it does not parse as a name.
    /// </returns>
    private static string SimpleNameOf(string requestedName)
    {
        try
        {
            return new AssemblyName(requestedName).Name ?? requestedName;
        }
        catch (ArgumentException)
        {
            return requestedName;
        }
        catch (FileLoadException)
        {
            return requestedName;
        }
    }

    /// <summary>
    /// Restores the previously active set when disposed.
    /// </summary>
    private sealed class ActivationScope : IDisposable
    {
        private readonly SuppliedReferenceSet? _previous;

        public ActivationScope(SuppliedReferenceSet? previous)
        {
            _previous = previous;
        }

        public void Dispose()
        {
            Active.Value = _previous;
        }
    }
}
