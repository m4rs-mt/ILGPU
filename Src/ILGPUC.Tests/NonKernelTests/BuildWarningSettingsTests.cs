// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BuildWarningSettingsTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Roslyn.Generation;
using ILGPUC.Tests.Framework;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System;
using System.Collections.Generic;
using System.CommandLine;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests that the build command compiles the project's sources with the project's
/// NoWarn and WarningsNotAsErrors settings, which ILGPU.Kernels.targets writes to
/// the response file, so that the sources have no errors that the C# build does not
/// have. WarningsAsErrors is not passed on: csc reports those errors itself.
/// </summary>
public sealed class BuildWarningSettingsTests
{
    /// <summary>
    /// Calls an experimental API, which is an error by default.
    /// </summary>
    private const string Source = """
        using System.Diagnostics.CodeAnalysis;

        public static class Api
        {
            [Experimental("EXP0001")]
            public static int Twice(int value) => 2 * value;
        }

        public static class Kernels
        {
            public static int Run(int value) => Api.Twice(value);
        }
        """;

    /// <summary>
    /// Declares a nullable reference type, which a compilation without a nullable
    /// context reports as warning CS8632 of the nullable group.
    /// </summary>
    private const string NullableSource = """
        public static class Names
        {
            public static string? Name => null;
        }
        """;

    /// <summary>
    /// Returns the compilation options of the build command for the given
    /// arguments after the required ones.
    /// </summary>
    private static CSharpCompilationOptions GetOptions(params string[] arguments)
    {
        var root = new RootCommand();
        var command = new Program.BuildCommand(root);
        var parseResult = root.Parse(
            ["build", "--output-dir", "out", "-b", "CPU", .. arguments]);
        Assert.Empty(parseResult.Errors);
        return command.CreateCompilationOptions(parseResult);
    }

    /// <summary>
    /// Returns the severity of the given diagnostic in the options, or null if
    /// the options do not set it.
    /// </summary>
    private static ReportDiagnostic? GetSeverity(
        CSharpCompilationOptions options,
        string id) =>
        options.SpecificDiagnosticOptions.TryGetValue(id, out var severity)
            ? severity
            : null;

    /// <summary>
    /// Emits <see cref="Source"/> with the given options, as the build does to
    /// find the kernels, and returns the IDs of its errors.
    /// </summary>
    private static string[] EmitErrors(CSharpCompilationOptions options) =>
        EmitErrors(Source, options);

