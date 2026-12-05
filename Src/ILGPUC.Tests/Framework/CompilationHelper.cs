// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CompilationHelper.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
using ILGPU.Runtime;
using ILGPU.Runtime.Cuda;
using ILGPU.Runtime.Metal;
using ILGPU.Util;
using ILGPUC.Backends;
using ILGPUC.Backends.CPU;
using ILGPUC.Backends.Cuda;
using ILGPUC.Backends.Metal;
using ILGPUC.Backends.OpenCL;
using ILGPUC.Backends.ROCm;
using ILGPUC.Compilers;
using ILGPUC.Frontend;
using ILGPUC.Frontend.Intrinsic;
using ILGPUC.IR;
using ILGPUC.IR.ModuleValues.Construction;
using ILGPUC.IR.Transformations;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using IRModule = ILGPUC.IR.ModuleValues.Module;

namespace ILGPUC.Tests.Framework;

/// <summary>
/// Wraps the ILGPUC compilation pipeline for test use, exposing intermediate results
/// at each stage instead of writing files.
/// </summary>
/// <remarks>
/// Every stage records the compiler assertions it trips and fails the current test on
/// any of them (see <see cref="AssertionRecorder"/>), unless the test has started a
/// recorder itself, which then keeps the failures.
/// </remarks>
sealed class CompilationHelper : DisposeBase
{
    /// <summary>Flag used to ensure intrinsics are only initialized once.</summary>
    private static int s_intrinsicsInitialized;

    /// <summary>
    /// Disassembly and debug-symbol cache shared by all compilations that do not
    /// pass their own cache. Test kernels live in assemblies that are never
    /// unloaded, so sharing the cache across tests is safe.
    /// </summary>
    private static readonly ILFrontendCache s_frontendCache = new();

    /// <summary>The backend type used when no explicit backend is specified.</summary>
    private readonly BackendType _defaultBackendType;

    /// <summary>Shared type information manager used across all compilation stages.</summary>
    private readonly TypeInformationManager _typeManager;

    /// <summary>
    /// Creates a new <see cref="CompilationHelper"/> using the given default backend.
    /// </summary>
    /// <param name="backendType">The backend to use when none is explicitly specified.</param>
    public CompilationHelper(BackendType backendType = BackendType.CPU)
    {
        _defaultBackendType = backendType;
        _typeManager = new TypeInformationManager();
        EnsureIntrinsicsInitialized();
    }

    /// <summary>
    /// Returns the shared type information manager. Intended for tests that
    /// apply individual transformations to a module produced by
    /// <see cref="CompileToModule"/>.
    /// </summary>
    public TypeInformationManager TypeManager => _typeManager;

    /// <summary>
    /// Initializes the intrinsic registry exactly once across all test instances.
    /// </summary>
    private static void EnsureIntrinsicsInitialized()
    {
        if (Interlocked.CompareExchange(ref s_intrinsicsInitialized, 1, 0) == 0)
            Intrinsics.Init();
    }

    /// <summary>
    /// Stage 0: IL -> sealed Module (unoptimized). Uses the shared frontend cache
    /// unless <paramref name="frontendCache"/> is given.
    /// </summary>
    public IRModule CompileToModule(
        MethodInfo method,
        CompilationProperties? props = null,
        BackendType? backendType = null,
        ILFrontendCache? frontendCache = null) =>
        CompileToModule(method, props, backendType, frontendCache, out _);

    /// <summary>
    /// Stage 0: IL -> sealed Module (unoptimized), also returning the helper
    /// methods whose code generation failed.
    /// </summary>
    public IRModule CompileToModule(
        MethodInfo method,
        CompilationProperties? props,
        BackendType? backendType,
        ILFrontendCache? frontendCache,
        out IReadOnlyDictionary<MethodBase, Exception> failedMethods)
    {
        var module = CompileToModuleWithFrontend(
            method,
            props,
            backendType,
            frontendCache,
            out var frontend);
        failedMethods = frontend.FailedMethods;
        return module;
    }

    /// <summary>
    /// Stage 0: IL -> sealed Module (unoptimized), also returning the frontend
    /// that generated it.
    /// </summary>
    public IRModule CompileToModuleWithFrontend(
        MethodInfo method,
        CompilationProperties? props,
        BackendType? backendType,
        ILFrontendCache? frontendCache,
        out ILFrontend frontend)
    {
        ILFrontend? generator = null;
        var module = AssertionRecorder.Record(() => GenerateModule(
            method,
            props,
            backendType,
            frontendCache,
            out generator));
        frontend = generator!;
        return module;
    }

