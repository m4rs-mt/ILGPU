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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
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

    // Mutable counter tracking whether any supplied reference was refused during this
    // invocation. Incremented by Find when a supplied file is missing, older than
    // requested or unreadable. Read by Execute's finally block so the build fails if
    // any refusal happened, whichever way the invocation ended. Thread-safe via
    // Interlocked because multiple async flows (Parallel.ForEach workers) can
    // encounter refusals concurrently.
    private int _refusalCount;

    // One verdict per bound assembly: the conflict diagnostic, or null when the
    // assembly is the supplied one or was never supplied. Every operand of every
    // disassembled method asks, so the file is compared once.
    private readonly ConcurrentDictionary<Assembly, string?> _verdicts = new();

    // Diagnostics keyed by their text, so a conflict met by many kernels is stated once.
    private readonly ConcurrentDictionary<string, byte> _conflicts = new();
    private readonly ConcurrentDictionary<string, byte> _suspects = new();
    private readonly ConcurrentDictionary<string, byte> _reported = new();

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
    /// Indicates whether any supplied reference was refused during this invocation.
    /// </summary>
    /// <remarks>
    /// Consulted by <c>Execute</c> in its <c>finally</c> block, so the build fails if
    /// any supplied assembly was refused — for a missing file, a version mismatch or
    /// unreadability — whichever way the invocation ended, including one abandoned by
    /// an exception raised while the load throw was landing in the compilation
    /// pipeline.
    /// </remarks>
    public bool HasRefusal => Volatile.Read(ref _refusalCount) > 0;

    /// <summary>
    /// Records a supplied reference that was looked up but could not be loaded.
    /// </summary>
    /// <remarks>
    /// <see cref="Find"/> records the refusals it detects itself. This covers the one
    /// refusal it cannot detect: a file that exists and answers the lookup, but whose
    /// <c>Assembly.LoadFrom</c> throws. The caller announces the diagnostic, because the
    /// set formats nothing; this only tallies it, so the build gate fails the invocation
    /// instead of letting ordinary probing stand in for the reference that was named.
    /// </remarks>
    public void RecordFailedResolution() => Interlocked.Increment(ref _refusalCount);

    /// <summary>
    /// Gets the diagnostics of supplied references that compiled code bound to a
    /// different assembly. Each one counts as a refusal.
    /// </summary>
    public IReadOnlyList<string> Conflicts => Sorted(_conflicts);

    /// <summary>
    /// Gets the diagnostics of conflicting references that a method which failed to
    /// resolve could have needed.
    /// </summary>
    /// <remarks>
    /// These are not refusals. The failure names no assembly, and a method that never
    /// reaches the output may fail harmlessly, so they only explain a build that
    /// aborts.
    /// </remarks>
    public IReadOnlyList<string> Suspects => Sorted(_suspects);

    /// <summary>
    /// Indicates whether <paramref name="message"/> has not been reported before.
    /// </summary>
    public bool IsFirstReport(string message) => _reported.TryAdd(message, 0);

    private static string[] Sorted(ConcurrentDictionary<string, byte> messages) =>
        [.. messages.Keys.Order(StringComparer.Ordinal)];

    /// <summary>
    /// Refuses the build when <paramref name="member"/> comes from an assembly other
    /// than the one supplied under the same simple name.
    /// </summary>
    /// <remarks>
    /// The runtime raises <see cref="AppDomain.AssemblyResolve"/> only for a request it
    /// cannot satisfy. When the compiler itself ships an assembly of the requested name
    /// at the same or a newer version, that copy binds and <see cref="Find"/> is never
    /// asked. Kernels would then be compiled from code the caller did not supply.
    /// <para>
    /// Only members that compiled code uses are checked. A project may reference
    /// another version of a library the compiler ships, and that is harmless while no
    /// kernel calls into it.
    /// </para>
    /// </remarks>
    /// <param name="member">The resolved type, method or field.</param>
    public void VerifyBinding(MemberInfo? member)
    {
        switch (member)
        {
            case null:
                return;
            case Type type:
                VerifyType(type);
                return;
            case MethodBase method:
                VerifyAssembly(method.Module.Assembly);
                if (method.DeclaringType is { } owner)
                    VerifyType(owner);
                if (method.IsGenericMethod)
                {
                    foreach (var argument in method.GetGenericArguments())
                        VerifyType(argument);
                }
                return;
            default:
                VerifyAssembly(member.Module.Assembly);
                if (member.DeclaringType is { } declaringType)
                    VerifyType(declaringType);
                return;
        }
    }

    private void VerifyType(Type type)
    {
        while (type.HasElementType)
            type = type.GetElementType()!;
        if (type.IsGenericParameter)
            return;

        VerifyAssembly(type.Assembly);
        if (type.IsConstructedGenericType)
        {
            foreach (var argument in type.GetGenericArguments())
                VerifyType(argument);
        }
    }

    private void VerifyAssembly(Assembly bound)
    {
        if (GetConflict(bound) is { } conflict && _conflicts.TryAdd(conflict, 0))
            Interlocked.Increment(ref _refusalCount);
    }

    /// <summary>
    /// Records the conflicting references of <paramref name="referrer"/> after one of
    /// its members failed to resolve.
    /// </summary>
    /// <param name="referrer">The assembly containing the unresolved member.</param>
    public void RecordSuspects(Assembly referrer)
    {
        if (IsFrameworkAssembly(referrer))
            return;

        var referenced = referrer.GetReferencedAssemblies()
            .Select(name => name.Name)
            .Where(name => name is not null && _pathsByIdentity.ContainsKey(name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (referenced.Count == 0)
            return;

        foreach (var loaded in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (referenced.Contains(loaded.GetName().Name) &&
                GetConflict(loaded) is { } conflict)
            {
                _suspects.TryAdd(conflict, 0);
            }
        }
    }

    /// <summary>
    /// Compares a bound assembly with the file supplied under its simple name.
    /// </summary>
    /// <param name="bound">The assembly the runtime bound.</param>
    /// <returns>
    /// The diagnostic when they differ; <see langword="null"/> when they are the same
    /// module or nothing was supplied under that name.
    /// </returns>
    private string? GetConflict(Assembly bound) =>
        _verdicts.GetOrAdd(bound, static (assembly, set) =>
        {
            var name = assembly.GetName();
            if (name.Name is null ||
                !set._pathsByIdentity.TryGetValue(name.Name, out var supplied) ||
                IsFrameworkAssembly(assembly))
            {
                return null;
            }

            var location = string.IsNullOrEmpty(assembly.Location)
                ? "an assembly without a file"
                : $"'{assembly.Location}'";
            try
            {
                // The module version id changes with the compiled content, so identical
                // copies in different places agree and equal version numbers alone do
                // not. ILGPU is the exception: the packaged compiler carries its own
                // build of it, so every project that uses the packages supplies a
                // different module and only the version tells them apart.
                var (version, moduleId) = ReadWithRetry(supplied, ReadModule);
                if (moduleId == assembly.ManifestModule.ModuleVersionId ||
                    assembly == typeof(ILGPU.Context).Assembly &&
                    version == name.Version)
                {
                    return null;
                }

                return
                    $"Supplied assembly '{supplied}' (version {version}) was not used. " +
                    $"The compiler had already bound '{name.Name}' to {location} " +
                    $"(version {name.Version}), which is a different build. Supply the " +
                    "build that ships with the compiler, or keep kernels from using " +
                    "this assembly.";
            }
            catch (Exception ex) when (ex is BadImageFormatException
                                           or IOException
                                           or UnauthorizedAccessException)
            {
                return
                    $"Could not compare supplied assembly '{supplied}' with " +
                    $"{location}, which the compiler bound for '{name.Name}': " +
                    ex.Message;
            }
        }, this);

    /// <summary>
    /// Determines whether an assembly belongs to the shared framework running this
    /// process.
    /// </summary>
    /// <remarks>
    /// Projects supply the framework's reference assemblies, which never match the
    /// implementation that runs, so comparing them would refuse every build.
    /// </remarks>
    private static bool IsFrameworkAssembly(Assembly assembly) =>
        !string.IsNullOrEmpty(assembly.Location) &&
        string.Equals(
            Path.GetDirectoryName(assembly.Location),
            Path.GetDirectoryName(typeof(object).Assembly.Location),
            StringComparison.Ordinal);

    private static (Version Version, Guid ModuleId) ReadModule(string path)
    {
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var image = new PEReader(stream);
        var metadata = image.GetMetadataReader();
        return (
            metadata.GetAssemblyDefinition().Version,
            metadata.GetGuid(metadata.GetModuleDefinition().Mvid));
    }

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
    /// names. A request that spells a path is not guessed at.
    /// <para>
    /// A request this set supplies but cannot serve sets <paramref name="refusal"/> and
    /// returns <see langword="null"/>, so the caller fails the build instead of quietly
    /// resolving somewhere else. Ordinary probing remains the answer only for a request
    /// naming an identity this set never supplied.
    /// </para>
    /// </remarks>
    public string? Find(string requestedName, out string? refusal)
    {
        refusal = null;
        var request = ParseDisplayName(requestedName);
        var simpleName = request?.Name ?? requestedName;

        // An identity this set never supplied is nobody's business here, so ordinary
        // probing answers it.
        if (!_pathsByIdentity.TryGetValue(simpleName, out var mapped))
            return null;

        // A file deleted after the set was built is a FAILURE, not a licence to probe.
        // The caller named this file, so dropping it would compile against whatever the
        // probing machinery finds instead — possibly a different build of the same
        // identity — and report success. Naming the path lets the caller see which
        // reference disappeared.
        if (!File.Exists(mapped))
        {
            refusal =
                $"Supplied assembly file is missing: '{mapped}'. " +
                "It was readable when the build collected its references.";
            Interlocked.Increment(ref _refusalCount);
            return null;
        }

        if (request?.Version is not { } requested)
            return mapped;

        // Read the version from the file that LoadFrom will open, not from a value
        // captured when the set was built.
        Version? supplied;
        try
        {
            supplied = ReadWithRetry(
                mapped, AssemblyName.GetAssemblyName).Version;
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
    /// Number of attempts <see cref="ReadWithRetry"/> makes at one path.
    /// </summary>
    /// <remarks>
    /// Three, sleeping 10 ms between them, so roughly 20 ms of patience in total.
    /// Long enough to bridge a
    /// peer releasing a write handle after copying a reference into place; short
    /// enough that a genuinely damaged file still fails promptly rather than
    /// stalling every build that resolves it.
    /// </remarks>
    private const int VersionReadAttempts = 3;

    /// <summary>
    /// Milliseconds slept between two <see cref="ReadWithRetry"/> attempts.
    /// </summary>
    private const int VersionReadDelayMilliseconds = 10;

    /// <summary>
    /// Reads from the supplied file at <paramref name="path"/>, retrying a TRANSIENT
    /// failure a bounded number of times.
    /// </summary>
    /// <remarks>
    /// <para>
    /// WHY RETRY AT ALL. <see cref="AssemblyName.GetAssemblyName"/> mmaps the
    /// file, and an antivirus scan or a peer still finishing a copy raises
    /// <see cref="IOException"/> for a file that is perfectly healthy. Treating
    /// that as definitive absence inflated the refusal tally STICKILY: the count
    /// is monotonic, so one unlucky read failed the whole build even though the
    /// very next attempt would have succeeded. Retrying separates a lock from a
    /// corrupted file without weakening either verdict.
    /// </para>
    /// <para>
    /// ONLY <see cref="IOException"/> IS RETRIED. A malformed image raises
    /// <see cref="BadImageFormatException"/> or <see cref="FileLoadException"/>,
    /// and a denied ACL raises <see cref="UnauthorizedAccessException"/>; none of
    /// those heal with repetition, so they propagate on the first attempt and the
    /// caller records the refusal exactly as before. Exhausting the retries
    /// rethrows the LAST exception, preserving the original diagnostic text.
    /// </para>
    /// </remarks>
    /// <param name="path">Absolute path to the supplied assembly.</param>
    /// <param name="read">Reads the wanted value from the path.</param>
    /// <returns>The value read from the file.</returns>
    /// <exception cref="BadImageFormatException">
    /// The file is not a managed image.
    /// </exception>
    /// <exception cref="FileLoadException">The image could not be opened.</exception>
    /// <exception cref="UnauthorizedAccessException">
    /// Access to the file was denied.
    /// </exception>
    /// <exception cref="IOException">
    /// The file stayed locked across every attempt.
    /// </exception>
    internal static T ReadWithRetry<T>(string path, Func<string, T> read)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return read(path);
            }
            catch (IOException ex) when (ex is not FileLoadException &&
                                        attempt < VersionReadAttempts)
            {
                Thread.Sleep(VersionReadDelayMilliseconds);
            }
        }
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