    /// <summary>
    /// Emits the given source with the given options, as the build does to find
    /// the kernels, and returns the IDs of its errors.
    /// </summary>
    private static string[] EmitErrors(
        string source,
        CSharpCompilationOptions options)
    {
        var compilation = RoslynCompiler.CreateCompilation(
            [source],
            "BuildWarningSettingsTest",
            OutputKind.DynamicallyLinkedLibrary)
            .WithOptions(options);
        var result = CompilationEmitter.EmitToMemory(compilation, out _, out _);
        return
        [
            .. result.Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.Id)
        ];
    }

    #region Options

    [Fact]
    public void NoSettings_SetNoDiagnosticOptions() =>
        Assert.Empty(GetOptions().SpecificDiagnosticOptions);

    [Fact]
    public void NoWarn_SuppressesDiagnostics()
    {
        var options = GetOptions("--no-warn", "1701", "CS1702,EXP0001");
        Assert.Equal(ReportDiagnostic.Suppress, GetSeverity(options, "CS1701"));
        Assert.Equal(ReportDiagnostic.Suppress, GetSeverity(options, "CS1702"));
        Assert.Equal(ReportDiagnostic.Suppress, GetSeverity(options, "EXP0001"));
    }

    [Fact]
    public void WarningsNotAsErrors_ReportsWarningsWithTheirDefaultSeverity() =>
        Assert.Equal(
            ReportDiagnostic.Default,
            GetSeverity(GetOptions("--warnings-not-as-errors", "EXP0001"), "EXP0001"));

    [Fact]
    public void NoWarn_TakesPrecedenceOverWarningsNotAsErrors() =>
        Assert.Equal(
            ReportDiagnostic.Suppress,
            GetSeverity(
                GetOptions(
                    "--warnings-not-as-errors", "EXP0001",
                    "--no-warn", "EXP0001"),
                "EXP0001"));

    /// <summary>
    /// The parser of the C# command line accepts every identifier as a diagnostic
    /// ID and reports nothing for them, and the missing source files and output
    /// name of the parse are not reported either, so that only a diagnostic that
    /// the parser reports for the settings is written.
    /// </summary>
    [Theory]
    [InlineData("1.5")]
    [InlineData("a-b")]
    [InlineData("$")]
    public void UnusualIds_AreAppliedWithoutReports(string id)
    {
        var messages = new List<string>();
        var options = Program.BuildCommand.GetSpecificDiagnosticOptions(
            [id, "EXP0001"],
            [],
            messages.Add);

        Assert.Contains(options, option => option.Key == id);
        Assert.Contains(options, option => option.Key == "EXP0001");
        Assert.True(messages.Count == 0, string.Join("|", messages));
    }

    [Fact]
    public void ValidWarningNumbers_ReportNothing()
    {
        var messages = new List<string>();
        _ = Program.BuildCommand.GetSpecificDiagnosticOptions(
            ["1701", "CS1702", "EXP0001"],
            ["CS8600"],
            messages.Add);
        Assert.Empty(messages);
    }

    [Fact]
    public void WarningsAsErrors_IsNotAnOption()
    {
        var root = new RootCommand();
        _ = new Program.BuildCommand(root);
        Assert.NotEmpty(
            root.Parse(
                [
                    "build", "--output-dir", "out", "-b", "CPU",
                    "--warnings-as-errors", "CS0168",
                ]).Errors);
    }

    [Fact]
    public void Optimize_IsKeptWithWarningSettings()
    {
        var options = GetOptions("--optimize", "--no-warn", "EXP0001");
        Assert.Equal(Microsoft.CodeAnalysis.OptimizationLevel.Release,
            options.OptimizationLevel);
        Assert.True(options.AllowUnsafe);
    }

    #endregion

    #region Compilation

    [Fact]
    public void ExperimentalApi_IsAnErrorWithoutSettings() =>
        Assert.Equal<string>(["EXP0001"], EmitErrors(GetOptions()));

    [Fact]
    public void ExperimentalApi_CompilesWhenSuppressed() =>
        Assert.Empty(EmitErrors(GetOptions("--no-warn", "EXP0001")));

    [Fact]
    public void ExperimentalApi_CompilesWhenNotReportedAsError() =>
        Assert.Empty(EmitErrors(GetOptions("--warnings-not-as-errors", "EXP0001")));

    #endregion

    #region Response file

    /// <summary>
    /// Writes the response file of a project with the given properties through
    /// ILGPU.Kernels.targets and returns the compilation options that the build
    /// command reads from it.
    /// </summary>
    private static async Task<CSharpCompilationOptions> GetResponseFileOptionsAsync(
        string properties)
    {
        var directory = Path.Combine(
            Path.GetTempPath(), $"ilgpuc_rsp_{Guid.NewGuid():N}");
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
                  <ItemGroup>
                    <Compile Include="Program.cs" />
                    <ReferencePath Include="Reference.dll" />
                  </ItemGroup>
                  <Target Name="ResolveAssemblyReferences" />
                  <Import Project="{targets}" />
                </Project>
                """);
            var result = await MsBuildRunner.RunTargetAsync(
                project, "_ILGPUWriteResponseFile");
            Assert.True(result.Succeeded, result.FullStdOut + result.StdErr);

            var responseFile = Path.Combine(directory, "obj", "ilgpu", "args.rsp");
            var root = new RootCommand();
            var command = new Program.BuildCommand(root);
            var parseResult = root.Parse([$"@{responseFile}"]);
            Assert.Empty(parseResult.Errors);
            return command.CreateCompilationOptions(parseResult);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ResponseFile_WithoutSettings_SetsNoDiagnosticOptions() =>
        Assert.Empty(
            (await GetResponseFileOptionsAsync("")).SpecificDiagnosticOptions);

    [Fact]
    public async Task ResponseFile_PassesTheWarningSettings()
    {
        // Properties that span several lines, as in many project files
        var options = await GetResponseFileOptionsAsync("""
            <NoWarn>1701;1702;
                  EXP0001
                </NoWarn>
                <WarningsAsErrors>CS0168,CS0219</WarningsAsErrors>
                <WarningsNotAsErrors>EXP0002;</WarningsNotAsErrors>
            """);
        Assert.Equal(ReportDiagnostic.Suppress, GetSeverity(options, "CS1701"));
        Assert.Equal(ReportDiagnostic.Suppress, GetSeverity(options, "CS1702"));
        Assert.Equal(ReportDiagnostic.Suppress, GetSeverity(options, "EXP0001"));
        Assert.Equal(ReportDiagnostic.Default, GetSeverity(options, "EXP0002"));
        Assert.Equal(4, options.SpecificDiagnosticOptions.Count);
    }

    [Fact]
    public async Task ResponseFile_DoesNotPassWarningsAsErrors() =>
        Assert.Empty(
            (await GetResponseFileOptionsAsync(
                "<WarningsAsErrors>nullable;CS0168</WarningsAsErrors>"))
            .SpecificDiagnosticOptions);

    [Fact]
    public async Task ResponseFile_WarningsAsErrorsNullable_CompilesAnnotations() =>
        Assert.Empty(
            EmitErrors(
                NullableSource,
                await GetResponseFileOptionsAsync(
                    "<WarningsAsErrors>nullable</WarningsAsErrors>")));

    #endregion
}
