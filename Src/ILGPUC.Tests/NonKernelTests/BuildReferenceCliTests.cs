// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BuildReferenceCliTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Runs the built <c>ilgpuc build</c> command to test how it treats the references it is
/// given. Tests of the reference list compile a source without kernels. Tests of loading
/// and binding compile a kernel that calls into a supplied library.
/// </summary>
public sealed class BuildReferenceCliTests
{
    /// <summary>
    /// A minimal ELF header. It is native, and it is not a managed assembly.
    /// </summary>
    private static readonly byte[] ElfBytes =
        [0x7F, 0x45, 0x4C, 0x46, 2, 1, 1, 0, 0, 0, 0, 0];

    private static readonly string ManagedReference =
        typeof(ILGPU.Index1D).Assembly.Location;

    [Fact]
    public async Task NativeEntryAmongManagedReferencesIsSkippedWithWarning()
    {
        var root = NewWorkDirectory();
        try
        {
            var native = Path.Combine(root, "libshim.so");
            File.WriteAllBytes(native, ElfBytes);

            var result = await RunBuildAsync(root, [native, ManagedReference]);

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("Skipping native reference", result.StdErr);
            Assert.Contains(native, result.StdErr);
            Assert.Contains("No kernel launch sites found", result.StdOut);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task TruncatedManagedEntryFailsTheBuildEvenWithValidPeers()
    {
        var root = NewWorkDirectory();
        try
        {
            // A managed copy cut short keeps its PE header, so it looks like a PE image.
            // Skipping it would let the build succeed without a reference the caller
            // named, so it must fail instead.
            var truncated = Path.Combine(root, "Truncated.dll");
            var bytes = File.ReadAllBytes(ManagedReference);
            File.WriteAllBytes(truncated, bytes[..1024]);

            // The peer carries a different identity, so only the classifier's refusal can
            // fail the build. A same-identity peer would trip the ambiguity guard instead
            // and pass for the wrong reason.
            var peer = typeof(BuildReferenceCliTests).Assembly.Location;
            var result = await RunBuildAsync(root, [truncated, peer]);

            Assert.Equal(1, result.ExitCode);
            Assert.Contains(truncated, result.StdErr);
            Assert.Contains(
                "neither a managed assembly nor a recognized native binary",
                result.StdErr);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task TwoFilesWithOneIdentityFailTheBuildNamingBoth()
    {
        var root = NewWorkDirectory();
        try
        {
            var first = Path.Combine(root, "a", "ILGPU.dll");
            var second = Path.Combine(root, "b", "ILGPU.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(first)!);
            Directory.CreateDirectory(Path.GetDirectoryName(second)!);
            File.Copy(ManagedReference, first);
            File.Copy(ManagedReference, second);

            var result = await RunBuildAsync(root, [first, second]);

            Assert.Equal(1, result.ExitCode);
            Assert.Contains("Ambiguous reference", result.StdErr);
            Assert.Contains(first, result.StdErr);
            Assert.Contains(second, result.StdErr);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task TwoSpellingsOfOneFileAreAcceptedAsOneReference()
    {
        var root = NewWorkDirectory();
        try
        {
            // A '..' detour reaches the same file, and normalization makes both spellings
            // one full path, so the build must accept them without an ambiguity error.
            var directory = Path.GetDirectoryName(ManagedReference)!;
            var detour = Path.Combine(
                directory,
                "..",
                Path.GetFileName(directory),
                Path.GetFileName(ManagedReference));

            var result = await RunBuildAsync(root, [ManagedReference, detour]);

            Assert.Equal(0, result.ExitCode);
            Assert.DoesNotContain("Ambiguous reference", result.StdErr);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task OnlyNativeReferencesNamedFailsInsteadOfFallingBack()
    {
        var root = NewWorkDirectory();
        try
        {
            var native = Path.Combine(root, "libshim.so");
            File.WriteAllBytes(native, ElfBytes);

            var result = await RunBuildAsync(root, [native]);

            // With every named reference skipped, the platform fallback must not take
            // over and compile against the tool's own ILGPU.
            Assert.Equal(1, result.ExitCode);
            Assert.Contains(
                "none of the named references is a managed assembly",
                result.StdErr);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ColonInFileNameFailsThroughExistenceBranch()
    {
        var root = NewWorkDirectory();
        try
        {
            // Modern .NET path APIs tolerate wildcards, quotes and colons, so
            // GetFullPath accepts 'Evil:name.dll'; File.Exists is what refuses
            // it. The build must report the offending reference through the
            // existence branch instead of falling through to a confusing
            // downstream failure.
            var bogus = Path.Combine(root, "Evil:name.dll");

            var result = await RunBuildAsync(root, [bogus]);

            Assert.Equal(1, result.ExitCode);
            Assert.Contains(bogus, result.StdErr);
            Assert.Contains(
                "Referenced assembly file not found",
                result.StdErr);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void NormalizeReferencePath_TrimsExactlyOneSafeSeparator()
    {
        // A directory spelling sheds exactly ONE trailing separator.
        var rooted = Path.GetTempPath();
        Assert.Equal(
            rooted.TrimEnd(Path.DirectorySeparatorChar),
            Program.NormalizeReferencePath(rooted));

        // Interior duplicated separators are SQUEEZED by GetFullPath before
        // the trim logic runs, so '<temp>//<sep>' converges to the same
        // canonical spelling as the single-spelling input. That convergence
        // is precisely what the reference dedupe depends on.
        var interiorDouble = rooted + Path.DirectorySeparatorChar +
                             Path.DirectorySeparatorChar;
        Assert.Equal(
            Program.NormalizeReferencePath(rooted),
            Program.NormalizeReferencePath(interiorDouble));
    }

    [Fact]
    public void NormalizeReferencePath_RootKeepsItsSeparator()
    {
        // '/' expands to itself and must SURVIVE: stripping it yields '' —
        // which is EMPTY, and GetFullPath rejects empties outright. Holds on
        // every host. (UNC-style '//srv/' is NOT asserted: GetFullPath
        // COLLAPSES the doubled prefix to '/srv/' before any trim logic
        // runs, so the collapse is the framework's doing, not ours —
        // verified empirically on macOS.)
        Assert.Equal("/", Program.NormalizeReferencePath("/"));
    }

    [Fact]
    public void NormalizeReferencePath_VolumeSpellingExpandsConsistently()
    {
        // Driven through the REAL expansion so the expectation holds on every
        // host. On Windows 'C:\' expands to a VOLUME ROOT, and naive stripping
        // would yield 'C:' — a RELATIVE path pointing at the current directory
        // of that volume, silently relocating the reference — so the guard
        // keeps the separator. On POSIX GetFullPath treats 'C:\' as an
        // ordinary segment (backslashes are not separators), so the expansion
        // simply ends in '\' and the single trim applies. Either way the
        // result must equal the expansion minus AT MOST one trailing
        // separator — never a bare volume identifier.
        const string volumeRoot = @"C:\";
        var expanded = Path.GetFullPath(volumeRoot);
        var normalized = Program.NormalizeReferencePath(volumeRoot);

        var isRootLike = expanded.Length == 3 &&
            expanded[1] == ':' &&
            expanded[2] == Path.DirectorySeparatorChar;

        if (isRootLike)
            Assert.Equal(expanded, normalized);
        else
            Assert.Equal(
                expanded.TrimEnd(Path.DirectorySeparatorChar),
                normalized);
    }

    [Fact]
    public void NormalizeReferencePath_RejectsUnusableInputs()
    {
        // Embedded NUL: the exact input the CLI test drives end-to-end.
        Assert.Throws<ArgumentException>(() =>
            Program.NormalizeReferencePath("bad\0path.dll"));

        // Empty string: GetFullPath rejects it before any trim logic runs.
        Assert.Throws<ArgumentException>(() =>
            Program.NormalizeReferencePath(string.Empty));
    }

    /// <summary>
    /// The volume-root guard protects a bare volume identifier on ANY host.
    /// </summary>
    /// <remarks>
    /// The guard decides purely from CHARACTERS handed to it, so this theory feeds
    /// it synthetic inputs and behaves identically wherever it runs. Driving the
    /// real <see cref="System.IO.Path.GetFullPath"/> instead would prove almost
    /// nothing here: on POSIX a backslash is an ordinary segment character, so
    /// <c>C:\</c> never expands to a volume root and the guard is dormant.
    /// </remarks>
    [Theory]
    // Bare volume identifiers: KEEP. Dropping the separator turns the volume
    // root into that volume's current directory.
    [InlineData(@"C:", ':', '\\', true)]
    [InlineData(@"d:", ':', '/', true)]
    // A volume identifier is exactly TWO characters: a longer path that merely
    // ENDS in the volume separator is ordinary content and trims.
    [InlineData(@"dir:C", ':', '\\', false)]
    // Ordinary rooted paths: TRIM. The candidate has ALREADY had its trailing
    // separator removed, so its last character is ordinary content.
    [InlineData(@"/usr", '/', '/', false)]
    [InlineData(@"C:\dir", ':', '\\', false)]
    [InlineData(@"relative/dir", '/', '/', false)]
    // Doubled separators straddling the cut: KEEP. The RETAINED character is
    // itself a separator — that adjacency is the signal, which is why "/usr"
    // above trims despite being rooted. Candidates satisfy the precondition
    // (trailing separator already removed): "//" came from an original path
    // ending in two separators, "/srv/" from one ending in a doubled interior
    // pair. Lengths stay >= 2 because the CALLER discards candidates of length
    // <= 1 before consulting this guard.
    // ATTRIBUTION NOTE for the "/" , "/" pairing: the VOLUME arm is tested FIRST
    // and fires on a two-character candidate whose second character equals the
    // volume separator, so "//" is answered TRUE by the VOLUME arm and never
    // reaches the separator arm below. Expected value is unchanged either way;
    // only the deciding arm differs. "/srv/" (five characters) misses the volume
    // arm on LENGTH and is genuinely decided by the separator arm.
    [InlineData("//", '/', '/', true)]
    [InlineData("/srv/", '/', '/', true)]
    // A REAL UNC share root does NOT trip this arm: GetFullPath collapses the
    // doubled prefix before the guard runs, leaving "\server\share" whose last
    // character is ordinary content, so it trims like any other rooted path.
    [InlineData(@"\server\share", '\\', '\\', false)]
    // Degenerate shapes: TRIM (never mistaken for a volume identifier).
    [InlineData(":", ':', '\\', false)]
    [InlineData("", '/', '/', false)]
    [InlineData("C", ':', '\\', false)]
    public void StrandsRootIdentifier_ClassifiesSyntheticShapes(
        string candidate, char volumeSeparator, char directorySeparator,
        bool expected)
    {
        Assert.Equal(
            expected,
            Program.StrandsRootIdentifier(candidate,
                                          directorySeparator,
                                          volumeSeparator));
    }

    /// <summary>
    /// The guard consults the VOLUME separator, not the directory one.
    /// </summary>
    /// <remarks>
    /// Guards against conflating the two characters: were the volume arm keyed
    /// off the directory separator, <c>"C:"</c> would classify differently on a
    /// host whose separators coincide.
    /// </remarks>
    [Fact]
    public void StrandsRootIdentifier_DistinguishesSeparators()
    {
        // Same string, different separator pairing: the volume arm keys off
        // the SECOND character being the volume separator.
        Assert.True(Program.StrandsRootIdentifier("C:", '\\', ':'));
        Assert.False(Program.StrandsRootIdentifier("C:", '\\', ';'));

        // A lone separator character is TOO SHORT to be a volume identifier
        // (needs a letter plus the separator), so it trims.
        Assert.False(Program.StrandsRootIdentifier("\\", '\\', ':'));
    }

    [Fact]
    public async Task Build_SourceWithTrailingSeparator_IsReadFromNormalizedPath()
    {
        // The existence probe and the read must use the same normalized path:
        // the raw spelling "Probe.cs/" names no readable file.
        var root = NewWorkDirectory();
        try
        {
            var result = await RunBuildAsync(
                root,
                [],
                argumentSuffix: Path.DirectorySeparatorChar.ToString());
            var output = result.StdOut + result.StdErr;

            Assert.True(result.ExitCode == 0, output);
            Assert.DoesNotContain("Unhandled exception", output);
            Assert.DoesNotContain("Source file not found", output);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// A reference carrying a TRAILING DIRECTORY SEPARATOR still resolves.
    /// </summary>
    /// <remarks>
    /// The reference loop normalizes each path, but the normalized result used to
    /// reach only the dedupe set and the identity list. The existence probe, the
    /// identity read, the native classifier and the metadata reference all
    /// received the RAW spelling, so <c>--references lib.dll/</c> died with
    /// "Referenced assembly file not found" even though the file existed. This
    /// mirrors the source-side counterpart above, which already normalized.
    /// </remarks>
    [Fact]
    public async Task Build_ReferenceWithTrailingSeparator_ResolvesViaNormalizedName()
    {
        var root = NewWorkDirectory();
        try
        {
            var reference = ManagedReference + Path.DirectorySeparatorChar;

            var result = await RunBuildAsync(root, [reference]);
            var output = result.StdOut + result.StdErr;

            Assert.True(result.ExitCode == 0, output);
            Assert.DoesNotContain("Referenced assembly file not found", output);
            Assert.DoesNotContain("neither a managed assembly nor", output);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// A source file whose name carries EXTRA dots is still read and compiled.
    /// </summary>
    /// <remarks>
    /// <c>--compile-items</c> takes arbitrary paths, and a real project happily
    /// names sources such as <c>Foo.Bar.cs</c> or <c>Widget.generated.cs</c>. The
    /// path reaches the build through <c>NormalizeReferencePath</c>, which trims
    /// ONE trailing SEPARATOR and must not mistake an interior dot for an
    /// extension boundary — treating <c>.Bar.cs</c> as anything other than part of
    /// the file name would discard a legitimate source and then report "no valid
    /// source files found", failing a build that ought to succeed.
    /// </remarks>
    [Fact]
    public async Task DottedSourceNameIsStillParsedAsACSharpSource()
    {
        var root = NewWorkDirectory();
        try
        {
            // The suffix inserts an extra segment before the extension, so the
            // file written and named on the command line is Probe.Extra.cs.
            var result = await RunBuildAsync(
                root, [], sourceSuffix: ".Extra");

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("No kernel launch sites found", result.StdOut);
            Assert.DoesNotContain("No valid source files found", result.StdErr);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// A recorded refusal yields exit code 1 whatever the build body returned,
    /// including the success code of the no-launch-site exit.
    /// </summary>
    /// <remarks>
    /// The body activates the set in a scope that ends before the body returns,
    /// as the build does, so a gate that consulted the ambient set instead of the
    /// instance would miss the refusal.
    /// </remarks>
    [Theory]
    [InlineData(0, true, 1)]
    [InlineData(1, true, 1)]
    [InlineData(0, false, 0)]
    [InlineData(1, false, 1)]
    public async Task ExecuteGatedAsync_RefusalRaisesEveryExit(
        int bodyCode, bool refuse, int expected)
    {
        var set = NewSuppliedSet(out var identity);
        using var error = new StringWriter();

        var exitCode = await Program.ExecuteGatedAsync(
            () => Task.FromResult(RunScoped(set, identity, refuse, bodyCode)),
            () => set,
            error);

        Assert.Equal(expected, exitCode);
        Assert.Equal(refuse, error.ToString().Contains("were refused"));
    }

    /// <summary>
    /// A frontend refusal about a kernel entry point becomes one diagnostic line
    /// and exit code 1 instead of an escaping stack trace.
    /// </summary>
    /// <remarks>
    /// The frontend raises <see cref="InvalidOperationException"/> for an entry
    /// point that is already external or undisassemblable. Left untranslated the
    /// exception unwinds past <c>Program.Main</c> and prints a stack trace, which
    /// blames the TOOL for a defect in the caller's source.
    /// <para>
    /// Driven through the gate with the REAL message text rather than a stand-in,
    /// so the sentinel phrases the translator matches are the ones the frontend
    /// actually emits.
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData("'K.E' is already marked external and therefore cannot serve " +
                "as a kernel entry point.")]
    [InlineData("'K.E' could not be disassembled, so it cannot serve as a " +
                "kernel entry point.")]
    public async Task ExecuteGatedAsync_TranslatesEntryPointRefusal(string message)
    {
        using var error = new StringWriter();

        var exitCode = await Program.ExecuteGatedAsync(
            () => throw new InvalidOperationException(message),
            () => null,
            error);

        Assert.Equal(1, exitCode);
        Assert.Contains("Error: ", error.ToString());
        Assert.Contains("cannot serve as a kernel entry point", error.ToString());

        // A stack trace is the failure mode this replaces.
        Assert.DoesNotContain("at ILGPUC.", error.ToString());
    }

    /// <summary>
    /// An exception the translator does not recognise keeps propagating.
    /// </summary>
    /// <remarks>
    /// Guards the opposite error: laundering every
    /// <see cref="InvalidOperationException"/> into a polite one-liner would
    /// dress genuine internal inconsistencies up as user mistakes and bury the
    /// fault. Only the messages naming a caller-side defect are translated.
    /// </remarks>
    [Fact]
    public async Task ExecuteGatedAsync_UnrelatedExceptionsStillPropagate()
    {
        using var error = new StringWriter();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Program.ExecuteGatedAsync(
                () => throw new InvalidOperationException(
                    "Some internal invariant was violated."),
                () => null,
                error));

        Assert.Equal("", error.ToString());
    }

    /// <summary>
    /// An exception that follows a refusal is reported as one line, after the cause.
    /// </summary>
    [Fact]
    public async Task ExecuteGatedAsync_RefusalIsReportedWhenTheBuildThrows()
    {
        var set = NewSuppliedSet(out var identity);
        using var error = new StringWriter();

        var exitCode = await Program.ExecuteGatedAsync(
            () =>
            {
                RunScoped(set, identity, refuse: true, code: 0);
                throw new NotSupportedException("no emittable implementation");
            },
            () => set,
            error);

        Assert.Equal(1, exitCode);
        Assert.Contains("Error: no emittable implementation", error.ToString());
        Assert.Contains("were refused", error.ToString());
        Assert.DoesNotContain("   at ", error.ToString());
    }

    /// <summary>
    /// Cancellation is not a build failure, so a refusal must not swallow it.
    /// </summary>
    [Fact]
    public async Task ExecuteGatedAsync_CancellationPropagatesAfterARefusal()
    {
        var set = NewSuppliedSet(out var identity);
        using var error = new StringWriter();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => Program.ExecuteGatedAsync(
                () =>
                {
                    RunScoped(set, identity, refuse: true, code: 0);
                    throw new OperationCanceledException();
                },
                () => set,
                error));

        Assert.Contains("were refused", error.ToString());
    }

    /// <summary>
    /// A supplied set without a refusal or suspect leaves an internal fault visible.
    /// </summary>
    [Fact]
    public async Task ExecuteGatedAsync_InternalFaultPropagatesWithCleanReferences()
    {
        var set = NewSuppliedSet(out _);
        using var error = new StringWriter();

        await Assert.ThrowsAsync<NullReferenceException>(
            () => Program.ExecuteGatedAsync(
                () => throw new NullReferenceException(), () => set, error));

        Assert.Equal("", error.ToString());
    }

    /// <summary>
    /// A supplied reference older than the version a dependent requires fails the
    /// build and names the refusal.
    /// </summary>
    /// <remarks>
    /// Exercises the resolver through a real compilation: the consumer demands a newer
    /// version than the supplied file offers, so the refusal is the only defence
    /// standing between the build and a silently older binding.
    /// </remarks>
    [Fact]
    public async Task Build_RefusedSuppliedReference_FailsAndReportsTheRefusal()
    {
        var root = NewWorkDirectory();
        try
        {
            var platform = PlatformReferences();
            var older = EmitLibrary(root, "older", "Probed.Dependency",
                Versioned("1.0.0.0"), platform);
            var newer = EmitLibrary(root, "newer", "Probed.Dependency",
                Versioned("2.0.0.0"), platform);
            var consumer = EmitLibrary(root, "consumer", "Probed.Consumer",
                ConsumerSource, [.. platform, newer]);

            var result = await RunBuildAsync(
                root,
                [.. platform, older, consumer],
                sourceText: LaunchingSource);
            var output = result.StdOut + result.StdErr;

            Assert.True(result.ExitCode == 1, output);
            Assert.Contains("requires version 2.0.0.0", output);
            AssertRefused(root, output);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// A kernel compiles from the body of the library it was supplied.
    /// </summary>
    /// <remarks>
    /// The control for the refusal tests below, which differ from this one only in the
    /// library they supply.
    /// </remarks>
    [Fact]
    public async Task Build_LoadableSuppliedReference_CompilesItsBody()
    {
        var root = NewWorkDirectory();
        try
        {
            var result = await BuildAgainstDependencyAsync(
                root, "Probed.Dependency", Versioned("1.0.0.0"));
            var output = result.StdOut + result.StdErr;

            Assert.True(result.ExitCode == 0, output);
            Assert.Contains(SuppliedConstant, ReadGeneratedSources(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// A supplied managed assembly the runtime cannot load fails the build, names the
    /// file and returns a nonzero exit code.
    /// </summary>
    /// <remarks>
    /// The runtime refuses to load an assembly marked as a reference assembly. Its
    /// metadata is intact, so the file passes every check on the reference list and
    /// fails only when the kernel needs it.
    /// </remarks>
    [Fact]
    public async Task Build_UnloadableSuppliedReference_FailsAndNamesTheFile()
    {
        var root = NewWorkDirectory();
        try
        {
            var result = await BuildAgainstDependencyAsync(
                root,
                "Probed.Dependency",
                "[assembly: System.Runtime.CompilerServices.ReferenceAssembly] " +
                Versioned("1.0.0.0"));
            var output = result.StdOut + result.StdErr;
            var diagnostic =
                $"Could not load supplied reference '{DependencyPath(root)}'";

            Assert.True(result.ExitCode == 1, output);
            Assert.Contains(diagnostic, result.StdErr);
            Assert.Equal(2, result.StdErr.Split(diagnostic).Length);
            AssertRefused(root, output);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Pins WHEN a supplied reference can be refused, across the combinations of
    /// launch-site presence and reference usability.
    /// </summary>
    /// <remarks>
    /// A review concluded that a build with no launch sites could record a refusal
    /// and still write a manifest, poisoning MSBuild's incremental state. That
    /// conclusion was WRONG, and this theory is what makes staying wrong impossible.
    /// <para>
    /// The only route to <c>MarkSuppliedFailure</c> is the
    /// <see cref="AppDomain.AssemblyResolve"/> handler, which fires when the temp
    /// assembly is loaded — strictly AFTER the zero-launch-site early return. A
    /// build with no launch sites therefore never reaches the loader and can never
    /// record a refusal, so no ordering of the refusal gate can rescue it.
    /// </para>
    /// <para>
    /// Rows that EXPECT a refusal must also assert the manifest is absent, and rows
    /// that expect NONE must assert the opposite. Pinning both directions is the
    /// point: a test that only checks the refusal half would pass equally well if
    /// every build started emitting manifests.
    /// </para>
    /// </remarks>
    [Theory]
    // Kernel disassembles against the supplied assembly: the loader runs, the
    // reference assembly is refused, and nothing is written.
    [InlineData(LoadScenario.Refused, LaunchSite.Yes, ExpectedOutcome.Refused)]
    [InlineData(LoadScenario.Refused, LaunchSite.No, ExpectedOutcome.Accepted)]
    // Usable supplied assembly: the loader runs and succeeds, so no refusal arises
    // whether or not a kernel was found.
    [InlineData(LoadScenario.Usable, LaunchSite.Yes, ExpectedOutcome.Accepted)]
    [InlineData(LoadScenario.Usable, LaunchSite.No, ExpectedOutcome.Accepted)]
    public async Task SuppliedReferenceRefusal_DependsOnLoaderReach(
        LoadScenario scenario, LaunchSite launchSite, ExpectedOutcome expected)
    {
        var root = NewWorkDirectory();
        try
        {
            var platform = PlatformReferences();
            var dependency = EmitLibrary(
                root, "dependency", "Probed.Dependency",
                scenario == LoadScenario.Refused
                    ? "[assembly: System.Runtime.CompilerServices.ReferenceAssembly] " +
                        Versioned("1.0.0.0")
                    : Versioned("1.0.0.0"),
                platform);
            var consumer = EmitLibrary(
                root, "consumer", "Probed.Consumer", ConsumerSource,
                [.. platform, dependency]);

            var result = await RunBuildAsync(
                root, [.. platform, dependency, consumer],
                sourceText: launchSite == LaunchSite.Yes
                    ? LaunchingSource
                    : HostOnlySource);
            var output = result.StdOut + result.StdErr;

            if (expected == ExpectedOutcome.Refused)
            {
                Assert.True(result.ExitCode == 1, output);
                Assert.Contains(
                    $"Could not load supplied reference '{DependencyPath(root)}'",
                    result.StdErr);
                AssertRefused(root, output);
            }
            else
            {
                Assert.True(result.ExitCode == 0, output);
                Assert.DoesNotContain(
                    "Could not load supplied reference", result.StdErr);
                Assert.DoesNotContain(
                    "supplied references were refused", output);

                // The inverse pin. A build that reaches the loader and succeeds must
                // still produce a manifest, or the refusal-half assertions above
                // would be satisfiable by a build that simply never writes one.
                Assert.True(
                    File.Exists(ManifestPath(root)),
                    $"Expected a manifest for {scenario}/{launchSite}." +
                    Environment.NewLine + output);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Whether the supplied reference can be loaded by the runtime.</summary>
    public enum LoadScenario
    {
        /// <summary>
        /// Marked as a reference assembly; the runtime refuses to load it.
        /// </summary>
        Refused,

        /// <summary>An ordinary assembly the runtime loads happily.</summary>
        Usable,
    }

    /// <summary>Whether the source contains a kernel launch site.</summary>
    public enum LaunchSite
    {
        Yes,
        No,
    }

    /// <summary>The build outcome a scenario is expected to produce.</summary>
    public enum ExpectedOutcome
    {
        Refused,
        Accepted,
    }

    /// <summary>
    /// A supplied reference that cannot be loaded is recorded as a refusal.
    /// </summary>
    /// <remarks>
    /// Covers the corrected contract directly: a load failure absorbed by the resolve
    /// handler must still fail the build, because returning <see langword="null"/>
    /// hands the request back to ordinary probing and the build can then succeed
    /// against a reference the caller never got.
    /// <para>
    /// <see cref="Build_UnloadableSuppliedReference_FailsAndNamesTheFile"/> covers a
    /// real load failure.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ExecuteGatedAsync_LoadFailureRaisesTheExitCode()
    {
        var set = NewSuppliedSet(out _);
        using var error = new StringWriter();

        var exitCode = await Program.ExecuteGatedAsync(
            () => Task.FromResult(LoadFailureBody(set)),
            () => set,
            error);

        Assert.Equal(1, exitCode);
        Assert.Contains("were refused", error.ToString());
    }

    /// <summary>
    /// A supplied reference that vanishes before resolution is refused, not probed.
    /// </summary>
    /// <remarks>
    /// The complement of <see cref="ColonInFileNameFailsThroughExistenceBranch"/>:
    /// that one covers a path that never existed, this one a path that existed when
    /// the build took inventory and was removed before the resolver saw it. Ordinary
    /// probing must not paper over the disappearance.
    /// <para>
    /// LIMITATION: driven through the set rather than through a real disappearing file
    /// raced against a build, which cannot be timed deterministically from here.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task VanishedSuppliedReferenceIsRefusedRatherThanProbedAway()
    {
        var root = NewWorkDirectory();
        try
        {
            var doomed = Path.Combine(root, "Vanishing.Reference.dll");
            File.Copy(ManagedReference, doomed);
            var set = SuppliedReferenceSet.TryCreate(
                [("Vanishing.Reference", doomed)], out _)!;

            Assert.Equal(doomed, set.Find("Vanishing.Reference", out _));

            File.Delete(doomed);
            Assert.Null(set.Find("Vanishing.Reference", out var refusal));
            Assert.Contains(doomed, refusal);
            Assert.True(set.HasRefusal);

            using var error = new StringWriter();
            var exitCode = await Program.ExecuteGatedAsync(
                () => Task.FromResult(0), () => set, error);

            Assert.Equal(1, exitCode);
            Assert.Contains("were refused", error.ToString());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// A supplied assembly fails the build when the compiler has already bound another
    /// assembly of that name.
    /// </summary>
    /// <remarks>
    /// The compiler uses <c>System.CommandLine</c> to read its arguments, so its copy is
    /// loaded before any reference is looked at. The runtime binds that copy to an older
    /// request without asking the build, and rejects a newer request because a process
    /// holds one assembly per name.
    /// </remarks>
    [Theory]
    [InlineData("1.0.0.0")]
    [InlineData("99.0.0.0")]
    public async Task Build_ReferenceConflictingWithLoadedAssembly_FailsAndNamesIt(
        string version)
    {
        var root = NewWorkDirectory();
        try
        {
            var result = await BuildAgainstDependencyAsync(
                root, "System.CommandLine", Versioned(version));
            var output = result.StdOut + result.StdErr;

            Assert.True(result.ExitCode == 1, output);
            Assert.Contains(DependencyPath(root, "System.CommandLine"), result.StdErr);
            Assert.DoesNotContain("Unhandled exception", output);
            Assert.False(File.Exists(ManifestPath(root)), output);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// A different build of an assembly the compiler ships fails the build even though
    /// every member the kernel needs exists in both.
    /// </summary>
    /// <remarks>
    /// This conflict raises no exception: without the check the kernel is compiled from
    /// the compiler's own copy and the build succeeds. The supplied file is the shipped
    /// one with a new module version id, which is what any rebuild produces.
    /// </remarks>
    [Fact]
    public async Task Build_DifferentBuildOfShippedAssembly_IsNotSilentlyReplaced()
    {
        var root = NewWorkDirectory();
        try
        {
            var shipped = typeof(SyntaxFacts).Assembly.Location;
            var rebuilt = Path.Combine(root, "rebuilt", Path.GetFileName(shipped));
            Directory.CreateDirectory(Path.GetDirectoryName(rebuilt)!);
            WriteWithNewModuleId(shipped, rebuilt);

            var result = await RunBuildAsync(
                root,
                [.. PlatformReferences(), typeof(SyntaxTree).Assembly.Location, rebuilt],
                sourceText: LaunchingSource.Replace(
                    "Consumer.Value(i)",
                    "Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsNewLine((char)i.X)" +
                    " ? 1 : 0"));
            var output = result.StdOut + result.StdErr;

            Assert.True(result.ExitCode == 1, output);
            Assert.Contains($"Supplied assembly '{rebuilt}'", result.StdErr);
            Assert.Contains("was not used", result.StdErr);
            AssertRefused(root, output);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// ILGPU is compared by version, not by module version id.
    /// </summary>
    /// <remarks>
    /// The packaged compiler contains its own build of ILGPU, so the copy a project
    /// supplies from the ILGPU package never has the same module version id.
    /// </remarks>
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task Build_RebuiltILGPU_IsRefusedOnlyWhenItsVersionDiffers(
        bool changeVersion, int expectedExitCode)
    {
        var root = NewWorkDirectory();
        try
        {
            var rebuilt = Path.Combine(root, "rebuilt", "ILGPU.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(rebuilt)!);
            WriteWithNewModuleId(ManagedReference, rebuilt, changeVersion);

            var result = await RunBuildAsync(
                root,
                [.. PlatformReferences().Where(p => p != ManagedReference), rebuilt],
                sourceText: SelfContainedLaunchingSource);
            var output = result.StdOut + result.StdErr;

            Assert.True(result.ExitCode == expectedExitCode, output);
            Assert.Equal(changeVersion, output.Contains(
                $"Supplied assembly '{rebuilt}'", StringComparison.Ordinal));
            Assert.Equal(!changeVersion, File.Exists(ManifestPath(root)));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// An unsupported use of <c>Atomic.MakeAtomic</c> is reported as one line.
    /// </summary>
    [Fact]
    public async Task Build_UsedMakeAtomicResult_IsReportedWithoutAStackTrace()
    {
        var root = NewWorkDirectory();
        try
        {
            var result = await RunBuildAsync(
                root,
                PlatformReferences(),
                sourceText: LaunchingSource
                    .Replace("ArrayView1D<int,", "ArrayView1D<float,")
                    .Replace("Allocate1D<int>", "Allocate1D<float>")
                    .Replace(
                        "d[i] = Consumer.Value(i);",
                        "d[i] = Atomic.MakeAtomic(ref d[0], 1.0f, (x, y) => x + y, " +
                        "(ref float t, float c, float v) => " +
                        "Atomic.CompareExchange(ref t, c, v));"));
            var output = result.StdOut + result.StdErr;

            Assert.True(result.ExitCode == 1, output);
            Assert.Contains("the result of Atomic.MakeAtomic is used", result.StdErr);
            Assert.DoesNotContain("   at ", output);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// A stderr that rejects writes hides neither the refusal nor the exception.
    /// </summary>
    [Fact]
    public async Task ExecuteGatedAsync_BrokenErrorWriterKeepsTheOutcome()
    {
        var set = NewSuppliedSet(out var identity);
        using var error = new BrokenWriter();

        var exitCode = await Program.ExecuteGatedAsync(
            () => Task.FromResult(RunScoped(set, identity, refuse: true, code: 0)),
            () => set,
            error);
        Assert.Equal(1, exitCode);

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            Program.ExecuteGatedAsync(
                () => throw new OperationCanceledException(), () => set, error));
    }

    private sealed class BrokenWriter : StringWriter
    {
        public override Task WriteLineAsync(string? value) =>
            throw new IOException("The pipe is broken.");
    }

    /// <summary>
    /// An identical copy of a shipped assembly is accepted from any location.
    /// </summary>
    /// <remarks>
    /// Every consumer project supplies ILGPU from its package folder while the compiler
    /// runs its own copy, so comparing paths would refuse ordinary builds.
    /// </remarks>
    [Fact]
    public async Task Build_IdenticalCopyOfShippedAssembly_IsAccepted()
    {
        var root = NewWorkDirectory();
        try
        {
            var copy = Path.Combine(root, "copy", "ILGPU.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(ManagedReference, copy);

            var result = await RunBuildAsync(
                root,
                [.. PlatformReferences().Where(p => p != ManagedReference), copy],
                sourceText: SelfContainedLaunchingSource);
            var output = result.StdOut + result.StdErr;

            Assert.True(result.ExitCode == 0, output);
            Assert.True(File.Exists(ManifestPath(root)), output);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// A conflicting reference that no kernel uses does not fail the build.
    /// </summary>
    /// <remarks>
    /// MSBuild supplies every reference of the project. An application may parse its own
    /// arguments with another version of <c>System.CommandLine</c>.
    /// </remarks>
    [Fact]
    public async Task Build_ConflictingReferenceUsedOnlyByHostCode_IsAccepted()
    {
        var root = NewWorkDirectory();
        try
        {
            var platform = PlatformReferences();
            var library = EmitLibrary(root, "dependency", "System.CommandLine",
                Versioned("1.0.0.0"), platform);

            var result = await RunBuildAsync(
                root,
                [.. platform, library],
                sourceText: SelfContainedLaunchingSource +
                    "public static class Host { public static int Run() => " +
                    "Dependency.Increment(1); }");
            var output = result.StdOut + result.StdErr;

            Assert.True(result.ExitCode == 0, output);
            Assert.DoesNotContain("Error:", output);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Mimics a build body whose supplied reference failed to load.
    /// </summary>
    /// <remarks>
    /// The body returns 0, the code a build with no launch sites returns, so the only
    /// thing able to raise the exit code is the recorded refusal.
    /// </remarks>
    private static int LoadFailureBody(SuppliedReferenceSet set)
    {
        using var scope = SuppliedReferenceSet.Activate(set);
        set.RecordFailedResolution();
        return 0;
    }

    /// <summary>
    /// The library constant that shows up in a kernel compiled from the supplied body.
    /// </summary>
    private const string SuppliedConstant = "7340041";

    private const string ConsumerSource =
        "public static class Consumer { public static int Value(int x) " +
        "=> Dependency.Increment(x); }";

    private static readonly string SelfContainedLaunchingSource =
        LaunchingSource.Replace("Consumer.Value(i)", "i.X + 1");

    /// <summary>
    /// A source with NO launch site that nonetheless names the supplied assembly.
    /// </summary>
    /// <remarks>
    /// The reference is mentioned so the build cannot dismiss it as irrelevant, while
    /// the absence of <c>stream.Launch</c> keeps the build on the zero-launch-site
    /// path. Naming the type in host code is enough: Roslyn resolves it from metadata
    /// and the runtime loader is never engaged.
    /// </remarks>
    private const string HostOnlySource = """
        using System;

        public static class P
        {
            public static void Main()
            {
                Console.WriteLine(Consumer.Value(1));
            }
        }
        """;

    private const string LaunchingSource = """
        using ILGPU;
        using ILGPU.Runtime;

        public static class P
        {
            static void K(Index1D i, ArrayView1D<int, Stride1D.Dense> d) =>
                d[i] = Consumer.Value(i);

            public static void Main()
            {
                using var context = Context.Create(b => b.Default());
                using var accelerator = context
                    .GetPreferredDevice(preferCPU: true)
                    .CreateAccelerator(context);
                var stream = accelerator.DefaultStream;
                using var buffer = stream.Allocate1D<int>(4);
                stream.Launch((Index1D)4, i => K(i, buffer.View));
            }
        }
        """;

    private static string Versioned(string version) =>
        $"[assembly: System.Reflection.AssemblyVersion(\"{version}\")] " +
        "public static class Dependency { " +
        $"public static int Increment(int x) => x + {SuppliedConstant}; }}";

    /// <summary>
    /// Returns the framework and ILGPU references a project would supply.
    /// </summary>
    private static string[] PlatformReferences()
    {
        var framework = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        return
        [
            .. Directory.GetFiles(framework, "System.*.dll")
                .Where(p => !Path.GetFileName(p).Contains(".Native.")),
            Path.Combine(framework, "netstandard.dll"),
            Path.Combine(framework, "mscorlib.dll"),
            ManagedReference,
        ];
    }

    private static string DependencyPath(
        string root, string assemblyName = "Probed.Dependency") =>
        Path.Combine(root, "dependency", assemblyName + ".dll");

    private static string ManifestPath(string root) =>
        Path.Combine(root, "out", "manifest.txt");

    private static string ReadGeneratedSources(string root) =>
        string.Concat(Directory
            .GetFiles(Path.Combine(root, "out"), "*.cs", SearchOption.AllDirectories)
            .Select(File.ReadAllText));

    /// <summary>
    /// Asserts that a refusal was reported cleanly and left no manifest behind.
    /// </summary>
    /// <remarks>
    /// MSBuild skips the compile step while the manifest is newer than the sources, so
    /// a manifest from a refused build would let the next build succeed.
    /// </remarks>
    private static void AssertRefused(string root, string output)
    {
        Assert.Contains("supplied references were refused", output);
        Assert.DoesNotContain("Unhandled exception", output);
        Assert.False(File.Exists(ManifestPath(root)), output);
    }

    /// <summary>
    /// Builds a kernel that reaches a library named <paramref name="assemblyName"/>
    /// through a second supplied library.
    /// </summary>
    private static async Task<BuildResult> BuildAgainstDependencyAsync(
        string root, string assemblyName, string dependencySource)
    {
        var platform = PlatformReferences();
        var dependency = EmitLibrary(
            root, "dependency", assemblyName, dependencySource, platform);
        var consumer = EmitLibrary(
            root, "consumer", "Probed.Consumer", ConsumerSource,
            [.. platform, dependency]);
        return await RunBuildAsync(
            root, [.. platform, dependency, consumer], sourceText: LaunchingSource);
    }

    /// <summary>
    /// Copies an assembly, replacing its module version id and, on request, its major
    /// version.
    /// </summary>
    private static void WriteWithNewModuleId(
        string source, string target, bool changeVersion = false)
    {
        var bytes = File.ReadAllBytes(source);
        Guid moduleId;
        int versionOffset;
        using (var image = new PEReader(new MemoryStream(bytes)))
        {
            var metadata = image.GetMetadataReader();
            moduleId = metadata.GetGuid(metadata.GetModuleDefinition().Mvid);

            // The assembly row starts with a four-byte hash algorithm id, followed by
            // the major version
            versionOffset = image.PEHeaders.MetadataStartOffset +
                metadata.GetTableMetadataOffset(TableIndex.Assembly) + 4;
        }
        if (changeVersion)
            bytes[versionOffset]++;

        var offset = bytes.AsSpan().IndexOf(moduleId.ToByteArray());
        Assert.True(offset >= 0, "The module version id was not found in the file.");
        Guid.NewGuid().ToByteArray().CopyTo(bytes, offset);
        File.WriteAllBytes(target, bytes);
    }

    private static string EmitLibrary(
        string root,
        string folder,
        string assemblyName,
        string sourceText,
        string[] references)
    {
        var path = Path.Combine(root, folder, assemblyName + ".dll");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var result = CSharpCompilation.Create(
                assemblyName,
                [CSharpSyntaxTree.ParseText(sourceText)],
                references.Select(r => MetadataReference.CreateFromFile(r)),
                new CSharpCompilationOptions(
                    OutputKind.DynamicallyLinkedLibrary))
            .Emit(path);
        Assert.True(
            result.Success,
            string.Join(Environment.NewLine, result.Diagnostics));
        return path;
    }

    private static SuppliedReferenceSet NewSuppliedSet(out string identity)
    {
        identity = typeof(ILGPU.Index1D).Assembly.GetName().Name!;
        return SuppliedReferenceSet.TryCreate(
            [(identity, ManagedReference)], out _)!;
    }

    // Mirrors the build body: the set is active only inside this method, and a
    // refusal is recorded by asking for a version the supplied file cannot serve.
    private static int RunScoped(
        SuppliedReferenceSet set, string identity, bool refuse, int code)
    {
        using var scope = SuppliedReferenceSet.Activate(set);
        if (refuse)
        {
            Assert.Null(SuppliedReferenceSet.Current!.Find(
                $"{identity}, Version=999.0.0.0", out var refusal));
            Assert.NotNull(refusal);
        }

        return code;
    }

    /// <summary>
    /// Creates a fresh directory for one test's files.
    /// </summary>
    private static string NewWorkDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    /// <summary>
    /// Runs <c>ilgpuc build</c> with a trivial source file and the given references.
    /// </summary>
    /// <param name="root">Scratch directory owning the source and the output.</param>
    /// <param name="references">Assembly paths handed to <c>--references</c>.</param>
    /// <param name="sourceSuffix">
    /// Extra segments inserted BETWEEN the stem and the extension, producing a
    /// name such as <c>Probe.Extra.cs</c>. The file is WRITTEN UNDER THE RESULTING
    /// NAME, so the suffix renames the source rather than appending junk to a path
    /// that does not exist.
    /// </param>
    /// <param name="sourceText">Contents of the source file.</param>
    /// <param name="argumentSuffix">
    /// Text appended to the source path on the command line only, so the argument
    /// and the file on disk are spelled differently.
    /// </param>
    private static async Task<BuildResult> RunBuildAsync(
        string root,
        string[] references,
        string sourceSuffix = "",
        string sourceText =
            "namespace Probe { public static class P { " +
            "public static void Main() { } } }",
        string argumentSuffix = "")
    {
        // Insert the suffix before the extension so the dotted name stays a
        // readable C# source file.
        var source = Path.Combine(root, $"Probe{sourceSuffix}.cs");
        File.WriteAllText(source, sourceText);

        var startInfo = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(typeof(SuppliedReferenceSet).Assembly.Location);
        startInfo.ArgumentList.Add("build");
        startInfo.ArgumentList.Add("--compile-items");
        startInfo.ArgumentList.Add(source + argumentSuffix);
        startInfo.ArgumentList.Add("--output-dir");
        startInfo.ArgumentList.Add(Path.Combine(root, "out"));
        if (references.Length > 0)
            startInfo.ArgumentList.Add("--references");
        foreach (var reference in references)
            startInfo.ArgumentList.Add(reference);

        using var process = Process.Start(startInfo)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            // Giving up on the wait does not stop the child, which would keep running
            // after the test has failed.
            process.Kill(entireProcessTree: true);
            throw;
        }

        return new BuildResult(
            process.ExitCode,
            await stdout,
            await stderr);
    }

    /// <summary>
    /// The exit code and captured output of one <c>ilgpuc build</c> run.
    /// </summary>
    private sealed record BuildResult(int ExitCode, string StdOut, string StdErr);
}
