// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SuppliedReferenceSetTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Guards the per-invocation supplied-reference set: two files that share an identity
/// are rejected at creation, and resolution answers only from the set active on the
/// requesting flow.
/// </summary>
public sealed class SuppliedReferenceSetTests
{
    private static readonly string FirstFile =
        typeof(SuppliedReferenceSetTests).Assembly.Location;
    private static readonly string SecondFile = typeof(string).Assembly.Location;
    private static readonly Version FirstVersion =
        typeof(SuppliedReferenceSetTests).Assembly.GetName().Version!;

    private static SuppliedReferenceSet Single(string identity, string path) =>
        SuppliedReferenceSet.TryCreate(new[] { (identity, path) }, out _)!;

    [Fact]
    public void SameIdentityFromTwoFilesIsRejected()
    {
        var supplied = new[]
        {
            ("Lib", "/one/Lib.dll"),
            ("Lib", "/two/Lib.dll"),
        };

        var set = SuppliedReferenceSet.TryCreate(supplied, out var error);

        Assert.Null(set);
        Assert.NotNull(error);
        Assert.Contains("'Lib'", error);
        Assert.Contains("/one/Lib.dll", error);
        Assert.Contains("/two/Lib.dll", error);
    }

    [Fact]
    public void SameFileSuppliedTwiceIsNotAmbiguous()
    {
        var supplied = new[]
        {
            ("Lib", "/libs/Lib.dll"),
            ("Lib", "/libs/Lib.dll"),
        };

        var set = SuppliedReferenceSet.TryCreate(supplied, out var error);

        Assert.NotNull(set);
        Assert.Null(error);
    }

    [Fact]
    public void DifferentlySpelledPathsAreRefusedRatherThanGuessedAt()
    {
        // On a case-sensitive volume these are two files; on a case-insensitive one
        // they may be one. Guessing wrong would silently drop a reference, so both are
        // refused.
        var supplied = new[]
        {
            ("Lib", "/libs/Lib.dll"),
            ("Lib", "/LIBS/lib.dll"),
        };

        var set = SuppliedReferenceSet.TryCreate(supplied, out var error);

        Assert.Null(set);
        Assert.NotNull(error);
        Assert.Contains("'Lib'", error);
    }

    [Fact]
    public void IdentitiesDifferingOnlyInCaseAreAmbiguous()
    {
        var supplied = new[]
        {
            ("Lib", "/a/Lib.dll"),
            ("lib", "/b/lib.dll"),
        };

        var set = SuppliedReferenceSet.TryCreate(supplied, out var error);

        Assert.Null(set);
        Assert.NotNull(error);
    }

    [Fact]
    public void EscapedCommaInDisplayNameResolvesToItsSimpleName()
    {
        // A simple name that contains a comma arrives escaped in a display name.
        var set = Single("My,Lib", FirstFile);

        Assert.Equal(
            FirstFile,
            set.Find(
                @"My\,Lib, Version=" + FirstVersion +
                ", Culture=neutral, PublicKeyToken=null"));
    }

    [Fact]
    public void DistinctIdentitiesCoexist()
    {
        var supplied = new[]
        {
            ("First", FirstFile),
            ("Second", SecondFile),
        };

        var set = SuppliedReferenceSet.TryCreate(supplied, out var error);

        Assert.NotNull(set);
        Assert.Null(error);
        Assert.Equal(FirstFile, set.Find("First"));
        Assert.Equal(SecondFile, set.Find("Second"));
    }

    [Fact]
    public void RequestAtOrBelowTheSuppliedVersionResolves()
    {
        // A supplied file at or above the requested version binds under the runtime's own
        // rules, so it is served without a message.
        var set = Single("First", FirstFile);

        Assert.Equal(
            FirstFile,
            set.Find(
                "First, Version=" + FirstVersion +
                ", Culture=neutral, PublicKeyToken=null",
                out var refusal));
        Assert.Null(refusal);

        Assert.Equal(FirstFile, set.Find("First, Version=0.0.0.0", out refusal));
        Assert.Null(refusal);
    }

    [Fact]
    public void RequestAboveTheSuppliedVersionIsRefusedNamingBothVersions()
    {
        // An older file served for a newer request is the silent-wrong-version case.
        // The refusal must name both versions so the caller can act on it.
        var set = Single("First", FirstFile);
        var requested = new Version(FirstVersion.Major + 1, 0, 0, 0);

        Assert.Null(set.Find(
            "First, Version=" + requested + ", Culture=neutral, PublicKeyToken=null",
            out var refusal));

        Assert.NotNull(refusal);
        Assert.Contains(FirstVersion.ToString(), refusal);
        Assert.Contains(requested.ToString(), refusal);
    }

    [Fact]
    public void RefusalIsNotReportedForAnUnversionedRequest()
    {
        var set = Single("First", FirstFile);

        Assert.Equal(FirstFile, set.Find("First", out var refusal));
        Assert.Null(refusal);
    }

    [Fact]
    public void UnknownIdentityResolvesToNothing()
    {
        var set = Single("First", FirstFile);

        Assert.Null(set.Find("Unknown, Version=1.0.0.0"));
    }

