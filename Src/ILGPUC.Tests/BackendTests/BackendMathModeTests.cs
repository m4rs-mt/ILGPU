// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BackendMathModeTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Backends.OpenCL;
using ILGPUC.Compilers;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using System;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that the ROCm and OpenCL backends pass the math modes, flushing
/// denormals to zero and the fusion mode to their native compilers and, on
/// OpenCL, to the runtime compilation of the kernel.
/// </summary>
public sealed class BackendMathModeTests
{
    /// <summary>
    /// Divides a sine and adds a square root, which the native compilers
    /// approximate in the fast math modes.
    /// </summary>
    internal static void MathKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data)
    {
        data[index] = MathF.Sin(data[index]) / data[index + 1] +
            MathF.Sqrt(data[index + 2]);
    }

    /// <summary>
    /// Subtracts two products, which native compilers fuse into a multiply-add.
    /// </summary>
    internal static void FusionKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data)
    {
        data[index] = data[index] * data[index + 1] - data[index + 2] * data[index + 3];
    }

    private static readonly MethodInfo Math = GetKernel(nameof(MathKernel));

    private static readonly MethodInfo Fusion = GetKernel(nameof(FusionKernel));

    private static MethodInfo GetKernel(string name) =>
        typeof(BackendMathModeTests).GetMethod(
            name,
            BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// The architecture flag of the ROCm test backend.
    /// </summary>
    private const string ROCmArchFlag = "--offload-arch=gfx1100";

    private static string NormalizeNames(string source) =>
        Regex.Replace(source, @"(?<=_)\d+", "N");

    private static CompilationProperties GetProperties(
        MathMode mathMode,
        FusedMultiplyAddMode fusedMultiplyAdd,
        bool flushToZero) =>
        new(
            MathMode: mathMode,
            FusedMultiplyAddMode: fusedMultiplyAdd,
            EnableMathFlushToZero: flushToZero);

    /// <summary>
    /// Returns the flags of the native compile request of the given backend.
    /// </summary>
    private static async Task<string?> GetCompilerFlagsAsync(
        BackendType backendType,
        Backend backend,
        CompilationProperties properties)
    {
        using var helper = new CompilationHelper(backendType);
        var source = helper.GenerateBackendCode(Math, backendType, properties);

        var manager = new RecordingCompilerManager();
        await backend.CompileSourceAsync(source, manager, properties);
        Assert.NotNull(manager.Request);
        return manager.Request.ExtraFlags;
    }

    /// <summary>
    /// Both fast math modes select the fast math of hipcc, which keeps
    /// denormals, and flush them to zero with its own flag, which flushing to
    /// zero adds in every math mode. Turning fusion off disables it after the
    /// fast math flag, which would allow it, and the default properties keep
    /// the flags unchanged.
    /// </summary>
    [Theory]
    [InlineData(MathMode.Default, FusedMultiplyAddMode.Fast, false, "")]
    [InlineData(
        MathMode.Default,
        FusedMultiplyAddMode.Fast,
        true,
        " -fgpu-flush-denormals-to-zero")]
    [InlineData(MathMode.Default, FusedMultiplyAddMode.Off, false, " -ffp-contract=off")]
    [InlineData(
        MathMode.Default,
        FusedMultiplyAddMode.Off,
        true,
        " -fgpu-flush-denormals-to-zero -ffp-contract=off")]
    [InlineData(
        MathMode.Fast,
        FusedMultiplyAddMode.Fast,
        false,
        " -ffast-math -fgpu-flush-denormals-to-zero")]
    [InlineData(
        MathMode.Fast,
        FusedMultiplyAddMode.Fast,
        true,
        " -ffast-math -fgpu-flush-denormals-to-zero")]
    [InlineData(
        MathMode.Fast,
        FusedMultiplyAddMode.Off,
        false,
        " -ffast-math -fgpu-flush-denormals-to-zero -ffp-contract=off")]
    [InlineData(
        MathMode.Fast,
        FusedMultiplyAddMode.Off,
        true,
        " -ffast-math -fgpu-flush-denormals-to-zero -ffp-contract=off")]
    [InlineData(
        MathMode.Fast32BitOnly,
        FusedMultiplyAddMode.Fast,
        false,
        " -ffast-math -fgpu-flush-denormals-to-zero")]
    [InlineData(
        MathMode.Fast32BitOnly,
        FusedMultiplyAddMode.Fast,
        true,
        " -ffast-math -fgpu-flush-denormals-to-zero")]
    [InlineData(
        MathMode.Fast32BitOnly,
        FusedMultiplyAddMode.Off,
        false,
        " -ffast-math -fgpu-flush-denormals-to-zero -ffp-contract=off")]
    [InlineData(
        MathMode.Fast32BitOnly,
        FusedMultiplyAddMode.Off,
        true,
        " -ffast-math -fgpu-flush-denormals-to-zero -ffp-contract=off")]
    public async Task ROCm_SelectsCompilerFlags(
        MathMode mathMode,
        FusedMultiplyAddMode fusedMultiplyAdd,
        bool flushToZero,
        string flags)
    {
        var properties = GetProperties(mathMode, fusedMultiplyAdd, flushToZero);
        Assert.Equal(
            ROCmArchFlag + flags,
            await GetCompilerFlagsAsync(
                BackendType.ROCm,
                CompilationHelper.CreateBackend(BackendType.ROCm),
                properties));
    }

    /// <summary>
    /// Both offline compilers of OpenCL receive the fast relaxed math of the
    /// fast math modes and the permission to flush denormals to zero, which
    /// the fast relaxed math does not imply. With fusion turned off, the fast
    /// math modes pass the parts of the fast relaxed math that do not allow
    /// the compiler to fuse multiplications and additions (<c>mad</c>). The
    /// expected options are literals, not computed like the backend does.
    /// </summary>
    [Theory]
    [InlineData(MathMode.Default, FusedMultiplyAddMode.Fast, false, null)]
    [InlineData(
        MathMode.Default,
        FusedMultiplyAddMode.Fast,
        true,
        "-cl-denorms-are-zero")]
    [InlineData(MathMode.Default, FusedMultiplyAddMode.Off, false, null)]
    [InlineData(
        MathMode.Default,
        FusedMultiplyAddMode.Off,
        true,
        "-cl-denorms-are-zero")]
    [InlineData(
        MathMode.Fast,
        FusedMultiplyAddMode.Fast,
        false,
        "-cl-fast-relaxed-math")]
    [InlineData(
        MathMode.Fast,
        FusedMultiplyAddMode.Fast,
        true,
        "-cl-fast-relaxed-math -cl-denorms-are-zero")]
    [InlineData(
        MathMode.Fast,
        FusedMultiplyAddMode.Off,
        false,
        "-cl-no-signed-zeros -cl-finite-math-only")]
    [InlineData(
        MathMode.Fast,
        FusedMultiplyAddMode.Off,
        true,
        "-cl-no-signed-zeros -cl-finite-math-only -cl-denorms-are-zero")]
    [InlineData(
        MathMode.Fast32BitOnly,
        FusedMultiplyAddMode.Fast,
        false,
        "-cl-fast-relaxed-math")]
    [InlineData(
        MathMode.Fast32BitOnly,
        FusedMultiplyAddMode.Fast,
        true,
        "-cl-fast-relaxed-math -cl-denorms-are-zero")]
    [InlineData(
        MathMode.Fast32BitOnly,
        FusedMultiplyAddMode.Off,
        false,
        "-cl-no-signed-zeros -cl-finite-math-only")]
    [InlineData(
        MathMode.Fast32BitOnly,
        FusedMultiplyAddMode.Off,
        true,
        "-cl-no-signed-zeros -cl-finite-math-only -cl-denorms-are-zero")]
    public async Task OpenCL_SelectsCompilerOptions(
        MathMode mathMode,
        FusedMultiplyAddMode fusedMultiplyAdd,
        bool flushToZero,
        string? expected)
    {
        var properties = GetProperties(mathMode, fusedMultiplyAdd, flushToZero);
        Assert.Equal(
            expected,
            await GetCompilerFlagsAsync(
                BackendType.OpenCL,
                new OpenCLIntelBackend(2, 0),
                properties));
        Assert.Equal(
            expected,
            await GetCompilerFlagsAsync(
                BackendType.OpenCL,
                new OpenCLAmdBackend(2, 0, OpenCLTargets.AmdWavefrontSize),
                properties));
    }

    /// <summary>
    /// The runtime builds the program of a kernel, from its SPIR-V binary or
    /// from its embedded source, with the same options as the offline
    /// compilation.
    /// </summary>
    [Theory]
    [InlineData(MathMode.Default, FusedMultiplyAddMode.Fast, false, false, null)]
    [InlineData(MathMode.Default, FusedMultiplyAddMode.Fast, false, true, null)]
    [InlineData(
        MathMode.Default,
        FusedMultiplyAddMode.Fast,
        true,
        false,
        "-cl-denorms-are-zero")]
    [InlineData(
        MathMode.Default,
        FusedMultiplyAddMode.Off,
        true,
        true,
        "-cl-denorms-are-zero")]
    [InlineData(
        MathMode.Fast,
        FusedMultiplyAddMode.Fast,
        false,
        false,
        "-cl-fast-relaxed-math")]
    [InlineData(
        MathMode.Fast,
        FusedMultiplyAddMode.Fast,
        false,
        true,
        "-cl-fast-relaxed-math")]
    [InlineData(
        MathMode.Fast,
        FusedMultiplyAddMode.Off,
        false,
        false,
        "-cl-no-signed-zeros -cl-finite-math-only")]
    [InlineData(
        MathMode.Fast,
        FusedMultiplyAddMode.Off,
        true,
        true,
        "-cl-no-signed-zeros -cl-finite-math-only -cl-denorms-are-zero")]
    [InlineData(
        MathMode.Fast32BitOnly,
        FusedMultiplyAddMode.Fast,
        true,
        true,
        "-cl-fast-relaxed-math -cl-denorms-are-zero")]
    public void OpenCL_LauncherPassesBuildOptions(
        MathMode mathMode,
        FusedMultiplyAddMode fusedMultiplyAdd,
        bool flushToZero,
        bool embedBinary,
        string? options)
    {
        var properties = GetProperties(mathMode, fusedMultiplyAdd, flushToZero);
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var module = helper.CompileToModule(Math, properties, BackendType.OpenCL);
        var optimizedModule = properties.OptimizationLevel.CreateTransformer()
            .Apply(properties, helper.TypeManager, module);
        var backend = CompilationHelper.CreateBackend(BackendType.OpenCL);
        var compiled = backend.GenerateCode(
            properties,
            helper.TypeManager,
            optimizedModule);
        using var generator = new CompiledKernelGenerator(
            backend.CreateCompiledKernelEmitter(),
            backend.CreateLauncherEmitter(),
            optimizedModule,
            compiled,
            Guid.NewGuid(),
            compiledBinary: embedBinary ? [0x03, 0x02, 0x23, 0x07] : null);
        var wrapper = generator.Generate().SourceCode;

        // Without a binary, the source is passed to the base constructor
        Assert.Equal(!embedBinary, Regex.IsMatch(wrapper, @"\bKernelSource[,)]"));
        if (options is null)
        {
            Assert.DoesNotContain("buildOptions:", wrapper, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains(
                $"buildOptions: \"{options}\")",
                wrapper,
                StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Neither OpenCL C nor HIP have a pragma for fast math or flushing
    /// denormals to zero, so the source is the same in all math modes (the
    /// 32-bit mode also narrows doubles, which this kernel has none of).
    /// </summary>
    [Theory]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.ROCm)]
    public void Source_IsIndependentOfMathMode(BackendType backendType)
    {
        using var helper = new CompilationHelper(backendType);
        var expected = NormalizeNames(helper.GenerateBackendCode(
            Math,
            backendType,
            new()).SourceCode);
        foreach (var mathMode in Enum.GetValues<MathMode>())
        {
            foreach (bool flushToZero in new[] { false, true })
            {
                var source = helper.GenerateBackendCode(
                    Math,
                    backendType,
                    GetProperties(mathMode, FusedMultiplyAddMode.Fast, flushToZero));
                Assert.Equal(expected, NormalizeNames(source.SourceCode));
            }
        }
    }

    /// <summary>
    /// Forwards the ROCm compile requests of the backend to the native
    /// compiler, asking hipcc for the assembly instead of the code object.
    /// </summary>
    private sealed class AssemblyCompilerManager(ICompilerManager manager) :
        ICompilerManager
    {
        public Task<CompilationResult> CompileAsync(
            CompileRequest request,
            CancellationToken ct) =>
            manager.CompileAsync(
                new CompileRequest
                {
                    // The flags in a comment key the caches of compiler
                    // services by the flags in any case
                    SourceCode = request.SourceCode +
                        $"\n// {request.ExtraFlags} -S\n",
                    Target = request.Target,
                    OutputType = request.OutputType,
                    OptimizationLevel = request.OptimizationLevel,
                    IncludePaths = request.IncludePaths,
                    CompilerDirectives = request.CompilerDirectives,
                    ExtraFlags = request.ExtraFlags + " -S",
                },
                ct);

        public Task<CompilationCapabilities> GetCapabilitiesAsync(
            CancellationToken ct) =>
            manager.GetCapabilitiesAsync(ct);
    }

    /// <summary>
    /// Compiles the given kernel with hipcc to assembly.
    /// </summary>
    private static async Task<string> CompileROCmAssemblyAsync(
        MethodInfo kernel,
        CompilationProperties properties)
    {
        using var helper = new CompilationHelper(BackendType.ROCm);
        var source = helper.GenerateBackendCode(kernel, BackendType.ROCm, properties);
        var target = Availability.MapToTarget(BackendType.ROCm)!.Value;
        var manager = new AssemblyCompilerManager(
            await CompilerManagerFactory.ResolveAsync(target));
        var backend = CompilationHelper.CreateBackend(BackendType.ROCm);
        var result = await backend.CompileSourceAsync(source, manager, properties);

        Assert.NotNull(result);
        Assert.True(result.Success, $"Native compilation failed: {result.StdErr}");
        return System.Text.Encoding.UTF8.GetString(
            Convert.FromBase64String(result.Output!));
    }

    private static int Count(string assembly, string pattern) =>
        Regex.Matches(assembly, pattern, RegexOptions.Multiline).Count;

    /// <summary>
    /// hipcc compiles the kernels to assembly that follows the flags: the fast
    /// math modes use the hardware sine and an approximate division, the fast
    /// math modes and flushing to zero set the float denormal mode of the
    /// kernel to flush, and turning fusion off keeps the products and the
    /// difference apart even in the fast math modes.
    /// </summary>
    [SkippableTheory]
    [InlineData(MathMode.Default, FusedMultiplyAddMode.Fast, false)]
    [InlineData(MathMode.Default, FusedMultiplyAddMode.Fast, true)]
    [InlineData(MathMode.Default, FusedMultiplyAddMode.Off, false)]
    [InlineData(MathMode.Fast, FusedMultiplyAddMode.Fast, false)]
    [InlineData(MathMode.Fast, FusedMultiplyAddMode.Fast, true)]
    [InlineData(MathMode.Fast, FusedMultiplyAddMode.Off, false)]
    [InlineData(MathMode.Fast32BitOnly, FusedMultiplyAddMode.Off, true)]
    [Trait("Backend", "ROCm")]
    public async Task ROCm_NativeCompilation(
        MathMode mathMode,
        FusedMultiplyAddMode fusedMultiplyAdd,
        bool flushToZero)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(BackendType.ROCm),
            "Native compiler for ROCm is not available");

        var properties = GetProperties(mathMode, fusedMultiplyAdd, flushToZero);
        var math = await CompileROCmAssemblyAsync(Math, properties);

        // Compiler services that predate the extra flags of the requests
        // compile a code object without any flags
        Skip.IfNot(
            math.Contains("amdgcn-amd-amdhsa--gfx1100", StringComparison.Ordinal),
            "The compiler service does not pass the compiler flags to hipcc yet");

        bool fast = mathMode != MathMode.Default;
        bool flushes = fast || flushToZero;
        Assert.Equal(fast, Count(math, @"\bv_sin_f32") > 0);
        Assert.Equal(!fast, Count(math, @"\bv_div_scale_f32") > 0);
        Assert.Equal(
            flushes ? 1 : 0,
            Count(math, @"^\s*\.amdhsa_float_denorm_mode_32 0\s*$"));
        Assert.Equal(
            flushes ? 0 : 1,
            Count(math, @"^\s*\.amdhsa_float_denorm_mode_32 3\s*$"));

        // Without flushing to zero, a multiply-add is a fused one; with it,
        // the unfused v_mad_f32 is also allowed with fusion off, as it rounds
        // the product like the separate operations
        var fusion = await CompileROCmAssemblyAsync(Fusion, properties);
        Assert.Equal(
            fusedMultiplyAdd == FusedMultiplyAddMode.Fast,
            Count(fusion, @"\bv_(dual_)?(fma|fmac|pk_fma)_f32") > 0);
    }
}
