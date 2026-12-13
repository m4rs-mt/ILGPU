// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarningsAsErrorsTargetsTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Roslyn.Analysis;
using ILGPUC.Tests.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests the warning settings that ILGPU.Kernels.targets derives from the project's
/// TreatWarningsAsErrors: it adds ILGPU's warnings to MSBuildWarningsAsErrors, so
/// that they fail the build, and leaves the warnings of other tools alone.
/// </summary>
public sealed partial class WarningsAsErrorsTargetsTests
{
    /// <summary>
    /// Matches a warning that ILGPUC reports, by the class and the name of the
    /// constant that holds its ID.
    /// </summary>
    [GeneratedRegex(
        @"(?:BuildDiagnostic\.Warning|new\s+KernelCompilationWarning)\(\s*" +
        @"(?<type>\w+)\.(?<name>\w+)")]
    private static partial Regex WarningRegex();

    /// <summary>
    /// Matches the start of every warning that ILGPUC reports.
    /// </summary>
    [GeneratedRegex(@"BuildDiagnostic\.Warning\(|new\s+KernelCompilationWarning\(")]
    private static partial Regex WarningStartRegex();

    /// <summary>
    /// Returns the IDs of all warnings that ILGPUC reports, from its sources.
    /// </summary>
    private static string[] GetIlgpuWarningIds()
    {
        var constants = new Dictionary<string, Type>(StringComparer.Ordinal)
        {
            [nameof(BuildDiagnosticCodes)] = typeof(BuildDiagnosticCodes),
            [nameof(KernelDiagnostic)] = typeof(KernelDiagnostic),
        };
        var ids = new SortedSet<string>(StringComparer.Ordinal);
        var sources = Directory.EnumerateFiles(
            Path.Combine(IntegrationProjectFixture.RepoRoot, "Src", "ILGPUC"),
            "*.cs",
            SearchOption.AllDirectories);
        foreach (var source in sources)
        {
            var text = File.ReadAllText(source);
            var matches = WarningRegex().Matches(text);
            Assert.True(
                matches.Count == WarningStartRegex().Count(text),
                $"{source} reports a warning whose ID is not a constant.");
            foreach (Match match in matches)
            {
                var type = match.Groups["type"].Value;
                var name = match.Groups["name"].Value;
                // Converts the warnings reported as KernelCompilationWarning
                if (type == "warning" && name == "Id")
                    continue;
                Assert.True(
                    constants.TryGetValue(type, out var constantType),
                    $"{source} reports a warning with an ID of {type}.");
                var field = constantType.GetField(name);
                Assert.NotNull(field);
                ids.Add((string)field.GetRawConstantValue()!);
            }
        }
        return [.. ids];
    }

    /// <summary>
    /// Evaluates a project with the given properties that imports
    /// ILGPU.Kernels.targets and returns the value of the given property.
    /// </summary>
    private static async Task<string> EvaluateAsync(
        string properties,
        string property = "MSBuildWarningsAsErrors")
    {
        var directory = Path.Combine(
            Path.GetTempPath(), $"ilgpuc_warnaserror_{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var targets = Path.Combine(
                IntegrationProjectFixture.RepoRoot,
                "Src", "ILGPUC", "build", "ILGPU.Kernels.targets");
            var project = Path.Combine(directory, "Project.proj");
            await File.WriteAllTextAsync(project, $"""
                <Project>
                  <PropertyGroup>
                    <IntermediateOutputPath>obj/</IntermediateOutputPath>
                    <AssemblyName>Project</AssemblyName>
                    {properties}
                  </PropertyGroup>
                  <Import Project="{targets}" />
                </Project>
                """);
            return await MsBuildRunner.GetPropertyAsync(project, property);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// Returns the warning IDs of the given property value.
    /// </summary>
    private static string[] Split(string value) =>
    [
        .. value.Split(
            [';', ','],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    ];

    [Fact]
    public void Sources_ReportWarnings()
    {
        var ids = GetIlgpuWarningIds();
        Assert.Contains(BuildDiagnosticCodes.OpenLaunchSite, ids);
        Assert.Contains(KernelDiagnostic.RecursionId, ids);
        Assert.DoesNotContain(BuildDiagnosticCodes.CompilationErrors, ids);
    }

    [Fact]
    public async Task TreatWarningsAsErrors_ReportsEveryIlgpuWarningAsError() =>
        Assert.Equal(
            GetIlgpuWarningIds(),
            Split(await EvaluateAsync(
                "<TreatWarningsAsErrors>true</TreatWarningsAsErrors>"))
                .Order(StringComparer.Ordinal));

    [Fact]
    public async Task TreatWarningsAsErrors_ReportsKernelWarningsAsErrors()
    {
        var ids = Split(await EvaluateAsync(
            "<TreatWarningsAsErrors>true</TreatWarningsAsErrors>"));
        Assert.Contains(KernelDiagnostic.ParameterSizeId, ids);
        Assert.Contains(KernelDiagnostic.OverflowCheckId, ids);

        ids = Split(await EvaluateAsync("""
            <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                <WarningsNotAsErrors>ILGPU1219;ILGPU1220</WarningsNotAsErrors>
            """));
        Assert.DoesNotContain(KernelDiagnostic.ParameterSizeId, ids);
        Assert.DoesNotContain(KernelDiagnostic.OverflowCheckId, ids);
        Assert.Contains(BuildDiagnosticCodes.OpenLaunchSite, ids);
    }

    [Fact]
    public async Task TreatWarningsAsErrors_KeepsWarningsAsErrors()
    {
        var ids = Split(await EvaluateAsync("""
            <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                <WarningsAsErrors>CS0168</WarningsAsErrors>
            """));
        Assert.Contains("CS0168", ids);
        Assert.Contains(BuildDiagnosticCodes.OpenLaunchSite, ids);
    }

    [Fact]
    public async Task TreatWarningsAsErrors_DoesNotReportAllWarningsAsErrors() =>
        Assert.Equal(
            "",
            await EvaluateAsync(
                "<TreatWarningsAsErrors>true</TreatWarningsAsErrors>",
                "MSBuildTreatWarningsAsErrors"));

    [Fact]
    public async Task TreatWarningsAsErrors_HonoursWarningsNotAsErrors()
    {
        // A property that spans several lines, with other IDs, commas and
        // another case
        var ids = Split(await EvaluateAsync("""
            <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                <WarningsNotAsErrors>nullable;618;
                  ILGPU1001,
                  ilgpu1210
                </WarningsNotAsErrors>
            """));
        Assert.DoesNotContain(BuildDiagnosticCodes.OpenLaunchSite, ids);
        Assert.DoesNotContain(KernelDiagnostic.RecursionId, ids);
        Assert.Contains(BuildDiagnosticCodes.TypeDepthExceeded, ids);
        Assert.Equal(GetIlgpuWarningIds().Length - 2, ids.Length);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<TreatWarningsAsErrors>false</TreatWarningsAsErrors>")]
    [InlineData("""
        <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
            <MSBuildTreatWarningsAsErrors>false</MSBuildTreatWarningsAsErrors>
        """)]
    public async Task WithoutTreatWarningsAsErrors_ReportsNoIlgpuWarningAsError(
        string properties) =>
        Assert.Empty(await EvaluateAsync(properties));
}