    /// <summary>
    /// Generates the sealed module of <paramref name="method"/> without recording.
    /// </summary>
    private IRModule GenerateModule(
        MethodInfo method,
        CompilationProperties? props,
        BackendType? backendType,
        ILFrontendCache? frontendCache,
        out ILFrontend frontend)
    {
        var properties = props ?? new CompilationProperties();
        var bt = backendType ?? _defaultBackendType;

        frontend = new ILFrontend(
            bt,
            frontendCache ?? s_frontendCache,
            GetAssemblyDir(method));
        frontend.LoadMethods([method]);

        var moduleBuilder = new ModuleBuilder(
            properties,
            new Generation(),
            Location.Unknown,
            _typeManager);
        frontend.GenerateCode(moduleBuilder, [method]);

        var entryPointHandle = moduleBuilder.GetMethod(method).Declaration.Handle;
        return moduleBuilder.Seal(entryPointHandle);
    }

    /// <summary>
    /// Stage 1: dump normalized IR at any pipeline point.
    /// </summary>
    public string GetNormalizedIR(
        MethodInfo method,
        IRDumpPoint point,
        CompilationProperties? props = null,
        BackendType? backend = null) =>
        AssertionRecorder.Record(
            () => GetNormalizedIRCore(method, point, props, backend));

    /// <summary>
    /// Implements <see cref="GetNormalizedIR"/> without recording.
    /// </summary>
    private string GetNormalizedIRCore(
        MethodInfo method,
        IRDumpPoint point,
        CompilationProperties? props,
        BackendType? backend)
    {
        var properties = props ?? new CompilationProperties();
        var bt = backend ?? _defaultBackendType;

        var rawModule = CompileToModule(method, properties, bt);

        return point switch
        {
            IRDumpPoint.AfterFrontend => DumpNormalized(rawModule, point),
            IRDumpPoint.AfterGlobalOpt => DumpAfterGlobalOpt(
                rawModule, properties, point),
            IRDumpPoint.AfterBackendTransforms => DumpAfterBackendTransforms(
                rawModule, properties, bt, point),
            _ => throw new ArgumentOutOfRangeException(nameof(point))
        };
    }

    /// <summary>
    /// Stage 2: generate backend source code, with the test backend of the given
    /// type or the given backend instance.
    /// </summary>
    public CodeGenerationResult GenerateBackendCode(
        MethodInfo method,
        BackendType backend,
        CompilationProperties? props = null,
        Backend? backendInstance = null) =>
        AssertionRecorder.Record(
            () => GenerateBackendCodeCore(method, backend, props, backendInstance));

    /// <summary>
    /// Implements the <c>GenerateBackendCode</c> overload of a backend type
    /// without recording.
    /// </summary>
    private CodeGenerationResult GenerateBackendCodeCore(
        MethodInfo method,
        BackendType backend,
        CompilationProperties? props,
        Backend? backendInstance)
    {
        var properties = props ?? new CompilationProperties();
        var optimizedModule = CompileAndOptimize(method, properties, backend);

        // Generate code
        backendInstance ??= CreateBackend(backend);
        return backendInstance.GenerateCode(properties, _typeManager, optimizedModule);
    }

    /// <summary>
    /// Compiles the given method to a module, applies the global optimizations
    /// and verifies that no call of a helper whose code generation failed remains.
    /// This is the pipeline that all code generating stages share.
    /// </summary>
    private IRModule CompileAndOptimize(
        MethodInfo method,
        CompilationProperties properties,
        BackendType backend)
    {
        var rawModule = CompileToModule(
            method, properties, backend, null, out var failedMethods);

        var optTransformer = properties.OptimizationLevel.CreateTransformer();
        var optimizedModule = optTransformer.Apply(properties, _typeManager, rawModule);
        FailedMethodVerifier.Verify(optimizedModule, failedMethods);
        return optimizedModule;
    }