    [Fact]
    public void PathNamedRequestDoesNotGuessAtASuppliedFile()
    {
        // Resolution goes through the identity alone. A request that spells a path is
        // not matched against the supplied paths, so a coincidental string match can
        // never bind a request to a record keyed by a different identity.
        var set = Single("First", FirstFile);

        Assert.Null(set.Find(FirstFile));
    }

    [Fact]
    public void IdentityLookupIgnoresCaseButPathLookupDoesNotExist()
    {
        // Simple names bind case-insensitively in the CLR, so 'first' legitimately
        // reaches the record keyed 'First'. What must NOT happen is a request that
        // spells a PATH binding a record through a coincidental string match; that was
        // the removed fallback.
        var set = Single("First", FirstFile);

        // SecondFile exists on disk, so a path lookup that matched by string would
        // resolve. It must not.
        Assert.Equal(FirstFile, set.Find("first"));
        Assert.Null(set.Find(SecondFile));
    }

    [Fact]
    public void TwoVersionsOfOneIdentityAreRefused()
    {
        // The loader holds one assembly per simple name, so it cannot arbitrate between
        // two versions. Refusing beats proceeding on an arbitrary winner.
        var supplied = new[]
        {
            ("Lib", "/v1/Lib.dll"),
            ("Lib", "/v2/Lib.dll"),
        };

        var set = SuppliedReferenceSet.TryCreate(supplied, out var error);

        Assert.Null(set);
        Assert.NotNull(error);
        Assert.Contains("/v1/Lib.dll", error);
        Assert.Contains("/v2/Lib.dll", error);
    }

    [Fact]
    public void CallerMutationAfterCreationCannotReachTheSet()
    {
        // The set documents itself as immutable and is read from every frontend worker
        // thread, so it must not keep a live grip on the caller's collection. Uses a
        // real file because Find only answers for paths that still exist.
        var tempRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var real = Path.Combine(tempRoot, "Kept.dll");
            File.WriteAllText(real, "placeholder");

            var supplied = new List<(string Identity, string FullPath)>
            {
                ("Kept", real),
            };

            var set = SuppliedReferenceSet.TryCreate(supplied, out var error);

            Assert.NotNull(set);
            Assert.Null(error);

            // The injected file exists, so an aliased collection would make Find answer.
            var evil = Path.Combine(tempRoot, "Evil.dll");
            File.WriteAllText(evil, "placeholder");
            supplied.Clear();
            supplied.Add(("Injected", evil));

            Assert.Equal(real, set.Find("Kept"));
            Assert.Null(set.Find("Injected"));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void DeletedFileResolvesToNothing()
    {
        // A file removed after the set was built degrades to ordinary probing instead
        // of raising a load failure attributed to whoever tripped the probe.
        var tempRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var doomed = Path.Combine(tempRoot, "Vanishing.dll");
            File.WriteAllText(doomed, "not a real assembly");
            var set = Single("Vanishing", doomed);

            Assert.Equal(doomed, set.Find("Vanishing"));

            File.Delete(doomed);
            Assert.Null(set.Find("Vanishing"));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ActivationRestoresThePreviousSet()
    {
        var outer = Single("First", FirstFile);
        var inner = Single("First", SecondFile);
        Assert.Null(SuppliedReferenceSet.Current);

        using (SuppliedReferenceSet.Activate(outer))
        {
            Assert.Same(outer, SuppliedReferenceSet.Current);

            using (SuppliedReferenceSet.Activate(inner))
                Assert.Same(inner, SuppliedReferenceSet.Current);

            Assert.Same(outer, SuppliedReferenceSet.Current);
        }

        Assert.Null(SuppliedReferenceSet.Current);
    }

    [Fact]
    public void ActivatingNullHidesAnOuterSetForItsScope()
    {
        // A build handed no references must not inherit an outer build's set.
        var outer = Single("First", FirstFile);

        using (SuppliedReferenceSet.Activate(outer))
        {
            using (SuppliedReferenceSet.Activate(null))
                Assert.Null(SuppliedReferenceSet.Current);

            Assert.Same(outer, SuppliedReferenceSet.Current);
        }

        Assert.Null(SuppliedReferenceSet.Current);
    }

    [Fact]
    public async Task ActiveSetIsScopedToEachAsyncFlow()
    {
        var first = Single("Shared", FirstFile);
        var second = Single("Shared", SecondFile);

        // Both flows hold their set active at once before either one resolves.
        var bothActive = new TaskCompletionSource();
        var activeCount = 0;

        async Task<string?> ResolveUnder(SuppliedReferenceSet set)
        {
            using var scope = SuppliedReferenceSet.Activate(set);
            if (Interlocked.Increment(ref activeCount) == 2)
                bothActive.SetResult();
            await bothActive.Task;
            return SuppliedReferenceSet.Current?.Find("Shared");
        }

        var resolvedFirst = Task.Run(() => ResolveUnder(first));
        var resolvedSecond = Task.Run(() => ResolveUnder(second));
        var results = await Task.WhenAll(resolvedFirst, resolvedSecond);

        Assert.Equal(FirstFile, results[0]);
        Assert.Equal(SecondFile, results[1]);
        Assert.Null(SuppliedReferenceSet.Current);
    }
}
