// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BackendFlagTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime;
using ILGPU.Runtime.Cuda;
using ILGPU.Runtime.Metal;
using ILGPUC.Backends;
using ILGPUC.Backends.Cuda;
using ILGPUC.Backends.Metal;
using ILGPUC.Backends.OpenCL;
using ILGPUC.Backends.ROCm;
using ILGPUC.Compilers;
using System.Reflection;

namespace ILGPUC.CompilerService.Tests;

/// <summary>
/// Pins that <see cref="CompilerFlagPolicy"/> allows every flag that ILGPU's backends
/// send to a native compiler, whatever the compilation properties: a missing rule
/// would make the compiler services reject the native compilation of these kernels.
/// </summary>
public sealed class BackendFlagTests
{
    /// <summary>
    /// Records the compile requests of a backend instead of compiling them.
    /// </summary>
    private sealed class RecordingCompilerManager : ICompilerManager
    {
        public List<CompileRequest> Requests { get; } = [];

        public Task<CompilationResult> CompileAsync(
            CompileRequest request,
            CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(new CompilationResult
            {
                Success = true,
                Target = request.Target,
                OutputType = request.OutputType,
            });
        }

        public Task<CompilationCapabilities> GetCapabilitiesAsync(
            CancellationToken ct) =>
            Task.FromResult(new CompilationCapabilities { Compilers = [] });
    }

    /// <summary>
    /// The ROCm architectures of the tests and of common devices, including target
    /// features as the HIP runtime reports them and generic targets.
    /// </summary>
    private static readonly string[] ROCmArchitectures =
    [
        "gfx1100", "gfx90a", "gfx90a:sramecc+:xnack-", "gfx942", "gfx1030",
        "gfx1201", "gfx11-generic", "gfx10-3-generic",
    ];

    /// <summary>
    /// Every backend that compiles natively: each known CUDA architecture, the ROCm
    /// architectures above, Metal and the OpenCL language versions of both offline
    /// compilers.
    /// </summary>
    private static IEnumerable<Backend> GetBackends()
    {
        var cudaArchitectures = typeof(CudaArchitecture)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.FieldType == typeof(AcceleratorArchitecture))
            .Select(field => (AcceleratorArchitecture)field.GetValue(null)!)
            .ToArray();
        Assert.NotEmpty(cudaArchitectures);
        foreach (var arch in cudaArchitectures)
            yield return new CudaBackend(arch, CudaInstructionSet.ISA_80);
        foreach (var arch in ROCmArchitectures)
            yield return new ROCmBackend(arch);
        yield return new MetalBackend(MetalTargetOS.macOS, MetalGPUFamily.Apple7);
        foreach (var (major, minor) in new[] { (1, 2), (2, 0), (3, 0) })
        {
            yield return new OpenCLIntelBackend(major, minor);
            yield return new OpenCLAmdBackend(
                major,
                minor,
                OpenCLTargets.AmdWavefrontSize);
        }
    }

    /// <summary>
    /// Every combination of the values of the enum and bool compilation properties,
    /// so that a property added later is covered as well.
    /// </summary>
    private static IEnumerable<CompilationProperties> GetAllProperties()
    {
        var constructor = typeof(CompilationProperties)
            .GetConstructors()
            .MaxBy(ctor => ctor.GetParameters().Length)!;
        var choices = constructor.GetParameters()
            .Select(parameter => parameter.ParameterType switch
            {
                { IsEnum: true } type => Enum.GetValues(type).Cast<object?>().ToArray(),
                var type when type == typeof(bool) => new object?[] { false, true },
                _ => new[] { parameter.DefaultValue },
            })
            .ToArray();

        var indices = new int[choices.Length];
        while (true)
        {
            yield return (CompilationProperties)constructor.Invoke(
                [.. indices.Select((index, i) => choices[i][index])]);

            int position = 0;
            while (position < indices.Length &&
                ++indices[position] == choices[position].Length)
            {
                indices[position++] = 0;
            }
            if (position == indices.Length)
                yield break;
        }
    }

    [Fact]
    public async Task AllBackendFlags_AreAllowed()
    {
        var source = new CodeGenerationResult("// kernel", "Kernel");
        var properties = GetAllProperties().ToArray();
        var flagsByTarget = new Dictionary<CompilationTarget, HashSet<string>>();
        foreach (var backend in GetBackends())
        {
            var manager = new RecordingCompilerManager();
            foreach (var property in properties)
                await backend.CompileSourceAsync(source, manager, property);
            Assert.Equal(properties.Length, manager.Requests.Count);

            foreach (var request in manager.Requests)
            {
                if (!flagsByTarget.TryGetValue(request.Target, out var flags))
                    flagsByTarget.Add(request.Target, flags = []);
                flags.Add(request.ExtraFlags ?? string.Empty);
            }
        }

        // Every target compiles natively, with more than one set of flags
        Assert.Equal(Enum.GetValues<CompilationTarget>(), flagsByTarget.Keys.Order());
        foreach (var (target, allFlags) in flagsByTarget)
        {
            Assert.True(allFlags.Count > 1, target.ToString());
            foreach (var flags in allFlags)
            {
                Assert.True(
                    CompilerFlagPolicy.TryValidate(target, flags, out _, out var error),
                    $"{target}: {error}");
            }
        }
    }
}
