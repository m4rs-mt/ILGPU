// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MsBuildIntegrationTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.IntegrationTests;

/// <summary>
/// End-to-end MSBuild integration tests. Each test materializes a real
/// standalone .csproj from the IntegrationProjects/ templates, runs
/// <c>dotnet build</c> against it, inspects the artifacts produced by
/// <c>ILGPU.Kernels.targets</c>, and (where applicable) runs the resulting
/// binary and verifies its stdout.
///
/// These tests cover the .targets-file glue path that the existing in-process
/// test layers (IRTests/, BackendTests/, ExecutionTests/) never exercise.
///
/// Backend coverage: CPU runs everywhere; Metal is gated by both the
/// compiler and runtime availability checks, so it runs on macOS machines
/// and skips elsewhere. The Metal tests carry the Metal backend and the
/// execution category traits, which select the Metal execution job of CI.
///
/// Every scenario is a nested class of its own, since xUnit runs the tests of a
/// class one after another and different classes in parallel. Each test builds a
/// fresh project in its own temporary directory, and <see cref="MsBuildRunner"/>
/// disables MSBuild node reuse and the shared compiler server, so concurrent
/// builds share no state.
/// </summary>
public static class MsBuildIntegrationTests
{
    // -----------------------------------------------------------------------
    // Test 1: HelloKernel — happy path. Build produces all expected artifacts
    // AND the resulting binary runs and prints the expected output, also from
    // a project directory and with an assembly name that contain spaces.
    // -----------------------------------------------------------------------