    /// <summary>
    /// Stage 2: generate backend source code with the given backend, such as a
    /// backend for another architecture than <see cref="CreateBackend"/> uses.
    /// </summary>
    internal CodeGenerationResult GenerateBackendCode(
        MethodInfo method,
        Backend backendInstance,
        CompilationProperties? props = null)
    {
        var properties = props ?? new CompilationProperties();
        var rawModule = CompileToModule(
            method, properties, backendInstance.BackendType, null, out var failedMethods);

        var optTransformer = properties.OptimizationLevel.CreateTransformer();
        var optimizedModule = optTransformer.Apply(properties, _typeManager, rawModule);
        FailedMethodVerifier.Verify(optimizedModule, failedMethods);

        return backendInstance.GenerateCode(properties, _typeManager, optimizedModule);
    }

    /// <summary>
    /// Stage 2a: generate backend source code and the C# launcher wrapper for the
    /// given launch, without native compilation, with the test backend of the
    /// given type or the given backend instance, optionally with the accessors of
    /// the user fields of struct parameters and the user type names of the
    /// parameters that the Roslyn frontend extracts. A given binary is embedded
    /// as the native binary of the kernel.
    /// </summary>
    public (CodeGenerationResult Compiled, string Wrapper) GenerateLauncher(
        MethodInfo method,
        BackendType backend,
        EntryPointLaunch? launch = null,
        CompilationProperties? props = null,
        string? displayName = null,
        Backend? backendInstance = null,
        string[]?[]? launchParamFieldAccessors = null,
        string[]? launchParamTypeNames = null,
        byte[]? compiledBinary = null) =>
        AssertionRecorder.Record(
            () => GenerateLauncherCore(
                method,
                backend,
                launch,
                props,
                displayName,
                backendInstance,
                launchParamFieldAccessors,
                launchParamTypeNames,
                compiledBinary));

    /// <summary>
    /// Implements <see cref="GenerateLauncher"/> without recording.
    /// </summary>
    private (CodeGenerationResult Compiled, string Wrapper) GenerateLauncherCore(
        MethodInfo method,
        BackendType backend,
        EntryPointLaunch? launch,
        CompilationProperties? props,
        string? displayName,
        Backend? backendInstance,
        string[]?[]? launchParamFieldAccessors,
        string[]? launchParamTypeNames,
        byte[]? compiledBinary)
    {
        var properties = props ?? new CompilationProperties();
        var optimizedModule = CompileAndOptimize(method, properties, backend);

        backendInstance ??= CreateBackend(backend);
        var compiled = backendInstance.GenerateCode(
            properties, _typeManager, optimizedModule, launch);

        // The wrapper is generated from the pre-backend-transform module
        using var kernelGen = new CompiledKernelGenerator(
            backendInstance.CreateCompiledKernelEmitter(),
            backendInstance.CreateLauncherEmitter(),
            optimizedModule,
            compiled,
            Guid.NewGuid(),
            launchParamTypeNames: launchParamTypeNames,
            launchParamFieldAccessors: launchParamFieldAccessors,
            compiledBinary: compiledBinary,
            launch: launch,
            displayName: displayName,
            embedSource: properties.EmbedKernelSource);
        return (compiled, kernelGen.Generate().SourceCode);
    }

    /// <summary>
    /// Stage 2a: generate backend source code and the compiled kernel class
    /// as the build command generates them for a launch site, with the
    /// user-facing parameter type names and struct field accessors of the
    /// launch.
    /// </summary>
    public (CodeGenerationResult Compiled, CompiledKernelGenerationResult Kernel)
        GenerateCompiledKernel(
            MethodInfo method,
            BackendType backend,
            EntryPointLaunch launch,
            string[] launchParamTypeNames,
            string[]?[] launchParamFieldAccessors,
            CompilationProperties? props = null)
    {
        var properties = props ?? new CompilationProperties();
        var rawModule = CompileToModule(
            method, properties, backend, null, out var failedMethods);

        var optTransformer = properties.OptimizationLevel.CreateTransformer();
        var optimizedModule = optTransformer.Apply(properties, _typeManager, rawModule);
        FailedMethodVerifier.Verify(optimizedModule, failedMethods);

        var backendInstance = CreateBackend(backend);
        var compiled = backendInstance.GenerateCode(
            properties, _typeManager, optimizedModule, launch);

        using var kernelGen = new CompiledKernelGenerator(
            backendInstance.CreateCompiledKernelEmitter(),
            backendInstance.CreateLauncherEmitter(),
            optimizedModule,
            compiled,
            Guid.NewGuid(),
            kernelName: method.Name,
            launchParamTypeNames: launchParamTypeNames,
            launchParamFieldAccessors: launchParamFieldAccessors,
            launch: launch);
        return (compiled, kernelGen.Generate());
    }

