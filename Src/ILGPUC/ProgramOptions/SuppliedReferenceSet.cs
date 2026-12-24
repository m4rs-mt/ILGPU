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
/// <para>
/// Flow decides the answer. A task or thread-pool item started inside the scope
/// captures the set and keeps seeing it after the scope is disposed. Work started under
/// <c>ExecutionContext.SuppressFlow</c> sees no set, so the resolver gives it no answer.
/// </para>
/// </remarks>
internal sealed class SuppliedReferenceSet
{
    private static readonly AsyncLocal<SuppliedReferenceSet?> Active = new();

    private readonly Dictionary<string, string> _pathsByIdentity;

    // Mutable counter tracking whether any version-refusal occurred during this
    // invocation. Incremented by Find when a supplied file is older than requested or
    // unreadable. Checked by Execute before returning to ensure the build fails if any
    // refusal happened, regardless of where the load throw lands. Thread-safe via
    // Interlocked because multiple async flows (Parallel.ForEach workers) can encounter
    // refusals concurrently.
    private int _refusalCount;

    private SuppliedReferenceSet(Dictionary<string, string> pathsByIdentity)
    {
        // Adopted, because only TryCreate calls this, and it builds the dictionary
        // privately and never touches it again. Readers reach the set from every
        // Parallel.ForEach worker in the frontend, and nothing writes to the identity
        // map afterwards. The refusal counter is intentionally mutable.
        _pathsByIdentity = pathsByIdentity;
    }

    /// <summary>
    /// Gets the set active on the current asynchronous flow, or
    /// <see langword="null"/> when none is.
    /// </summary>
    public static SuppliedReferenceSet? Current => Active.Value;

    /// <summary>
    /// Indicates whether any version-refusal occurred during this invocation.
    /// </summary>
    /// <remarks>
    /// Called by <c>Execute</c> before returning to ensure the build fails if any
    /// supplied assembly was refused due to version mismatch or unreadability, regardless
    /// of where the load throw lands in the compilation pipeline.
    /// </remarks>
    public bool HasRefusal => Volatile.Read(ref _refusalCount) > 0;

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
                $"Ambiguous reference for assembly '{identity}'. " +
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
    /// request names nothing this set supplied or the supplied file is refused.
    /// </returns>
    public string? Find(string requestedName) => Find(requestedName, out _);

    /// <summary>
    /// Finds the file this set supplied for a resolution request, and explains a refusal.
    /// </summary>
    /// <param name="requestedName">The requested assembly display name.</param>
    /// <param name="refusal">
    /// The diagnostic when the identity is held but the supplied file is refused;
    /// otherwise <see langword="null"/>.
    /// </param>
    /// <returns>
    /// The normalized path of the supplied file, or <see langword="null"/> when the
    /// request names nothing this set supplied or the supplied file is refused.
    /// </returns>
    /// <remarks>
    /// Identity selects the file. A request that names a version is served only by a
    /// supplied file at that version or newer, so an older file never answers for a newer
    /// request. The public key token and culture are not compared. The runtime does not
    /// validate tokens on these loads, and satellite assemblies carry different simple
    /// names. A request that spells a path is not guessed at. Normal probing resumes when
    /// this returns <see langword="null"/>.
    /// </remarks>
    public string? Find(string requestedName, out string? refusal)
    {
        refusal = null;
        var request = ParseDisplayName(requestedName);
        var simpleName = request?.Name ?? requestedName;

        // A file deleted after the set was built degrades to ordinary probing rather
        // than surfacing as a load failure blamed on whoever tripped the probe.
        if (!_pathsByIdentity.TryGetValue(simpleName, out var mapped) ||
            !File.Exists(mapped))
            return null;

        if (request?.Version is not { } requested)
            return mapped;

        // Read the version from the file that LoadFrom will open, not from a value
        // captured when the set was built.
        Version? supplied;
        try
        {
            supplied = AssemblyName.GetAssemblyName(mapped).Version;
        }
        catch (Exception ex) when (ex is BadImageFormatException or FileLoadException
                                       or IOException or UnauthorizedAccessException)
        {
            refusal = $"Could not read the version of supplied assembly '{mapped}': " +
                      ex.Message;
            Interlocked.Increment(ref _refusalCount);
            return null;
        }

        if (supplied is null || supplied < requested)
        {
            var found = supplied?.ToString() ?? "unknown";
            refusal =
                $"Supplied assembly '{mapped}' is version {found}, " +
                $"but '{requestedName}' requires version {requested}.";
            Interlocked.Increment(ref _refusalCount);
            return null;
        }

        return mapped;
    }

    /// <summary>
    /// Parses a display name, honouring escaped commas in the simple name.
    /// </summary>
    /// <param name="requestedName">The display name, or a bare simple name.</param>
    /// <returns>
    /// The parsed name, or <see langword="null"/> when the request does not parse as one.
    /// </returns>
    private static AssemblyName? ParseDisplayName(string requestedName)
    {
        try
        {
            return new AssemblyName(requestedName);
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (FileLoadException)
        {
            return null;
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