    public sealed class HelloKernel(ITestOutputHelper output)
    {
        [SkippableTheory]
        [InlineData(BackendType.CPU)]
        public async Task Build_HelloKernel_ProducesArtifactsAndRuns(BackendType backend)
        {
            await RequireBackendAsync(backend);

            using var project = new IntegrationProjectFixture(
                "HelloKernel", backend, output);
            try
            {
                var build = await project.BuildAsync();
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stderr: {build.StdErr}");

                // .targets must have produced manifest, rewritten, generated.
                Assert.True(File.Exists(project.ManifestPath),
                    $"manifest.txt not found at {project.ManifestPath}");
                Assert.True(File.Exists(project.ResponseFilePath),
                    $"args.rsp not found at {project.ResponseFilePath}");

                var manifest = project.ReadManifest();
                Assert.Contains("Program.cs", manifest);

                var rewritten = project.ListRewritten();
                Assert.Contains(rewritten,
                    p => p.EndsWith("Program.cs", StringComparison.Ordinal));

                var generated = project.ListGenerated();
                Assert.Contains(generated,
                    p => p.EndsWith("_CompiledKernel.cs", StringComparison.Ordinal));
                Assert.Contains(generated,
                    p => p.Equals(
                        $"{ExpectedAcceleratorTypeName(backend)}KernelRegistrar.cs",
                        StringComparison.Ordinal));

                // Run the resulting binary and verify stdout.
                var run = await project.RunAsync();
                Assert.False(run.TimedOut, "Binary timed out");
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected: ["0", "2", "4", "6"]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        [SkippableFact]
        public async Task Build_PathAndAssemblyNameWithSpaces_BuildsAndRuns()
        {
            await RequireBackendAsync(BackendType.CPU);

            // The sources, the project directory and the assembly name each go
            // on a line of the response file, which ilgpuc splits at spaces
            // outside double quotes
            using var project = new IntegrationProjectFixture(
                "HelloKernel", BackendType.CPU, output, spaceInPath: true)
            {
                AssemblyName = "Hello Kernel",
            };
            try
            {
                var build = await project.BuildAsync(
                    new Dictionary<string, string>
                    {
                        ["AssemblyName"] = project.AssemblyName,
                    });
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stdout: {build.FullStdOut}\nStderr: {build.StdErr}");
                Assert.Contains("Program.cs", project.ReadManifest());

                var run = await project.RunAsync();
                Assert.False(run.TimedOut, "Binary timed out");
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected: ["0", "2", "4", "6"]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        [SkippableFact]
        [Trait("Backend", "Metal")]
        [Trait("Category", "Execution")]
        public Task Metal_HelloKernel_ProducesArtifactsAndRuns() =>
            Build_HelloKernel_ProducesArtifactsAndRuns(BackendType.Metal);
    }

    // -----------------------------------------------------------------------
    // Test 2: NoKernels — project with no stream.Launch() calls. The build
    // must still succeed, the manifest must be empty, and no source files
    // should be swapped.
    // -----------------------------------------------------------------------

    public sealed class NoKernels(ITestOutputHelper output)
    {
        [SkippableFact]
        public async Task Build_NoKernels_ProducesEmptyManifestAndRuns()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "NoKernels", BackendType.CPU, output);
            try
            {
                var build = await project.BuildAsync();
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stderr: {build.StdErr}");

                // Manifest exists but is empty (BuildCommand.Execute writes "" when
                // no launch sites are found).
                Assert.True(File.Exists(project.ManifestPath));
                Assert.True(string.IsNullOrWhiteSpace(project.ReadManifest()),
                    $"Expected empty manifest, got: {project.ReadManifest()}");

                // No rewritten or generated files for a project with no kernels.
                Assert.Empty(project.ListRewritten());
                Assert.Empty(project.ListGenerated());

                var run = await project.RunAsync();
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected: ["hello no kernels"]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Test 3: MultiKernel — two distinct kernels in one project.
    // -----------------------------------------------------------------------

    public sealed class MultiKernel(ITestOutputHelper output)
    {
        [SkippableTheory]
        [InlineData(BackendType.CPU)]
        public async Task Build_MultiKernel_GeneratesAllKernelsAndRuns(
            BackendType backend)
        {
            await RequireBackendAsync(backend);

            using var project = new IntegrationProjectFixture(
                "MultiKernel", backend, output);
            try
            {
                var build = await project.BuildAsync();
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stderr: {build.StdErr}");

                var generated = project.ListGenerated();
                var compiledKernelFiles = generated
                    .Where(p => p.EndsWith(
                        "_CompiledKernel.cs", StringComparison.Ordinal))
                    .ToArray();

                // Both kernels must produce a CompiledKernel class file.
                Assert.True(compiledKernelFiles.Length >= 2,
                    $"Expected >=2 _CompiledKernel.cs files, got " +
                    $"{compiledKernelFiles.Length}: " +
                    $"{string.Join(", ", compiledKernelFiles)}");

                // Both kernel names should appear among the generated files.
                Assert.Contains(compiledKernelFiles,
                    p => p.Contains("TenXKernel", StringComparison.Ordinal));
                Assert.Contains(compiledKernelFiles,
                    p => p.Contains("PlusOneKernel", StringComparison.Ordinal));

                var run = await project.RunAsync();
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected: ["A: 0 10 20 30", "B: 1 2 3 4"]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        [SkippableFact]
        [Trait("Backend", "Metal")]
        [Trait("Category", "Execution")]
        public Task Metal_MultiKernel_GeneratesAllKernelsAndRuns() =>
            Build_MultiKernel_GeneratesAllKernelsAndRuns(BackendType.Metal);
    }

    // -----------------------------------------------------------------------
    // Test 4: Override -p:ILGPUBackend at the command line, verify the
    // override propagates to args.rsp and is reflected in the registrar.
    //
    // This test deliberately stops at artifact verification (no run step).
    // The PREFER_CPU substitution in the .cs template is fixed at fixture-
    // construction time, so a runtime backend that differs from the source's
    // hard-coded preferCPU value would mismatch the accelerator. The point of
    // the test is to prove the property override path through the .targets
    // file, not the runtime — that's covered by tests 1 and 3.
    // -----------------------------------------------------------------------

    public sealed class BackendPropertyOverride(ITestOutputHelper output)
    {
        [SkippableTheory]
        [InlineData(BackendType.CPU)]
        public async Task Build_BackendPropertyOverride_HonoredInArgsRspAndRegistrar(
            BackendType backend)
        {
            await RequireBackendAsync(backend);

            // Materialize the project with a *different* default backend than
            // what we override on the command line, to prove the -p override is
            // what's honored.
            var defaultBackend = backend == BackendType.CPU
                ? BackendType.Metal
                : BackendType.CPU;
            using var project = new IntegrationProjectFixture(
                "HelloKernel", defaultBackend, output);
            try
            {
                var build = await project.BuildAsync(
                    new Dictionary<string, string>
                    {
                        ["ILGPUBackend"] = backend.ToString(),
                    });
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stderr: {build.StdErr}");

                // Response file must reflect the overridden backend.
                var rsp = project.ReadResponseFile();
                Assert.Contains("-b", rsp);
                Assert.Contains(backend.ToString(), rsp);

                // Generated registrar must match the overridden backend.
                var generated = project.ListGenerated();
                var expectedRegistrar =
                    $"{ExpectedAcceleratorTypeName(backend)}KernelRegistrar.cs";
                Assert.Contains(generated,
                    p => p.Equals(expectedRegistrar, StringComparison.Ordinal));
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        [SkippableFact]
        [Trait("Backend", "Metal")]
        [Trait("Category", "Execution")]
        public Task Metal_BackendPropertyOverride_HonoredInArgsRspAndRegistrar() =>
            Build_BackendPropertyOverride_HonoredInArgsRspAndRegistrar(BackendType.Metal);
    }

    // -----------------------------------------------------------------------
    // Test 5: CompileError — kernel uses an unsupported pattern; the build
    // must fail with a non-zero exit code and surface the diagnostic.
    // -----------------------------------------------------------------------

    public sealed class CompileError(ITestOutputHelper output)
    {
        [SkippableFact]
        public async Task Build_CompileError_FailsWithDiagnostic()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "CompileError", BackendType.CPU, output);
            try
            {
                var build = await project.BuildAsync();

                Assert.False(build.Succeeded,
                    "Expected dotnet build to FAIL for the unsupported kernel " +
                    "pattern, but it succeeded.");
                Assert.NotEqual(0, build.ExitCode);

                // The rejection from LowerGCInit is reported in the canonical
                // error format at the loop, without an unhandled exception
                var combined = build.FullStdOut + "\n" + build.StdErr;
                Assert.True(
                    combined.Contains(
                        "Program.cs(21,14): error ILGPU1208: A lambda or local " +
                        "function in method 'LambdaInLoopKernel' allocates its " +
                        "closure inside a loop",
                        StringComparison.Ordinal),
                    $"Expected an ILGPU1208 error at Program.cs(21,14), " +
                    $"got:\n{combined}");
                Assert.DoesNotContain("Unhandled exception", combined);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Test 6: Incremental — building twice with no source changes must NOT
    // re-run ILGPUKernelCompile. We use the manifest's mtime as the signal:
    // a skipped target leaves the file untouched.
    // -----------------------------------------------------------------------

    public sealed class IncrementalSkip(ITestOutputHelper output)
    {
        [SkippableFact]
        public async Task Build_Incremental_SkipsWhenSourcesUnchanged()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "HelloKernel", BackendType.CPU, output);
            try
            {
                var firstBuild = await project.BuildAsync();
                Assert.True(firstBuild.Succeeded);
                var firstMtime = File.GetLastWriteTimeUtc(project.ManifestPath);

                // Build again with no source changes.
                var secondBuild = await project.BuildAsync();
                Assert.True(secondBuild.Succeeded);
                var secondMtime = File.GetLastWriteTimeUtc(project.ManifestPath);

                Assert.Equal(firstMtime, secondMtime);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Test 7: Incremental — touching a source file forces ILGPUKernelCompile
    // to re-run, regenerating the manifest. The binary still produces the
    // expected output after the second build.
    // -----------------------------------------------------------------------

    public sealed class IncrementalRebuild(ITestOutputHelper output)
    {
        [SkippableFact]
        public async Task Build_Incremental_RebuildsWhenSourceChanges()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "HelloKernel", BackendType.CPU, output);
            try
            {
                var firstBuild = await project.BuildAsync();
                Assert.True(firstBuild.Succeeded);
                var firstMtime = File.GetLastWriteTimeUtc(project.ManifestPath);

                // Touch Program.cs forward in time. Use +5s to clear FS mtime
                // resolution on common filesystems (HFS+, FAT, etc.).
                var programCs = Path.Combine(project.WorkingDir, "Program.cs");
                Assert.True(File.Exists(programCs));
                File.SetLastWriteTimeUtc(programCs, DateTime.UtcNow.AddSeconds(5));

                var secondBuild = await project.BuildAsync();
                Assert.True(secondBuild.Succeeded);
                var secondMtime = File.GetLastWriteTimeUtc(project.ManifestPath);

                Assert.True(secondMtime > firstMtime,
                    $"Expected manifest mtime to advance after touching " +
                    $"Program.cs. First={firstMtime:O}, Second={secondMtime:O}");

                var run = await project.RunAsync();
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected: ["0", "2", "4", "6"]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Test 8: dotnet clean removes the obj/.../ilgpu/ output directory via
    // the ILGPUClean target.
    // -----------------------------------------------------------------------

    public sealed class Clean(ITestOutputHelper output)
    {
        [SkippableFact]
        public async Task Clean_RemovesIlgpuOutputDir()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "HelloKernel", BackendType.CPU, output);
            try
            {
                var build = await project.BuildAsync();
                Assert.True(build.Succeeded);
                Assert.True(Directory.Exists(project.GetIlgpuOutputDir()),
                    $"Expected {project.GetIlgpuOutputDir()} to exist after build");

                var clean = await project.CleanAsync();
                Assert.True(clean.Succeeded,
                    $"dotnet clean failed (exit {clean.ExitCode}). " +
                    $"Stderr: {clean.StdErr}");

                Assert.False(Directory.Exists(project.GetIlgpuOutputDir()),
                    $"Expected {project.GetIlgpuOutputDir()} to be removed by " +
                    $"the ILGPUClean target, but it still exists");
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Test 9: InlineLambdaKernels — kernels written inline as lambdas at the
    // launch site are compiled into real kernels. The lambdas capture views,
    // buffers, scalars, structs and parameters, and cover 1D, 2D and grouped
    // launches from static and instance methods across three source files,
    // including a delegate parameter bound to the targets of its callers.
    // -----------------------------------------------------------------------

    public sealed class InlineLambdaKernels(ITestOutputHelper output)
    {
        [SkippableTheory]
        [InlineData(BackendType.CPU)]
        public async Task Build_InlineLambdaKernels_CompilesAndRuns(BackendType backend)
        {
            await RequireBackendAsync(backend);

            using var project = new IntegrationProjectFixture(
                "InlineLambdaKernels", backend, output);
            try
            {
                var build = await project.BuildAsync();
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stdout: {build.FullStdOut}\nStderr: {build.StdErr}");

                // Comments in front of a launch stay in front of the rewritten
                // launch and are not repeated inside its argument list.
                var rewrittenProgram = File.ReadAllText(
                    Path.Combine(project.RewrittenDir, "Program.cs"));
                Assert.Single(
                    rewrittenProgram.Split('\n'),
                    line => line.Contains(
                        "// A single captured view.", StringComparison.Ordinal));

                // Every inline kernel must be compiled, none may fall back to a
                // launcher stub that throws at runtime.
                foreach (var file in Directory.GetFiles(
                    project.GeneratedDir, "*_CompiledKernel.cs"))
                {
                    Assert.DoesNotContain(
                        "No Kernel", File.ReadAllText(file), StringComparison.Ordinal);
                }

                var run = await project.RunAsync();
                Assert.False(run.TimedOut, "Binary timed out");
                Assert.True(run.ExitCode == 0,
                    $"Binary failed (exit {run.ExitCode}). Stderr: {run.StdErr}");
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected:
                    [
                        "A: done",
                        "B: 0 3 6 9",
                        "C: 10 11 12 13",
                        "D: 0 1 4 9",
                        "E: 5 6 7 8",
                        "F: 1 3 5 7",
                        "G: 10 110 210 310",
                        "H: 0 7 14 21",
                        "I: 0 1 10 11",
                        "J: 10 12 14 16",
                        "K: -1 2 5 8",
                        "L: 0 1 8 27",
                        "M: -20 -19 -12 7",
                        "N: 400 361 144 49",
                    ]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        [SkippableFact]
        [Trait("Backend", "Metal")]
        [Trait("Category", "Execution")]
        public Task Metal_InlineLambdaKernels_CompilesAndRuns() =>
            Build_InlineLambdaKernels_CompilesAndRuns(BackendType.Metal);
    }

    // -----------------------------------------------------------------------
    // Test 10: InlineLambdaCaptureError — an inline lambda kernel that
    // captures 'this' fails the build with an ILGPUC diagnostic at the
    // offending source location instead of producing a binary.
    // -----------------------------------------------------------------------

    public sealed class InlineLambdaCaptureError(ITestOutputHelper output)
    {
        [SkippableFact]
        public async Task Build_InlineLambdaCaptureError_FailsWithDiagnostic()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "InlineLambdaCaptureError", BackendType.CPU, output);
            try
            {
                var build = await project.BuildAsync();

                Assert.False(build.Succeeded,
                    "Expected dotnet build to FAIL for the inline kernel capturing " +
                    "'this', but it succeeded.");
                Assert.NotEqual(0, build.ExitCode);

                var combined = build.FullStdOut + "\n" + build.StdErr;
                Assert.True(
                    combined.Contains(
                        "Program.cs(18,70): error ILGPU1101", StringComparison.Ordinal),
                    $"Expected an ILGPU1101 error at Program.cs(18,70), " +
                    $"got:\n{combined}");
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Test 11: LaunchSiteShapes — a public launching method capturing its
    // delegate parameter builds in an executable and runs the delegate passed
    // from another class, launches sharing their lines with other code keep the
    // rewritten source compilable, a grouped launch passing values computed
    // from its index runs correctly, and a launch passing a tuple literal of
    // type (int, int) for a (byte, long) parameter passes the parameter type.
    // -----------------------------------------------------------------------

    public sealed class LaunchSiteShapes(ITestOutputHelper output)
    {
        [SkippableTheory]
        [InlineData(BackendType.CPU)]
        public async Task Build_LaunchSiteShapes_CompilesAndRuns(BackendType backend)
        {
            await RequireBackendAsync(backend);

            using var project = new IntegrationProjectFixture(
                "LaunchSiteShapes", backend, output);
            try
            {
                var build = await project.BuildAsync();
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stdout: {build.FullStdOut}\nStderr: {build.StdErr}");

                var run = await project.RunAsync();
                Assert.False(run.TimedOut, "Binary timed out");
                Assert.True(run.ExitCode == 0,
                    $"Binary failed (exit {run.ExitCode}). Stderr: {run.StdErr}");
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected:
                    [
                        "A: 5 6 7 8 9 10 11 12",
                        "B: 9 11 13 15 17 19 21 23",
                        "C: 0 1 2 3 10 11 12 13",
                        "D: 103 107 111 115 119 123 127 131",
                    ]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        [SkippableFact]
        [Trait("Backend", "Metal")]
        [Trait("Category", "Execution")]
        public Task Metal_LaunchSiteShapes_CompilesAndRuns() =>
            Build_LaunchSiteShapes_CompilesAndRuns(BackendType.Metal);
    }

    // -----------------------------------------------------------------------
    // Test 12: LibraryAlgorithms — the app kernel runs, and a call of an ILGPU
    // library algorithm, which ILGPUC compiles as the call site of the
    // algorithm's kernel, runs too. Removing the last algorithm call and
    // building again leaves no generated or rewritten file of it behind.
    // -----------------------------------------------------------------------

    public sealed class LibraryAlgorithms(ITestOutputHelper output)
    {
        [SkippableTheory]
        [InlineData(BackendType.CPU)]
        public async Task Build_LibraryAlgorithms_RunsTheAlgorithm(BackendType backend)
        {
            await RequireBackendAsync(backend);

            using var project = new IntegrationProjectFixture(
                "LibraryAlgorithms", backend, output);
            try
            {
                var build = await project.BuildAsync();
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stderr: {build.StdErr}");
                Assert.Contains(
                    project.ListGenerated(),
                    name => name.StartsWith(
                        "ILGPUAlgorithm_LibraryAlgorithms_",
                        StringComparison.Ordinal));
                Assert.Contains("Program.cs", project.ListRewritten());

                var run = await project.RunAsync();
                Assert.False(run.TimedOut, "Binary timed out");
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected: ["0 2 4 6", "23 23 23 23"]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        [SkippableFact]
        [Trait("Backend", "Metal")]
        [Trait("Category", "Execution")]
        public Task Metal_LibraryAlgorithms_RunsTheAlgorithm() =>
            Build_LibraryAlgorithms_RunsTheAlgorithm(BackendType.Metal);

        /// <summary>
        /// A rebuild after the last algorithm call was removed leaves no file of the
        /// algorithm in the output of ILGPUC.
        /// </summary>
        [SkippableFact]
        public async Task Build_RemovedAlgorithmCall_LeavesNoStaleFiles()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "LibraryAlgorithms", BackendType.CPU, output);
            try
            {
                var build = await project.BuildAsync();
                Assert.True(build.Succeeded, $"Stderr: {build.StdErr}");
                Assert.Contains(
                    project.ListGenerated(),
                    name => name.StartsWith("ILGPUAlgorithm_", StringComparison.Ordinal));

                var programPath = Path.Combine(project.WorkingDir, "Program.cs");
                var program = File.ReadAllText(programPath);
                File.WriteAllText(
                    programPath,
                    program.Replace(
                        "stream.Initialize(buffer.View, 23);",
                        string.Empty,
                        StringComparison.Ordinal));
                build = await project.BuildAsync();
                Assert.True(build.Succeeded, $"Stderr: {build.StdErr}");
                Assert.DoesNotContain(
                    project.ListGenerated(),
                    name => name.StartsWith("ILGPUAlgorithm_", StringComparison.Ordinal));
                Assert.False(Directory.Exists(
                    Path.Combine(project.GeneratedDir, "Algorithms")));
                foreach (var file in Directory.GetFiles(
                    project.RewrittenDir,
                    "*.cs",
                    SearchOption.AllDirectories))
                {
                    Assert.DoesNotContain(
                        "ILGPUC_",
                        File.ReadAllText(file),
                        StringComparison.Ordinal);
                }

                var run = await project.RunAsync();
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected: ["0 2 4 6", "0 2 4 6"]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Test 12b: AlgorithmsFriendLibrary — a library that makes its internals
    // visible to its friend application calls ILGPU algorithms (Initialize,
    // Reduce, InclusiveScan and RadixSort) from internal non-generic methods, and
    // the application calls them and the same algorithms with equal closed types.
    // Both build with TreatWarningsAsErrors (no ILGPU1111 for the copies of the
    // algorithms, no CS0436 for their kernels) and give correct results.
    // -----------------------------------------------------------------------

    public sealed class AlgorithmsFriendLibrary(ITestOutputHelper output)
    {
        [SkippableTheory]
        [InlineData(BackendType.CPU)]
        public async Task Build_AlgorithmsFriendLibrary_RunsTheAlgorithms(
            BackendType backend)
        {
            await RequireBackendAsync(backend);

            using var project = new IntegrationProjectFixture(
                "AlgorithmsFriendLibrary", backend, output);
            try
            {
                var build = await project.BuildAsync();
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stderr: {build.StdErr}");
                var combined = build.FullStdOut + "\n" + build.StdErr;
                Assert.DoesNotContain("CS0436", combined, StringComparison.Ordinal);
                Assert.DoesNotContain("ILGPU1111", combined, StringComparison.Ordinal);

                var run = await project.RunAsync();
                Assert.False(run.TimedOut, "Binary timed out");
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected:
                    [
                        "0 2 4 6", "7 7 7 7", "7 7 7 7", "0 1 2 3",
                        "6 6", "0 1 3 6", "0 1 3 6", "0 1 2 3", "0 1 2 3",
                    ]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        [SkippableFact]
        [Trait("Backend", "Metal")]
        [Trait("Category", "Execution")]
        public Task Metal_AlgorithmsFriendLibrary_RunsTheAlgorithms() =>
            Build_AlgorithmsFriendLibrary_RunsTheAlgorithms(BackendType.Metal);
    }

    // -----------------------------------------------------------------------
    // Test 12c: Algorithms — every built-in algorithm called the way the samples
    // call it (Initialize, Sequence, Transform, Reduce, the scans, RadixSort and
    // Permute), without planned temporary buffers, in a project with
    // TreatWarningsAsErrors, Nullable and ImplicitUsings, builds and gives
    // correct results.
    // -----------------------------------------------------------------------

    public sealed class Algorithms(ITestOutputHelper output)
    {
        [SkippableTheory]
        [InlineData(BackendType.CPU)]
        public Task Build_Algorithms_RunsEveryAlgorithm(BackendType backend) =>
            BuildsAndRunsAsync(backend);

        [SkippableFact]
        [Trait("Backend", "Metal")]
        [Trait("Category", "Execution")]
        public Task Metal_Algorithms_RunsEveryAlgorithm() =>
            BuildsAndRunsAsync(BackendType.Metal);

        [SkippableFact]
        [Trait("Backend", "Cuda")]
        [Trait("Category", "Execution")]
        public Task Cuda_Algorithms_RunsEveryAlgorithm() =>
            BuildsAndRunsAsync(BackendType.Cuda);

        [SkippableFact]
        [Trait("Backend", "OpenCL")]
        [Trait("Category", "Execution")]
        public Task OpenCL_Algorithms_RunsEveryAlgorithm() =>
            BuildsAndRunsAsync(BackendType.OpenCL);

        [SkippableFact]
        [Trait("Backend", "ROCm")]
        [Trait("Category", "Execution")]
        public Task ROCm_Algorithms_RunsEveryAlgorithm() =>
            BuildsAndRunsAsync(BackendType.ROCm);

        private async Task BuildsAndRunsAsync(BackendType backend)
        {
            await RequireBackendAsync(backend);

            // CUDA and ROCm load binaries only
            using var project = new IntegrationProjectFixture(
                "Algorithms", backend, output);
            try
            {
                var build = await project.BuildAsync(
                    backend is BackendType.Cuda or BackendType.ROCm
                        ? new Dictionary<string, string> { ["ILGPUCompile"] = "true" }
                        : null);
                var combined = build.FullStdOut + "\n" + build.StdErr;
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Output: {combined}");
                Assert.DoesNotContain("warning CS", combined, StringComparison.Ordinal);

                var run = await project.RunAsync();
                Assert.False(run.TimedOut, "Binary timed out");
                Assert.True(run.ExitCode == 0,
                    $"Binary failed (exit {run.ExitCode}). Stderr: {run.StdErr}");
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected:
                    [
                        "Initialize True",
                        "Sequence True",
                        "Transform True",
                        "Reduce 499500",
                        "InclusiveScan True",
                        "ExclusiveScan True",
                        "RadixSort True",
                        "Permute True",
                    ]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Test 12d: AlgorithmsUnsupportedOperation — a Reduce call with a
    // subtraction, which the collectives of the algorithm do not support, fails
    // the build with exactly one error ILGPU1223, at the original line and column
    // of the lambda in the user's file.
    // -----------------------------------------------------------------------

    public sealed class AlgorithmsUnsupportedOperation(ITestOutputHelper output)
    {
        [SkippableFact]
        public async Task Build_UnsupportedOperation_FailsWithILGPU1223AtTheLambda()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "AlgorithmsUnsupportedOperation", BackendType.CPU, output);
            try
            {
                var build = await project.BuildAsync();
                var combined = build.FullStdOut + "\n" + build.StdErr;
                Assert.False(build.Succeeded,
                    $"Expected the build to fail with ILGPU1223, got:\n{combined}");
                AssertSingleError(
                    combined,
                    "ILGPU1223",
                    "Program.cs(22,52): error ILGPU1223");
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Test 12e: AlgorithmsOpenGeneric — a library whose public generic wrapper
    // calls an ILGPU algorithm with its open type argument fails the build with
    // exactly one error ILGPU1016, at the original line and column of the call.
    // -----------------------------------------------------------------------

    public sealed class AlgorithmsOpenGeneric(ITestOutputHelper output)
    {
        [SkippableFact]
        public async Task Build_OpenGenericWrapper_FailsWithILGPU1016AtTheCall()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "AlgorithmsOpenGeneric", BackendType.CPU, output);
            try
            {
                var build = await project.BuildAsync();
                var combined = build.FullStdOut + "\n" + build.StdErr;
                Assert.False(build.Succeeded,
                    $"Expected the build to fail with ILGPU1016, got:\n{combined}");
                AssertSingleError(
                    combined,
                    "ILGPU1016",
                    "GenericCalls.cs(28,9): error ILGPU1016");
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    /// <summary>
    /// Asserts that the build output reports exactly one error, the given one at
    /// the given location, besides the failure of the command that ran ILGPUC
    /// (MSB3073). MSBuild prints a diagnostic several times, with and without the
    /// node prefix, as it happens and in its summary.
    /// </summary>
    private static void AssertSingleError(
        string buildOutput,
        string errorId,
        string expectedLocation)
    {
        var errors = buildOutput
            .Split('\n')
            .Where(line => line.Contains(": error ", StringComparison.Ordinal))
            .Where(line => !line.Contains("error MSB3073", StringComparison.Ordinal))
            .Select(line => Regex.Replace(line.Trim(), @"^\d+>", string.Empty))
            .Distinct()
            .ToArray();
        Assert.True(
            errors.Length == 1 &&
            errors[0].Contains(expectedLocation, StringComparison.Ordinal),
            $"Expected exactly one error {errorId} at '{expectedLocation}', got:\n" +
            string.Join("\n", errors));
    }

    // -----------------------------------------------------------------------
    // Test 13: NestedGenericLaunch — generic kernels launched through generic
    // wrappers and from a generic class are compiled for every closed
    // instantiation, and a launch site that no closed instantiation reaches
    // produces warning ILGPU1001 as a real MSBuild warning.
    // -----------------------------------------------------------------------

    public sealed class NestedGenericLaunch(ITestOutputHelper output)
    {
        [SkippableTheory]
        [InlineData(BackendType.CPU)]
        public async Task Build_NestedGenericLaunch_WarnsForOpenSiteAndRuns(
            BackendType backend)
        {
            await RequireBackendAsync(backend);

            using var project = new IntegrationProjectFixture(
                "NestedGenericLaunch", backend, output);
            try
            {
                var build = await project.BuildAsync();
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stderr: {build.StdErr}");

                // MSBuild's Exec task turns the canonical diagnostic line into a
                // build warning located at the launch site in Library.Run<T>.
                var combined = build.FullStdOut + "\n" + build.StdErr;
                Assert.Contains(
                    "Program.cs(60,9): warning ILGPU1001",
                    combined,
                    StringComparison.Ordinal);
                Assert.Contains("Library.Run<T>", combined, StringComparison.Ordinal);

                var run = await project.RunAsync();
                Assert.False(run.TimedOut, "Binary timed out");
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected:
                    [
                        "2", "4", "6", "8",
                        "30", "60", "90", "120",
                        "2", "1", "4", "3",
                    ]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        [SkippableFact]
        [Trait("Backend", "Metal")]
        [Trait("Category", "Execution")]
        public Task Metal_NestedGenericLaunch_WarnsForOpenSiteAndRuns() =>
            Build_NestedGenericLaunch_WarnsForOpenSiteAndRuns(BackendType.Metal);
    }

    // -----------------------------------------------------------------------
    // Test 14: SourceGenerated — the project only compiles with the code its
    // source generators produce. ILGPUC runs the generators, so it finds the
    // generic launch and the build and the binary succeed.
    // -----------------------------------------------------------------------

    public sealed class SourceGenerated(ITestOutputHelper output)
    {
        [SkippableFact]
        public async Task Build_SourceGenerated_RunsGeneratorsAndRuns()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "SourceGenerated", BackendType.CPU, output);
            try
            {
                var build = await project.BuildAsync();
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stderr: {build.StdErr}");
                var combined = build.FullStdOut + "\n" + build.StdErr;
                Assert.DoesNotContain("ILGPU1009", combined, StringComparison.Ordinal);
                Assert.Contains(
                    "--analyzers",
                    File.ReadAllText(project.ResponseFilePath),
                    StringComparison.Ordinal);

                var run = await project.RunAsync();
                Assert.False(run.TimedOut, "Binary timed out");
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(run.StdOutLines, expected: ["2", "4", "6", "8"]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Test 15: Incremental — changing an MSBuild property that ILGPUC reads
    // reruns ILGPUKernelCompile even though no source changed.
    // -----------------------------------------------------------------------

    public sealed class IncrementalPropertyChange(ITestOutputHelper output)
    {
        [SkippableFact]
        public async Task Build_Incremental_RebuildsWhenPropertiesChange()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "HelloKernel", BackendType.CPU, output);
            try
            {
                var firstBuild = await project.BuildAsync();
                Assert.True(firstBuild.Succeeded);
                var firstMtime = File.GetLastWriteTimeUtc(project.ManifestPath);

                // Clear the filesystem's timestamp resolution
                await Task.Delay(TimeSpan.FromSeconds(2));
                var secondBuild = await project.BuildAsync(
                    new Dictionary<string, string>
                    {
                        ["ILGPUWarnOnOpenPublicEntryPoints"] = "true",
                    });
                Assert.True(secondBuild.Succeeded);
                var secondMtime = File.GetLastWriteTimeUtc(project.ManifestPath);

                Assert.True(secondMtime > firstMtime,
                    $"Expected manifest mtime to advance after changing a property. " +
                    $"First={firstMtime:O}, Second={secondMtime:O}");
                Assert.Contains(
                    "--warn-open-public-entry-points",
                    File.ReadAllText(project.ResponseFilePath),
                    StringComparison.Ordinal);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Removing the launches of a project: the rewritten and generated sources
    // of the previous build must not be compiled next to the original code.
    // -----------------------------------------------------------------------

    public sealed class RemovedLaunches(ITestOutputHelper output)
    {
        [SkippableFact]
        public async Task Build_AfterRemovingLaunches_DropsStaleSources()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "HelloKernel", BackendType.CPU, output);
            try
            {
                var firstBuild = await project.BuildAsync();
                Assert.True(firstBuild.Succeeded);
                Assert.NotEmpty(project.ListRewritten());
                Assert.NotEmpty(project.ListGenerated());

                // Replace the program by one without launches
                var programCs = Path.Combine(project.WorkingDir, "Program.cs");
                File.WriteAllText(programCs, """
                    System.Console.WriteLine("no launches");
                    """);
                File.SetLastWriteTimeUtc(programCs, DateTime.UtcNow.AddSeconds(5));

                var secondBuild = await project.BuildAsync();
                Assert.True(secondBuild.Succeeded,
                    $"dotnet build failed (exit {secondBuild.ExitCode}). " +
                    $"Stderr: {secondBuild.StdErr}");
                Assert.True(string.IsNullOrWhiteSpace(project.ReadManifest()));
                Assert.Empty(project.ListRewritten());
                Assert.Empty(project.ListGenerated());

                var run = await project.RunAsync();
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(run.StdOutLines, expected: ["no launches"]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Test 16: TypeSpecialization — the type-specialized helper pattern from
    // issue #1427, built in Debug through the targets. The int instantiation
    // reached through a generic wrapper throws, so it is skipped with warning
    // ILGPU1006 and launching it throws at run time.
    // -----------------------------------------------------------------------

    public sealed class TypeSpecialization(ITestOutputHelper output)
    {
        [SkippableTheory]
        [InlineData(BackendType.CPU)]
        public async Task Build_TypeSpecialization_FoldsTypeTestsAndRuns(
            BackendType backend)
        {
            await RequireBackendAsync(backend);

            using var project = new IntegrationProjectFixture(
                "TypeSpecialization", backend, output);
            try
            {
                var build = await project.BuildAsync();
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stderr: {build.StdErr}");

                var combined = build.FullStdOut + "\n" + build.StdErr;
                Assert.Contains("warning ILGPU1006", combined, StringComparison.Ordinal);
                Assert.Contains("Kernel2<int>", combined, StringComparison.Ordinal);

                var run = await project.RunAsync();
                Assert.False(run.TimedOut, "Binary timed out");
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected:
                    [
                        "0.4794", "0.8415",
                        "0.4794", "0.8415",
                        "KernelNotCompiledException",
                    ]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        [SkippableFact]
        [Trait("Backend", "Metal")]
        [Trait("Category", "Execution")]
        public Task Metal_TypeSpecialization_FoldsTypeTestsAndRuns() =>
            Build_TypeSpecialization_FoldsTypeTestsAndRuns(BackendType.Metal);
    }

    // -----------------------------------------------------------------------
    // Test 17: TypeSpecializationError — a direct launch of an instantiation
    // whose helper throws must fail the build with a named error.
    // -----------------------------------------------------------------------

    public sealed class TypeSpecializationError(ITestOutputHelper output)
    {
        [SkippableFact]
        public async Task Build_TypeSpecializationError_FailsWithNamedError()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "TypeSpecializationError", BackendType.CPU, output);
            try
            {
                var build = await project.BuildAsync();
                Assert.False(build.Succeeded,
                    "Expected dotnet build to fail for the throwing instantiation.");

                var combined = build.FullStdOut + "\n" + build.StdErr;
                Assert.Contains("GenericSin<Int32>", combined, StringComparison.Ordinal);
                Assert.Contains(
                    "Exceptions are not supported in kernels",
                    combined,
                    StringComparison.Ordinal);
                Assert.Contains(
                    "'NotSupportedException'",
                    combined,
                    StringComparison.Ordinal);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Test 18: CrossAssemblyLaunch — an application calls a library's public
    // generic method with type arguments the library does not use itself. The
    // application's build compiles those kernels and registers them; the
    // library's dispatch code launches them.
    // -----------------------------------------------------------------------

    public sealed class CrossAssemblyLaunch(ITestOutputHelper output)
    {
        [SkippableTheory]
        [InlineData(BackendType.CPU)]
        public async Task Build_CrossAssemblyLaunch_RunsKernelsCompiledByTheApplication(
            BackendType backend)
        {
            await RequireBackendAsync(backend);

            using var project = new IntegrationProjectFixture(
                "CrossAssemblyLaunch", backend, output);
            try
            {
                var build = await project.BuildAsync();
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stderr: {build.StdErr}");
                var combined = build.FullStdOut + "\n" + build.StdErr;
                Assert.DoesNotContain("ILGPU1001", combined, StringComparison.Ordinal);

                var run = await project.RunAsync();
                Assert.False(run.TimedOut, "Binary timed out");
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected: ["3", "6", "3", "4", "10", "12"]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        [SkippableFact]
        [Trait("Backend", "Metal")]
        [Trait("Category", "Execution")]
        public Task Metal_CrossAssemblyLaunch_RunsKernelsCompiledByTheApplication() =>
            Build_CrossAssemblyLaunch_RunsKernelsCompiledByTheApplication(
                BackendType.Metal);
    }

    // -----------------------------------------------------------------------
    // Test 19: CrossAssemblyLambdaError — a library launches an inline lambda
    // kernel from a public generic method, which applications cannot compile
    // for their own type arguments. The build fails with error ILGPU1012 at
    // the lambda.
    // -----------------------------------------------------------------------

    public sealed class CrossAssemblyLambdaError(ITestOutputHelper output)
    {
        [SkippableFact]
        public async Task Build_CrossAssemblyLambdaError_FailsWithDiagnostic()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "CrossAssemblyLambdaError", BackendType.CPU, output);
            try
            {
                var build = await project.BuildAsync();
                Assert.False(build.Succeeded,
                    "Expected dotnet build to fail for the inline kernel in a " +
                    "public generic method.");
                Assert.NotEqual(0, build.ExitCode);

                var combined = build.FullStdOut + "\n" + build.StdErr;
                Assert.True(
                    combined.Contains(
                        "Library.cs(16,39): error ILGPU1012", StringComparison.Ordinal),
                    $"Expected an ILGPU1012 error at Library.cs(16,39), " +
                    $"got:\n{combined}");
                Assert.Contains(
                    "Filler.Fill<T>",
                    combined,
                    StringComparison.Ordinal);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Test 20: OptimizedKernels — with Optimize=true, as in Release builds,
    // kernels are compiled from optimized IL, which emits 0/1 selections as
    // comparisons. Without it, the response file does not request optimized IL.
    // -----------------------------------------------------------------------

    public sealed class OptimizedKernels(ITestOutputHelper output)
    {
        [SkippableTheory]
        [InlineData(BackendType.CPU)]
        public async Task Build_Optimized_CompilesKernelsFromOptimizedILAndRuns(
            BackendType backend)
        {
            await RequireBackendAsync(backend);

            using var project = new IntegrationProjectFixture(
                "OptimizedKernels", backend, output);
            try
            {
                var build = await project.BuildAsync(
                    new Dictionary<string, string> { ["Optimize"] = "true" });
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stderr: {build.StdErr}");
                Assert.Contains("--optimize", project.ReadResponseFile());

                var run = await project.RunAsync();
                Assert.False(run.TimedOut, "Binary timed out");
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected: ["2", "2", "1", "0", "0", "1", "0", "1"]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        [SkippableFact]
        public async Task Build_NotOptimized_DoesNotRequestOptimizedIL()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "OptimizedKernels", BackendType.CPU, output);
            try
            {
                var build = await project.BuildAsync(
                    new Dictionary<string, string> { ["Optimize"] = "false" });
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stderr: {build.StdErr}");
                Assert.DoesNotContain("--optimize", project.ReadResponseFile());
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        [SkippableFact]
        [Trait("Backend", "Metal")]
        [Trait("Category", "Execution")]
        public Task Metal_Optimized_CompilesKernelsFromOptimizedILAndRuns() =>
            Build_Optimized_CompilesKernelsFromOptimizedILAndRuns(BackendType.Metal);
    }

    // -----------------------------------------------------------------------
    // Test 21: CrossAssemblyTypeSpecialization — the type-specialized helper
    // from issue #1427 lives in a referenced library without ILGPU. Kernels of
    // the application and of a library launching from a public generic method
    // call it; the int instantiation is skipped with warning ILGPU1006.
    // -----------------------------------------------------------------------

    public sealed class CrossAssemblyTypeSpecialization(ITestOutputHelper output)
    {
        [SkippableTheory]
        [InlineData(BackendType.CPU)]
        public async Task Build_CrossAssemblyTypeSpecialization_FoldsExternalTypeTests(
            BackendType backend)
        {
            await RequireBackendAsync(backend);

            using var project = new IntegrationProjectFixture(
                "CrossAssemblyTypeSpecialization", backend, output);
            try
            {
                var build = await project.BuildAsync();
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stderr: {build.StdErr}");

                var combined = build.FullStdOut + "\n" + build.StdErr;
                // Exactly one instantiation is skipped, and it is the int one of
                // the kernel of the library (MSBuild repeats warnings in its summary)
                var skipped = System.Text.RegularExpressions.Regex
                    .Matches(combined, @"warning ILGPU1006: ([^\[\r\n]*)")
                    .Select(m => m.Groups[1].Value.Trim())
                    .Distinct()
                    .ToArray();
                var warning = Assert.Single(skipped);
                Assert.Contains(
                    "KernelLibrary.Kernels.Sin<int>",
                    warning,
                    StringComparison.Ordinal);
                Assert.DoesNotContain("ILGPU1001", combined, StringComparison.Ordinal);

                var run = await project.RunAsync();
                Assert.False(run.TimedOut, "Binary timed out");
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected:
                    [
                        "0.4794", "0.8415",
                        "0.4794", "0.8415",
                        "0.4794",
                        "KernelNotCompiledException",
                    ]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        [SkippableFact]
        [Trait("Backend", "Metal")]
        [Trait("Category", "Execution")]
        public Task Metal_CrossAssemblyTypeSpecialization_FoldsExternalTypeTests() =>
            Build_CrossAssemblyTypeSpecialization_FoldsExternalTypeTests(
                BackendType.Metal);
    }

    // -----------------------------------------------------------------------
    // Test 22: ExperimentalKernels — a kernel calls an experimental API, which
    // is an error by default. The project suppresses it with NoWarn, which the
    // response file passes on, so ILGPU compiles the project as csc does.
    // WarningsAsErrors is not passed on, so nullable annotations, which ILGPU's
    // compilation reports as warnings, do not fail it.
    // -----------------------------------------------------------------------

    public sealed class ExperimentalKernels(ITestOutputHelper output)
    {
        [SkippableTheory]
        [InlineData(BackendType.CPU)]
        public async Task Build_NoWarn_CompilesKernelsThatUseExperimentalApis(
            BackendType backend)
        {
            await RequireBackendAsync(backend);

            using var project = new IntegrationProjectFixture(
                "ExperimentalKernels", backend, output);
            try
            {
                var build = await project.BuildAsync();
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stderr: {build.StdErr}");
                var combined = build.FullStdOut + "\n" + build.StdErr;
                Assert.DoesNotContain("EXP0001:", combined, StringComparison.Ordinal);
                var responseFile = project.ReadResponseFile().ReplaceLineEndings("\n");
                Assert.Contains("--no-warn\n", responseFile, StringComparison.Ordinal);
                Assert.Contains("\nEXP0001\n", responseFile, StringComparison.Ordinal);

                var run = await project.RunAsync();
                Assert.False(run.TimedOut, "Binary timed out");
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(run.StdOutLines, expected: ["2", "4", "6"]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        [SkippableFact]
        [Trait("Backend", "Metal")]
        [Trait("Category", "Execution")]
        public Task Metal_NoWarn_CompilesKernelsThatUseExperimentalApis() =>
            Build_NoWarn_CompilesKernelsThatUseExperimentalApis(BackendType.Metal);

        /// <summary>
        /// WarningsAsErrors=nullable fails the build only on warnings that csc
        /// reports. ILGPUC's compilation has no nullable context, so it reports the
        /// nullable annotations in the sources (CS8632, of the nullable group) and
        /// must not make them errors. NoWarn is set as well, so that the build
        /// also fails when ILGPUC ignores the warning settings of the project,
        /// as it did before they were passed to it.
        /// </summary>
        [SkippableFact]
        public async Task Build_WarningsAsErrorsNullable_CompilesNullableAnnotations()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "ExperimentalKernels", BackendType.CPU, output);
            try
            {
                var build = await project.BuildAsync(
                    new Dictionary<string, string>
                    {
                        ["NoWarn"] = "EXP0001",
                        ["WarningsAsErrors"] = "nullable",
                    });
                var combined = build.FullStdOut + "\n" + build.StdErr;
                Assert.DoesNotContain("ILGPU1007", combined, StringComparison.Ordinal);
                Assert.DoesNotContain("CS8632", combined, StringComparison.Ordinal);
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stderr: {build.StdErr}");

                var run = await project.RunAsync();
                Assert.False(run.TimedOut, "Binary timed out");
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(run.StdOutLines, expected: ["2", "4", "6"]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Test 23: TreatWarningsAsErrors — the project's TreatWarningsAsErrors turns
    // ILGPU's warnings into errors, on every build until the cause is fixed.
    // NoWarn and WarningsNotAsErrors still apply to them, and an explicit
    // MSBuildTreatWarningsAsErrors=false keeps them as warnings. The C# compiler's
    // warnings in WarningsNotAsErrors stay warnings.
    // -----------------------------------------------------------------------

    public sealed class TreatWarningsAsErrors(ITestOutputHelper output)
    {
        private const string OpenSiteWarning = "Program.cs(60,9): warning ILGPU1001";
        private const string OpenSiteError = "Program.cs(60,9): error ILGPU1001";

        [SkippableFact]
        public async Task Build_TreatWarningsAsErrors_FailsOnIlgpuWarningsAgain()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "NestedGenericLaunch", BackendType.CPU, output);
            try
            {
                var properties = new Dictionary<string, string>
                {
                    ["TreatWarningsAsErrors"] = "true",
                };
                // The second build must not skip ILGPUC after the failed one
                for (int i = 0; i < 2; ++i)
                {
                    var build = await project.BuildAsync(properties);
                    Assert.False(build.Succeeded,
                        $"Build {i + 1} with TreatWarningsAsErrors succeeded.");
                    var combined = build.FullStdOut + "\n" + build.StdErr;
                    Assert.Contains(OpenSiteError, combined, StringComparison.Ordinal);
                    Assert.DoesNotContain(
                        OpenSiteWarning, combined, StringComparison.Ordinal);
                }
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        /// <summary>
        /// ILGPU's warnings are only reported when ILGPUC runs. After a build that
        /// succeeded with the warning, a build that promotes it to an error, through
        /// TreatWarningsAsErrors, WarningsAsErrors or MSBuildWarningsAsErrors on the
        /// command line, must therefore run ILGPUC again instead of skipping it, and
        /// so must the build that follows when the setting is dropped again.
        /// </summary>
        [SkippableTheory]
        [InlineData("TreatWarningsAsErrors", "true")]
        [InlineData("WarningsAsErrors", "ILGPU1001")]
        [InlineData("MSBuildWarningsAsErrors", "ILGPU1001")]
        public async Task Build_PromotionAfterSuccessfulBuild_RunsIlgpucAgain(
            string property,
            string value)
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "NestedGenericLaunch", BackendType.CPU, output);
            try
            {
                var first = await project.BuildAsync();
                Assert.True(first.Succeeded,
                    $"dotnet build failed (exit {first.ExitCode}). " +
                    $"Stderr: {first.StdErr}");
                Assert.Contains(
                    OpenSiteWarning,
                    first.FullStdOut + "\n" + first.StdErr,
                    StringComparison.Ordinal);

                var strict = await project.BuildAsync(
                    new Dictionary<string, string>
                    {
                        [property] = value,
                    });
                Assert.False(strict.Succeeded,
                    $"Build with {property}={value} after a build that " +
                    "succeeded with the warning succeeded.");
                Assert.Contains(
                    OpenSiteError,
                    strict.FullStdOut + "\n" + strict.StdErr,
                    StringComparison.Ordinal);

                var relaxed = await project.BuildAsync();
                Assert.True(relaxed.Succeeded,
                    $"dotnet build failed (exit {relaxed.ExitCode}). " +
                    $"Stderr: {relaxed.StdErr}");
                Assert.Contains(
                    OpenSiteWarning,
                    relaxed.FullStdOut + "\n" + relaxed.StdErr,
                    StringComparison.Ordinal);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        [SkippableTheory]
        [InlineData("WarningsNotAsErrors", "ILGPU1001", true)]
        [InlineData("NoWarn", "ILGPU1001", false)]
        [InlineData("MSBuildTreatWarningsAsErrors", "false", true)]
        public async Task Build_TreatWarningsAsErrors_HonoursWarningSettings(
            string property, string value, bool warns)
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "NestedGenericLaunch", BackendType.CPU, output);
            try
            {
                var build = await project.BuildAsync(
                    new Dictionary<string, string>
                    {
                        ["TreatWarningsAsErrors"] = "true",
                        [property] = value,
                    });
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stderr: {build.StdErr}");

                var combined = build.FullStdOut + "\n" + build.StdErr;
                Assert.DoesNotContain(OpenSiteError, combined, StringComparison.Ordinal);
                Assert.Equal(
                    warns,
                    combined.Contains(OpenSiteWarning, StringComparison.Ordinal));
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        /// <summary>
        /// MSBuild reads TreatWarningsAsErrors when it evaluates the project, so
        /// it applies to ILGPU's warnings when it is set in a Directory.Build.props.
        /// </summary>
        [SkippableFact]
        public async Task Build_TreatWarningsAsErrorsInDirectoryBuildProps_Fails()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "NestedGenericLaunch", BackendType.CPU, output);
            try
            {
                File.WriteAllText(
                    Path.Combine(project.WorkingDir, "Directory.Build.props"),
                    """
                    <Project>
                      <PropertyGroup>
                        <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                      </PropertyGroup>
                    </Project>
                    """);
                var build = await project.BuildAsync();
                Assert.False(build.Succeeded,
                    "Build with TreatWarningsAsErrors in Directory.Build.props " +
                    "succeeded.");
                var combined = build.FullStdOut + "\n" + build.StdErr;
                Assert.Contains(OpenSiteError, combined, StringComparison.Ordinal);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        /// <summary>
        /// The C# compiler keeps the warnings in WarningsNotAsErrors as warnings,
        /// also when they are named by the nullable group or by a number, which
        /// MSBuild cannot match against the compiler's IDs. A project without
        /// ILGPU warnings must therefore build as it does without ILGPU.
        /// </summary>
        [SkippableFact]
        public async Task Build_TreatWarningsAsErrors_KeepsCompilerWarningsNotAsErrors()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "HelloKernel", BackendType.CPU, output);
            try
            {
                File.WriteAllText(
                    Path.Combine(project.WorkingDir, "Directory.Build.props"),
                    """
                    <Project>
                      <PropertyGroup>
                        <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                        <WarningsNotAsErrors>nullable;618</WarningsNotAsErrors>
                      </PropertyGroup>
                    </Project>
                    """);
                // Warnings CS8600, CS8602 and CS0618
                File.WriteAllText(
                    Path.Combine(project.WorkingDir, "CompilerWarnings.cs"),
                    """
                    namespace HelloKernel;

                    static class CompilerWarnings
                    {
                        [System.Obsolete("Old")]
                        static void Old() { }

                        public static int Length()
                        {
                            string s = null;
                            Old();
                            return s.Length;
                        }
                    }
                    """);
                var build = await project.BuildAsync();
                var combined = build.FullStdOut + "\n" + build.StdErr;
                Assert.DoesNotContain("error CS", combined, StringComparison.Ordinal);
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stderr: {build.StdErr}");
                Assert.Contains("warning CS8600", combined, StringComparison.Ordinal);
                Assert.Contains("warning CS8602", combined, StringComparison.Ordinal);
                Assert.Contains("warning CS0618", combined, StringComparison.Ordinal);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Test 24: CrossAssemblyNullableError — an application calls a library's
    // public generic method that launches a kernel with its T value, with
    // int?. The application's CPU build compiles that instantiation and fails
    // with error ILGPU1200 at the call, since the CPU launcher cannot access
    // the fields of Nullable<T>.
    // -----------------------------------------------------------------------

    public sealed class CrossAssemblyNullableError(ITestOutputHelper output)
    {
        [SkippableFact]
        public async Task Build_CrossAssemblyNullableError_FailsWithDiagnostic()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "CrossAssemblyNullableError", BackendType.CPU, output);
            try
            {
                var build = await project.BuildAsync();
                Assert.False(build.Succeeded,
                    "Expected dotnet build to fail for the int? instantiation of " +
                    "the library's kernel.");
                Assert.NotEqual(0, build.ExitCode);

                var combined = build.FullStdOut + "\n" + build.StdErr;
                var location = GetProgramLocation(
                    "CrossAssemblyNullableError", "Runner.Run<int?>");
                Assert.True(
                    combined.Contains(
                        $"{location}: error ILGPU1200", StringComparison.Ordinal),
                    $"Expected an ILGPU1200 error at {location}, " +
                    $"got:\n{combined}");
                Assert.Contains(
                    "The fields of kernel parameter 'value' of type 'Nullable<int>' " +
                    "cannot be passed to the kernel one by one",
                    combined,
                    StringComparison.Ordinal);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Test 25: CrossAssemblyUnsupportedTypeError — an application calls a
    // library's public generic method that launches a kernel with its T value,
    // with a delegate type and with a struct holding a delegate. The
    // application's build compiles those instantiations and fails with error
    // ILGPU1103 at both calls instead of failing in the kernel code.
    // -----------------------------------------------------------------------

    public sealed class CrossAssemblyUnsupportedTypeError(ITestOutputHelper output)
    {
        [SkippableFact]
        public async Task Build_CrossAssemblyUnsupportedTypeError_FailsWithDiagnostic()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "CrossAssemblyUnsupportedTypeError", BackendType.CPU, output);
            try
            {
                var build = await project.BuildAsync();
                Assert.False(build.Succeeded,
                    "Expected dotnet build to fail for the delegate instantiations " +
                    "of the library's kernel.");
                Assert.NotEqual(0, build.ExitCode);

                var combined = build.FullStdOut + "\n" + build.StdErr;
                foreach (var call in new[]
                {
                    "Runner.Run<Func<int, int>>",
                    "Runner.Run(stream, output.View, new WithOp",
                })
                {
                    var location = GetProgramLocation(
                        "CrossAssemblyUnsupportedTypeError", call);
                    Assert.True(
                        combined.Contains(
                            $"{location}: error ILGPU1103",
                            StringComparison.Ordinal),
                        $"Expected an ILGPU1103 error at {location}, " +
                        $"got:\n{combined}");
                }
                Assert.Contains(
                    "Kernel parameter 'value' of 'Store' with type arguments " +
                    "<System.Func<int, int>> has the delegate type",
                    combined,
                    StringComparison.Ordinal);
                Assert.Contains(
                    "Kernel argument 'value' of 'Store' with type arguments " +
                    "<CrossAssemblyUnsupportedTypeError.WithOp> has the type " +
                    "'CrossAssemblyUnsupportedTypeError.WithOp' with the delegate " +
                    "field 'Op'",
                    combined,
                    StringComparison.Ordinal);
                Assert.DoesNotContain(
                    "internal compiler error",
                    combined,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Test 26: KernelReferenceArgumentError — a string passed to a kernel method
    // and a struct holding a class captured by an inline kernel fail the build
    // with ILGPU1103 errors at the argument and at the capture instead of
    // failing in the kernel code.
    // -----------------------------------------------------------------------

    public sealed class KernelReferenceArgumentError(ITestOutputHelper output)
    {
        [SkippableFact]
        public async Task Build_KernelReferenceArgumentError_FailsWithDiagnostic()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "KernelReferenceArgumentError", BackendType.CPU, output);
            try
            {
                var build = await project.BuildAsync();
                Assert.False(build.Succeeded,
                    "Expected dotnet build to fail for the reference-type kernel " +
                    "arguments.");
                Assert.NotEqual(0, build.ExitCode);

                var combined = build.FullStdOut + "\n" + build.StdErr;
                foreach (var location in new[] { "(42,64)", "(43,50)" })
                {
                    Assert.True(
                        combined.Contains(
                            $"Program.cs{location}: error ILGPU1103",
                            StringComparison.Ordinal),
                        $"Expected an ILGPU1103 error at Program.cs{location}, " +
                        $"got:\n{combined}");
                }
                Assert.Contains(
                    "Kernel argument 'text' has the reference type 'string'",
                    combined,
                    StringComparison.Ordinal);
                Assert.Contains(
                    "Inline kernel captures 'holder' of type " +
                    "'KernelReferenceArgumentError.Holder', whose field 'Box' has the " +
                    "reference type 'KernelReferenceArgumentError.Box'",
                    combined,
                    StringComparison.Ordinal);
                Assert.DoesNotContain(
                    "error ILGPU1200",
                    combined,
                    StringComparison.Ordinal);
                Assert.DoesNotContain(
                    "internal compiler error",
                    combined,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Test 27: LateKernelRegistration — a library registers its kernel after
    // the application created its accelerator, when the runtime initializes
    // the library. The accelerator loads the kernel at its first launch.
    // -----------------------------------------------------------------------

    public sealed class LateKernelRegistration(ITestOutputHelper output)
    {
        [SkippableTheory]
        [InlineData(BackendType.CPU)]
        public async Task Build_LateKernelRegistration_LoadsKernelAtFirstLaunch(
            BackendType backend)
        {
            await RequireBackendAsync(backend);

            using var project = new IntegrationProjectFixture(
                "LateKernelRegistration", backend, output);
            try
            {
                var build = await project.BuildAsync();
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stderr: {build.StdErr}");

                var run = await project.RunAsync();
                Assert.False(run.TimedOut, "Binary timed out");
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected:
                    [
                        "registered 1",
                        "app 2 4 6",
                        "library 3 6 9",
                        "registered 2",
                    ]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        [SkippableFact]
        [Trait("Backend", "Metal")]
        [Trait("Category", "Execution")]
        public Task Metal_LateKernelRegistration_LoadsKernelAtFirstLaunch() =>
            Build_LateKernelRegistration_LoadsKernelAtFirstLaunch(BackendType.Metal);
    }

    // -----------------------------------------------------------------------
    // Test 28: CheckedArithmetic — a project that checks integer arithmetic
    // for overflow (CheckForOverflowUnderflow) compiles the generated kernel
    // code as well, whose arithmetic must still wrap around where the kernel
    // is unchecked.
    // -----------------------------------------------------------------------

    public sealed class CheckedArithmetic(ITestOutputHelper output)
    {
        [SkippableTheory]
        [InlineData(BackendType.CPU)]
        public async Task Build_CheckedArithmetic_WrapsUncheckedKernelArithmetic(
            BackendType backend)
        {
            await RequireBackendAsync(backend);

            using var project = new IntegrationProjectFixture(
                "CheckedArithmetic", backend, output);
            try
            {
                var build = await project.BuildAsync();
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stderr: {build.StdErr}");

                var run = await project.RunAsync();
                Assert.False(run.TimedOut, "Binary timed out");
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected:
                    [
                        "16 48 4294966784 0 2147483655 4294967264 0 613566754 2 1 1",
                        "-2147483648 2147483647 1 -2147483648 -2 -2147483648 0 0 3",
                        "16 48 -512 0 2635249153387078800 0 1 0",
                        "-9223372036854775808 9223372036854775807 1 " +
                            "-9223372036854775808 -9223372036854775808 0",
                        "-131071 4294836225 65534 1 65025 254 1 -131072",
                    ]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        [SkippableFact]
        [Trait("Backend", "Metal")]
        [Trait("Category", "Execution")]
        public Task Metal_CheckedArithmetic_WrapsUncheckedKernelArithmetic() =>
            Build_CheckedArithmetic_WrapsUncheckedKernelArithmetic(BackendType.Metal);
    }

    // -----------------------------------------------------------------------
    // Test 29: MultiBackend — one build for the CPU and a second backend. Every
    // kernel gets a class per backend in a file of its own, and its
    // *_CompiledKernel class launches the one of the accelerator it runs on.
    // Rebuilding for the CPU alone removes the classes of the second backend.
    // Launches on an accelerator without a class name all backends of the
    // build. Two configurations of one backend are a build error.
    // -----------------------------------------------------------------------

    public sealed class MultiBackend(ITestOutputHelper output)
    {
        [SkippableFact]
        [Trait("Backend", "Cuda")]
        [Trait("Category", "Execution")]
        public Task Cuda_MultiBackend_LaunchesKernelOfEachAccelerator() =>
            Build_MultiBackend_LaunchesKernelOfEachAccelerator(BackendType.Cuda);

        private async Task Build_MultiBackend_LaunchesKernelOfEachAccelerator(
            BackendType backend)
        {
            // The kernels of the second backend embed their source, so only
            // running them needs a device of it. CUDA loads binaries only, and a
            // build that is run on a CUDA device compiles them with nvcc, which
            // it then needs, too: Metal and OpenCL compile the source at runtime.
            await RequireBackendAsync(BackendType.CPU);
            if (backend == BackendType.Metal)
                await RequireBackendAsync(backend);
            var hasDevice = Availability.HasRuntimeDevice(backend);
            var compile = backend == BackendType.Cuda && hasDevice;
            if (compile)
            {
                Skip.IfNot(
                    await Availability.IsCompilerAvailableAsync(backend)
                        .ConfigureAwait(false),
                    $"Native compiler for {backend} is not available on this machine");
            }

            using var project = new IntegrationProjectFixture(
                "MultiBackend",
                hasDevice ? backend : BackendType.CPU,
                output,
                new Dictionary<string, string>
                {
                    ["$(ILGPU_BACKEND)"] = $"CPU;{backend}",
                    ["$(ACCELERATOR_TYPES)"] =
                        $"AcceleratorType.CPU, AcceleratorType.{backend}",
                });
            try
            {
                var build = await project.BuildAsync(
                    compile
                        ? new Dictionary<string, string> { ["ILGPUCompile"] = "true" }
                        : null);
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stdout: {build.FullStdOut}\nStderr: {build.StdErr}");

                var generated = project.ListGenerated();
                Assert.Contains("DoubleKernel_CompiledKernel.cs", generated);
                Assert.Contains("DoubleKernel_CompiledKernel_CPU.cs", generated);
                Assert.Contains($"DoubleKernel_CompiledKernel_{backend}.cs", generated);
                Assert.Contains("CPUKernelRegistrar.cs", generated);
                Assert.Contains($"{backend}KernelRegistrar.cs", generated);

                const string Results = "0 2 4 6 | 5 6 7 8 | 0 3 6 9";
                var run = await project.RunAsync();
                Assert.False(run.TimedOut, "Binary timed out");
                Assert.True(run.ExitCode == 0,
                    $"Binary failed (exit {run.ExitCode}). Stderr: {run.StdErr}");
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected:
                    [
                        $"CPU: {Results}",
                        hasDevice ? $"{backend}: {Results}" : $"{backend}: no device",
                    ]);

                // The classes of the second backend must not outlive it
                var cpuBuild = await project.BuildAsync(
                    new Dictionary<string, string> { ["ILGPUBackend"] = "CPU" });
                Assert.True(cpuBuild.Succeeded,
                    $"dotnet build for the CPU failed (exit {cpuBuild.ExitCode}). " +
                    $"Stdout: {cpuBuild.FullStdOut}\nStderr: {cpuBuild.StdErr}");
                generated = project.ListGenerated();
                Assert.DoesNotContain(
                    generated,
                    p => p.Contains("_CompiledKernel_", StringComparison.Ordinal));
                Assert.DoesNotContain($"{backend}KernelRegistrar.cs", generated);

                run = await project.RunAsync();
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected:
                    [
                        $"CPU: {Results}",
                        hasDevice
                            ? $"{backend}: KernelNotCompiledException"
                            : $"{backend}: no device",
                    ]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        [SkippableFact]
        public async Task Build_MultiBackend_ReportsAllBackendsOnOtherAccelerator()
        {
            await RequireBackendAsync(BackendType.CPU);

            // The GPU kernels embed their source, so the build needs no native
            // compiler, and the launches on the CPU find no kernel for it
            using var project = new IntegrationProjectFixture(
                "MultiBackend",
                BackendType.CPU,
                output,
                new Dictionary<string, string>
                {
                    ["$(ILGPU_BACKEND)"] = "Cuda;OpenCL",
                    ["$(ACCELERATOR_TYPES)"] = "AcceleratorType.CPU",
                });
            try
            {
                var build = await project.BuildAsync();
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stdout: {build.FullStdOut}\nStderr: {build.StdErr}");

                var run = await project.RunAsync();
                Assert.False(run.TimedOut, "Binary timed out");
                Assert.True(run.ExitCode == 0,
                    $"Binary failed (exit {run.ExitCode}). Stderr: {run.StdErr}");
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected: ["CPU: KernelNotCompiledException"]);
                Assert.Contains(
                    "Kernel 'MultiBackend.Kernels.DoubleKernel' was not compiled " +
                    "for CPU: it was " +
                    "compiled for Cuda, OpenCL. Add CPU to the ILGPUBackend property",
                    run.StdErr,
                    StringComparison.Ordinal);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        [SkippableFact]
        public async Task Build_TwoConfigurationsOfOneBackend_FailsWithError()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "HelloKernel", BackendType.CPU, output);
            try
            {
                // Launches cannot choose between two CPU kernels
                var build = await project.BuildAsync(
                    new Dictionary<string, string>
                    {
                        ["ILGPUBackendOptions"] = "--simd-width 4 8",
                    });
                Assert.False(build.Succeeded,
                    "Expected the build for two CPU configurations to fail.");
                var combined = build.FullStdOut + "\n" + build.StdErr;
                Assert.Contains(
                    "error : Kernels can be compiled for one CPU configuration " +
                    "only, but the options select 2.",
                    combined,
                    StringComparison.Ordinal);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        [SkippableFact]
        [Trait("Backend", "Metal")]
        [Trait("Category", "Execution")]
        public Task Metal_MultiBackend_LaunchesKernelOfEachAccelerator() =>
            Build_MultiBackend_LaunchesKernelOfEachAccelerator(BackendType.Metal);
    }

    // -----------------------------------------------------------------------
    // Test 30: Incremental — changing ILGPUCompilationOptions or
    // ILGPUBackendOptions on the command line reruns ILGPUKernelCompile with
    // the new options, and building again with the same options skips it.
    // Options quoted with single quotes and backends separated by an escaped
    // semicolon (%3B) on the command line build as well.
    // -----------------------------------------------------------------------

    public sealed class IncrementalOptionChange(ITestOutputHelper output)
    {
        [SkippableFact]
        public async Task Build_Incremental_RebuildsWhenOptionsChange()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "HelloKernel",
                BackendType.CPU,
                output,
                new Dictionary<string, string>
                {
                    ["$(CONTEXT_SETUP)"] =
                        "ILGPU.Runtime.CPU.CPUContextExtensions.CPU(b, 4)"
                });
            try
            {
                var options = new Dictionary<string, string>();
                async Task<DateTime> BuildAsync()
                {
                    // Clear the filesystem's timestamp resolution
                    await Task.Delay(TimeSpan.FromSeconds(2));
                    var build = await project.BuildAsync(options);
                    Assert.True(build.Succeeded,
                        $"dotnet build failed (exit {build.ExitCode}). " +
                        $"Stdout: {build.FullStdOut}\nStderr: {build.StdErr}");
                    return File.GetLastWriteTimeUtc(project.ManifestPath);
                }

                var first = await BuildAsync();

                options["ILGPUCompilationOptions"] = "--optimization-level O0";
                var second = await BuildAsync();
                Assert.True(second > first,
                    $"Expected the kernels to be rebuilt after changing " +
                    $"ILGPUCompilationOptions. First={first:O}, Second={second:O}");
                Assert.Contains(
                    "--optimization-level O0",
                    project.ReadResponseFile(),
                    StringComparison.Ordinal);

                var third = await BuildAsync();
                Assert.Equal(second, third);

                options["ILGPUBackendOptions"] = "--simd-width 4";
                var fourth = await BuildAsync();
                Assert.True(fourth > third,
                    $"Expected the kernels to be rebuilt after changing " +
                    $"ILGPUBackendOptions. Third={third:O}, Fourth={fourth:O}");
                Assert.Contains(
                    "SIMDWidth = 4;",
                    File.ReadAllText(Path.Combine(
                        project.GeneratedDir, "DoubleKernel_CompiledKernel.cs")),
                    StringComparison.Ordinal);

                var run = await project.RunAsync();
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected: ["0", "2", "4", "6"]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        [SkippableFact]
        public async Task Build_QuotedOptionsAndEscapedBackends_BuildsAndRuns()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "HelloKernel",
                BackendType.CPU,
                output,
                new Dictionary<string, string>
                {
                    ["$(CONTEXT_SETUP)"] =
                        "ILGPU.Runtime.CPU.CPUContextExtensions.CPU(b, 4)"
                });
            try
            {
                // Options with values in single quotes, as a Unix shell accepted
                // them when they were part of the command line, and backends
                // separated by an escaped semicolon. The Cuda kernel embeds its
                // source, so the build needs no native compiler.
                var build = await project.BuildAsync(
                    new Dictionary<string, string>
                    {
                        ["ILGPUBackend"] = "CPU%3BCuda",
                        ["ILGPUCompilationOptions"] = "--optimization-level 'O1'",
                        ["ILGPUBackendOptions"] = "--simd-width '4'",
                    });
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stdout: {build.FullStdOut}\nStderr: {build.StdErr}");

                var rsp = project.ReadResponseFile().ReplaceLineEndings("\n");
                Assert.Contains("\n-b\nCPU\nCuda\n", rsp, StringComparison.Ordinal);
                Assert.Contains(
                    "\n--simd-width \"4\"\n--optimization-level \"O1\"\n",
                    rsp,
                    StringComparison.Ordinal);
                Assert.Contains(
                    "SIMDWidth = 4;",
                    File.ReadAllText(Path.Combine(
                        project.GeneratedDir, "DoubleKernel_CompiledKernel_CPU.cs")),
                    StringComparison.Ordinal);
                Assert.Contains(
                    "DoubleKernel_CompiledKernel_Cuda.cs",
                    project.ListGenerated());

                var run = await project.RunAsync();
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected: ["0", "2", "4", "6"]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }

        /// <summary>
        /// A word in single quotes after an equals sign is put in double quotes
        /// as well.
        /// </summary>
        [SkippableFact]
        public async Task Build_QuotedWordAfterEquals_BuildsAndRuns()
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "HelloKernel",
                BackendType.CPU,
                output,
                new Dictionary<string, string>
                {
                    ["$(CONTEXT_SETUP)"] =
                        "ILGPU.Runtime.CPU.CPUContextExtensions.CPU(b, 4)"
                });
            try
            {
                var build = await project.BuildAsync(
                    new Dictionary<string, string>
                    {
                        ["ILGPUCompilationOptions"] = "--optimization-level='O1'",
                        ["ILGPUBackendOptions"] = "--simd-width='4'",
                    });
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Stdout: {build.FullStdOut}\nStderr: {build.StdErr}");

                var rsp = project.ReadResponseFile().ReplaceLineEndings("\n");
                Assert.Contains(
                    "\n--simd-width=\"4\"\n--optimization-level=\"O1\"\n",
                    rsp,
                    StringComparison.Ordinal);

                var run = await project.RunAsync();
                Assert.Equal(0, run.ExitCode);
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected: ["0", "2", "4", "6"]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Test 31: WarningsAsErrors — the classes generated for the kernels compile
    // without warnings, so projects with TreatWarningsAsErrors build for every
    // backend alone and for all of them at once, also with ILGPU's debug mode.
    // The generated files are marked as generated code, which every analyzer
    // of AnalysisMode=All skips.
    // -----------------------------------------------------------------------

    public sealed class WarningsAsErrors(ITestOutputHelper output)
    {
        [SkippableTheory]
        [InlineData("CPU")]
        [InlineData("CPU;Metal;Cuda;OpenCL;ROCm")]
        public Task Build_TreatWarningsAsErrors_BuildsAndRuns(string backends) =>
            BuildsAndRunsAsync(backends);

        [SkippableFact]
        [Trait("Backend", "Metal")]
        [Trait("Category", "Execution")]
        public Task Metal_TreatWarningsAsErrors_BuildsAndRuns() =>
            BuildsAndRunsAsync("Metal");

        [SkippableFact]
        [Trait("Backend", "Cuda")]
        [Trait("Category", "Execution")]
        public Task Cuda_TreatWarningsAsErrors_BuildsAndRuns() =>
            BuildsAndRunsAsync("Cuda");

        [SkippableFact]
        [Trait("Backend", "OpenCL")]
        [Trait("Category", "Execution")]
        public Task OpenCL_TreatWarningsAsErrors_BuildsAndRuns() =>
            BuildsAndRunsAsync("OpenCL");

        [SkippableFact]
        [Trait("Backend", "ROCm")]
        [Trait("Category", "Execution")]
        public Task ROCm_TreatWarningsAsErrors_BuildsAndRuns() =>
            BuildsAndRunsAsync("ROCm");

        private async Task BuildsAndRunsAsync(string backends)
        {
            // The kernels of the GPU backends embed their source, so the build
            // needs no native compiler and only running them needs a device.
            // CUDA and ROCm load binaries only: a build that is run on a device
            // of them compiles the kernels of all its backends, so that the row
            // skips where the compiler of one of them is missing.
            var types = backends.Split(';');
            var compile = types.Any(t =>
                t is "Cuda" or "ROCm" &&
                Availability.HasRuntimeDevice(Enum.Parse<BackendType>(t)));
            if (compile)
            {
                foreach (var type in types.Where(t => t != "CPU"))
                {
                    Skip.IfNot(
                        await Availability.IsCompilerAvailableAsync(
                            Enum.Parse<BackendType>(type)).ConfigureAwait(false),
                        $"Native compiler for {type} is not available on this machine");
                }
            }
            using var project = new IntegrationProjectFixture(
                "MultiBackend",
                BackendType.CPU,
                output,
                new Dictionary<string, string>
                {
                    ["$(ILGPU_BACKEND)"] = backends,
                    ["$(ACCELERATOR_TYPES)"] = string.Join(
                        ", ",
                        types.Select(t => $"AcceleratorType.{t}")),
                });
            try
            {
                var build = await project.BuildAsync(
                    new Dictionary<string, string>
                    {
                        ["TreatWarningsAsErrors"] = "true",
                        // Every analyzer rule as a warning
                        ["AnalysisMode"] = "All",
                        // Assertions give the CPU kernels string temporaries
                        ["ILGPUCompilationOptions"] = "--debug",
                        ["ILGPUCompile"] = compile ? "true" : "false",
                    });
                var combined = build.FullStdOut + "\n" + build.StdErr;
                Assert.True(build.Succeeded,
                    $"dotnet build failed (exit {build.ExitCode}). " +
                    $"Output: {combined}");
                Assert.DoesNotContain("warning CS", combined, StringComparison.Ordinal);

                const string Results = "0 2 4 6 | 5 6 7 8 | 0 3 6 9";
                var run = await project.RunAsync();
                Assert.False(run.TimedOut, "Binary timed out");
                Assert.True(run.ExitCode == 0,
                    $"Binary failed (exit {run.ExitCode}). Stderr: {run.StdErr}");
                OutputVerifier.Verify(
                    run.StdOutLines,
                    expected:
                    [
                        .. types.Select(t =>
                            Availability.HasRuntimeDevice(Enum.Parse<BackendType>(t))
                                ? $"{t}: {Results}"
                                : $"{t}: no device"),
                    ]);
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Test 32: KernelErrorLocations — kernel compile errors point at their
    // source locations, although the kernels are compiled from a rewritten
    // copy of the file: in a kernel method below a multi-line launch, inside
    // a single-line lambda and inside a block lambda.
    // -----------------------------------------------------------------------

    public sealed class KernelErrorLocations(ITestOutputHelper output)
    {
        [SkippableTheory]
        [InlineData("METHOD_KERNEL", "Program.cs(61,14)")]
        [InlineData("SINGLE_LINE_LAMBDA", "Program.cs(34,68)")]
        [InlineData("BLOCK_LAMBDA", "Program.cs(39,18)")]
        public async Task Build_KernelErrorLocations_ReportsSourceLocation(
            string errorCase,
            string expectedLocation)
        {
            await RequireBackendAsync(BackendType.CPU);

            using var project = new IntegrationProjectFixture(
                "KernelErrorLocations",
                BackendType.CPU,
                output,
                new Dictionary<string, string>
                {
                    ["$(ERROR_CASE)"] = errorCase,
                });
            try
            {
                var build = await project.BuildAsync();
                Assert.False(build.Succeeded,
                    "Expected dotnet build to fail for the closure allocated in a " +
                    "loop, but it succeeded.");

                var combined = build.FullStdOut + "\n" + build.StdErr;
                var expected = $"{expectedLocation}: error ILGPU1208";
                Assert.True(
                    combined.Contains(expected, StringComparison.Ordinal),
                    $"Expected an ILGPU1208 error at {expectedLocation}, " +
                    $"got:\n{combined}");
            }
            catch
            {
                project.MarkFailed();
                throw;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    /// <summary>
    /// Returns the location, as <c>Program.cs(line,column)</c>, of the first
    /// occurrence of <paramref name="text"/> in the <c>Program.cs</c> template of
    /// the given integration project, which the build materializes line by line.
    /// </summary>
    private static string GetProgramLocation(string project, string text)
    {
        var lines = File.ReadAllLines(Path.Combine(
            AppContext.BaseDirectory,
            "IntegrationProjects",
            project,
            "Program.cs.template"));
        for (int i = 0; i < lines.Length; ++i)
        {
            int column = lines[i].IndexOf(text, StringComparison.Ordinal);
            if (column >= 0)
                return $"Program.cs({i + 1},{column + 1})";
        }
        throw new InvalidOperationException(
            $"'{text}' is not in the Program.cs template of {project}.");
    }

    private static async Task RequireBackendAsync(BackendType backend)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(backend).ConfigureAwait(false),
            $"Native compiler for {backend} is not available on this machine");
        Skip.IfNot(
            Availability.IsRuntimeAvailable(backend),
            $"No {backend} runtime device available on this machine");
    }

    /// <summary>
    /// Maps a <see cref="BackendType"/> to the AcceleratorType name used by
    /// <see cref="ILGPUC.Backends.KernelRegistrarGenerator"/> when emitting
    /// the <c>{AcceleratorType}KernelRegistrar.cs</c> file.
    /// </summary>
    private static string ExpectedAcceleratorTypeName(BackendType backend) =>
        backend switch
        {
            BackendType.CPU => "CPU",
            BackendType.Metal => "Metal",
            BackendType.Cuda => "Cuda",
            BackendType.ROCm => "ROCm",
            BackendType.OpenCL => "OpenCL",
            _ => throw new ArgumentOutOfRangeException(nameof(backend)),
        };
}