    /// <summary>
    /// Stage 2b: compile via native compiler.
    /// </summary>
    public Task<CompilationResult?> CompileToNativeAsync(
        MethodInfo method,
        BackendType backend,
        CompilationProperties? props = null,
        CancellationToken ct = default) =>
        AssertionRecorder.RecordAsync(
            () => CompileToNativeCoreAsync(method, backend, props, ct));

    /// <summary>
    /// Implements <see cref="CompileToNativeAsync"/> without recording.
    /// </summary>
    private async Task<CompilationResult?> CompileToNativeCoreAsync(
        MethodInfo method,
        BackendType backend,
        CompilationProperties? props,
        CancellationToken ct)
    {
        var properties = props ?? new CompilationProperties();
        var optimizedModule = CompileAndOptimize(method, properties, backend);

        var backendInstance = CreateBackend(backend);
        var codeGenResult = backendInstance.GenerateCode(
            properties, _typeManager, optimizedModule);

        var target = Availability.MapToTarget(backend)
            ?? throw new InvalidOperationException(
                $"Backend '{backend}' has no native compilation target.");
        var compilerManager = await CompilerManagerFactory
            .ResolveAsync(target, ct).ConfigureAwait(false);
        return await backendInstance
            .CompileSourceAsync(codeGenResult, compilerManager, properties, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Stage 2b for the single-warp variant of a kernel: compiles the variant that
    /// the given launch of the kernel gets via the native compiler, or returns
    /// <see langword="null"/> if it gets no variant.
    /// </summary>
    public Task<CompilationResult?> CompileSingleWarpVariantToNativeAsync(
        MethodInfo method,
        BackendType backend,
        EntryPointLaunch launch,
        CompilationProperties? props = null,
        CancellationToken ct = default) =>
        CompileVariantToNativeAsync(
            method,
            backend,
            launch,
            result => result.SingleWarpVariant?.Code,
            props,
            ct);

    /// <summary>
    /// Stage 2b for the fallback variant of a kernel: compiles the variant that
    /// the given launch of the kernel gets via the native compiler, or returns
    /// <see langword="null"/> if it gets no variant.
    /// </summary>
    public Task<CompilationResult?> CompileFallbackVariantToNativeAsync(
        MethodInfo method,
        BackendType backend,
        EntryPointLaunch launch,
        CompilationProperties? props = null,
        CancellationToken ct = default) =>
        CompileVariantToNativeAsync(
            method,
            backend,
            launch,
            result => result.FallbackVariant?.Code,
            props,
            ct);

    /// <summary>
    /// Compiles the variant of a kernel that the given selector returns via the
    /// native compiler, or returns <see langword="null"/> if it returns none.
    /// </summary>
    private async Task<CompilationResult?> CompileVariantToNativeAsync(
        MethodInfo method,
        BackendType backend,
        EntryPointLaunch launch,
        Func<CodeGenerationResult, CodeGenerationResult?> selectVariant,
        CompilationProperties? props,
        CancellationToken ct)
    {
        var properties = props ?? new CompilationProperties();
        var rawModule = CompileToModule(
            method, properties, backend, null, out var failedMethods);

        var optTransformer = properties.OptimizationLevel.CreateTransformer();
        var optimizedModule = optTransformer.Apply(properties, _typeManager, rawModule);
        FailedMethodVerifier.Verify(optimizedModule, failedMethods);

        var backendInstance = CreateBackend(backend);
        var codeGenResult = backendInstance.GenerateCode(
            properties, _typeManager, optimizedModule, launch);
        if (selectVariant(codeGenResult) is not { } variant)
            return null;

        var target = Availability.MapToTarget(backend)
            ?? throw new InvalidOperationException(
                $"Backend '{backend}' has no native compilation target.");
        var compilerManager = await CompilerManagerFactory
            .ResolveAsync(target, ct).ConfigureAwait(false);
        return await backendInstance
            .CompileSourceAsync(variant, compilerManager, properties, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Applies global optimizations and returns a normalized IR dump at
    /// <see cref="IRDumpPoint.AfterGlobalOpt"/>.
    /// </summary>
    private string DumpAfterGlobalOpt(
        IRModule rawModule,
        CompilationProperties properties,
        IRDumpPoint point)
    {
        var optTransformer = properties.OptimizationLevel.CreateTransformer();
        var optimizedModule = optTransformer.Apply(properties, _typeManager, rawModule);
        return DumpNormalized(
            optimizedModule,
            point,
            $"opt: {properties.OptimizationLevel}");
    }

    /// <summary>
    /// Applies global optimizations followed by backend-specific transforms and returns
    /// the normalized IR dump captured at <see cref="IRDumpPoint.AfterBackendTransforms"/>.
    /// </summary>
    private string DumpAfterBackendTransforms(
        IRModule rawModule,
        CompilationProperties properties,
        BackendType backendType,
        IRDumpPoint point)
    {
        var optTransformer = properties.OptimizationLevel.CreateTransformer();
        var optimizedModule = optTransformer.Apply(properties, _typeManager, rawModule);

        var backendInstance = CreateBackend(backendType);

        // Apply backend transforms and dump
        using var sw = new StringWriter();
        try
        {
            backendInstance.GenerateCode(
                properties,
                _typeManager,
                optimizedModule,
                sw,
                IRPrinterFormat.LLVM);
        }
        catch (Exception e) when (
            e is NotSupportedException or KernelCompilationException &&
            sw.GetStringBuilder().Length > 0)
        {
            // The IR is dumped before source generation, which may reject
            // the module for the target (e.g. double on Metal).
        }

        // The GenerateCode with a dumpWriter writes the IR dump to sw.
        // But we want just the IR dump, not the source code.
        // Actually, looking at Backend.cs:155-174, the dumpWriter receives the
        // normalized IR dump. So sw.ToString() is the IR dump.
        return sw.ToString();
    }

    /// <summary>
    /// Serializes <paramref name="module"/> to a normalized LLVM-style IR string,
    /// optionally tagging the output with <paramref name="annotation"/>.
    /// </summary>
    private static string DumpNormalized(
        IRModule module,
        IRDumpPoint point,
        string? annotation = null)
    {
        using var sw = new StringWriter();
        module.Dump(sw, IRDumpMode.Normalized, IRPrinterFormat.LLVM, point, annotation);
        return sw.ToString();
    }

    /// <summary>
    /// Instantiates the <see cref="Backend"/> implementation for the given
    /// <paramref name="type"/> with fixed, test-suitable defaults.
    /// </summary>
    /// <remarks>
    /// <paramref name="cpuSimdWidth"/> is the SIMD width the CPU backend compiles
    /// for (the <c>--simd-width</c> option); the CPU accelerator that runs the
    /// kernels must use the same vector width.
    /// </remarks>
    internal static Backend CreateBackend(
        BackendType type,
        int cpuSimdWidth = 8) => type switch
    {
        BackendType.CPU => new CPUBackend(vectorWidth: cpuSimdWidth),
        BackendType.Cuda => new CudaBackend(
            CudaArchitecture.SM_80, CudaInstructionSet.ISA_80),
        BackendType.Metal => new MetalBackend(
            MetalTargetOS.macOS, MetalGPUFamily.Apple7),
        BackendType.ROCm => new ROCmBackend("gfx1100"),
        // The plain OpenCLBackend base class inherits Backend.CompileSourceAsync
        // which always returns null — only the concrete vendor subclasses
        // (OpenCLIntelBackend / OpenCLAmdBackend) override it to actually
        // dispatch to the compiler manager. Use the Intel variant here so
        // NativeCompilation tests route through ocloc; the OpenCL Docker
        // container ships intel-ocloc and reports OpenCLIntel as available.
        BackendType.OpenCL => new OpenCLIntelBackend(2, 0),
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    /// <summary>
    /// Returns the directory containing the assembly that declares
    /// <paramref name="method"/>, or <see langword="null"/> if unavailable.
    /// Used as the assembly search path for the IL frontend.
    /// </summary>
    private static string? GetAssemblyDir(MethodInfo method) =>
        Path.GetDirectoryName(method.DeclaringType?.Assembly.Location);
}
