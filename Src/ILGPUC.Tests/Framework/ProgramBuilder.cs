// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ProgramBuilder.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime;
using ILGPU.Util;
using ILGPUC.Backends;
using ILGPUC.Compilers;
using ILGPUC.Frontend;
using ILGPUC.Frontend.Intrinsic;
using ILGPUC.IR;
using ILGPUC.IR.ModuleValues.Construction;
using ILGPUC.IR.Transformations;
using ILGPUC.Roslyn.Algorithms;
using ILGPUC.Roslyn.Analysis;
using ILGPUC.Roslyn.Generation;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using RoslynSymbols = Microsoft.CodeAnalysis;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using Xunit.Abstractions;

namespace ILGPUC.Tests.Framework;

/// <summary>
/// Orchestrates the full ILGPUC pipeline from test source to executable:
/// Roslyn parse → launch site analysis → kernel compilation → call site rewriting
/// → final Roslyn emit → ready to run.
/// </summary>
sealed class ProgramBuilder : DisposeBase
{
    private static int s_intrinsicsInitialized;

    /// <summary>
    /// The directory that receives the generated kernel and wrapper sources,
    /// taken from <c>ILGPU_DUMP_SOURCE</c>. Nothing is written when it is unset.
    /// </summary>
    private static readonly string? SourceDumpDirectory =
        Environment.GetEnvironmentVariable("ILGPU_DUMP_SOURCE");

    /// <summary>
    /// The frontend cache shared by all programs of the test process. It holds the
    /// disassembled bodies and PDBs of the ILGPU library methods that every program
    /// uses, which every frontend would load again otherwise. The entries of the
    /// assembly of a program are removed before its load context is unloaded, so
    /// the cache does not keep the context alive (see
    /// <see cref="EvictLoadContext"/>).
    /// </summary>
    private static readonly ILFrontendCache s_frontendCache = new();

    private readonly string _tempDir;
    private readonly BackendType _backend;
    private readonly ITestOutputHelper? _output;
    private readonly ICompilerManager? _compilerManager;

    /// <summary>
    /// Creates a new program builder for the given backend.
    /// </summary>
    /// <param name="backend">The backend to compile the kernels for.</param>
    /// <param name="output">Optional test output for diagnostics.</param>
    /// <param name="compilerManager">
    /// Optional compiler manager for native compilation, used instead of the one
    /// <see cref="CompilerManagerFactory"/> resolves for the backend.
    /// </param>
    public ProgramBuilder(
        BackendType backend,
        ITestOutputHelper? output = null,
        ICompilerManager? compilerManager = null)
    {
        _backend = backend;
        _output = output;
        _compilerManager = compilerManager;
        _tempDir = Path.Combine(
            Path.GetTempPath(), $"ilgpuc_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        CopyDependencies();
        _output?.WriteLine(
            $"ILGPU assembly: {typeof(ILGPU.Index1D).Assembly.Location}");
        EnsureIntrinsicsInitialized();
    }

    /// <summary>
    /// Returns a weak reference to the load context of the stub assembly of the
    /// last program that this builder built, so that tests can check that the
    /// context unloads.
    /// </summary>
    internal WeakReference? LastLoadContext { get; private set; }

    /// <summary>
    /// The SIMD width the CPU backend compiles kernels for. Programs that create
    /// a CPU device with another vector width need a matching value.
    /// </summary>
    public int CpuSimdWidth { get; set; } = 8;

    /// <summary>
    /// Builds an executable from test program source files.
    /// </summary>
    /// <param name="programSourceFiles">
    /// Paths to .cs source files for the test program.
    /// </param>
    /// <param name="kernelMethodFullNames">
    /// Fully qualified kernel method names like "Kernels.IfTrueKernel".
    /// These are used as a fallback when launch site analysis finds no kernels.
    /// With the new stream.Launch() API, kernels are auto-detected.
    /// </param>
    /// <param name="props">Optional compilation properties.</param>
    /// <returns>Path to the executable DLL (run with <c>dotnet</c>).</returns>
    public string BuildExecutable(
        string[] programSourceFiles,
        string[] kernelMethodFullNames,
        CompilationProperties? props = null,
        Microsoft.CodeAnalysis.OptimizationLevel programOptimization =
            Microsoft.CodeAnalysis.OptimizationLevel.Release)
    {
        var properties = props ?? new CompilationProperties();

        // Read source files
        var sources = programSourceFiles
            .Select(File.ReadAllText)
            .ToArray();

        // Resolve UNKNOWN placeholders: test programs with generic kernels
        // use UNKNOWN as a placeholder for the kernel method name. Replace
        // with the actual method name so Roslyn can resolve the symbol and
        // infer generic type arguments from the call-site argument types.
        if (kernelMethodFullNames.Length > 0)
        {
            for (int i = 0; i < sources.Length; i++)
            {
                if (sources[i].Contains("UNKNOWN("))
                    sources[i] = sources[i].Replace(
                        "UNKNOWN", kernelMethodFullNames[0]);
            }
        }

        // For GPU backends, override the device preference so the test
        // program creates the matching accelerator type instead of CPU.
        if (_backend != BackendType.CPU)
        {
            for (int i = 0; i < sources.Length; i++)
                sources[i] = sources[i].Replace(
                    "preferCPU: true", "preferCPU: false");
        }

        // Step 1: Create a CSharpCompilation (no emit yet)
        var compilation = RoslynCompiler.CreateCompilation(
            sources,
            "program",
            optimizationLevel: programOptimization);

        // Step 1b: Compile the calls of ILGPU algorithms at their call sites, as
        // the build command does
        var algorithms = AlgorithmInstantiator.Instantiate(
            compilation,
            "program",
            RoslynCompiler.ParseOptions,
            null,
            CancellationToken.None);
        foreach (var diagnostic in algorithms.Diagnostics)
            _output?.WriteLine(diagnostic.ToString());
        if (algorithms.HasErrors)
        {
            throw new InvalidOperationException(
                "Algorithm instantiation failed:\n" +
                string.Join("\n", algorithms.Diagnostics.Where(d => d.IsError)));
        }
        compilation = algorithms.Compilation;

        // Step 2: Analyze launch sites and extract kernel descriptors
        var analysis = CompilationRewriter.Analyze(
            compilation,
            AnalysisOptions.Default with { Algorithms = algorithms });
        _output?.WriteLine(
            $"Found {analysis.AllKernels.Count} launch site(s), " +
            $"{analysis.UniqueKernels.Count} unique kernel(s)");
        foreach (var diagnostic in analysis.Diagnostics)
            _output?.WriteLine(diagnostic.ToString());
        if (analysis.HasErrors)
        {
            throw new InvalidOperationException(
                "Kernel analysis failed:\n" +
                string.Join("\n", analysis.Diagnostics.Where(d => d.IsError)));
        }

        if (analysis.UniqueKernels.Count == 0)
        {
            // Fallback: no stream.Launch() calls found — use legacy path
            return BuildExecutableLegacy(sources, kernelMethodFullNames, properties);
        }

        // Step 3: Compile each unique kernel via ILGPUC pipeline
        // Emit a stub compilation so we can load the assembly and resolve
        // kernel MethodInfos. Inline lambda kernels are lifted into static
        // local functions exactly as in the production ilgpuc-build path.
        var stubRewriter = new CompilationRewriter();  // uses stubs
        var stubResult = stubRewriter.Rewrite(
            compilation, analysis, liftInlineKernels: true);

        var stubDll = Path.Combine(_tempDir, "stub.dll");
        RoslynCompiler.Emit(stubResult.Compilation, stubDll);

        var alc = new AssemblyLoadContext(
            $"ProgramBuilder_{Guid.NewGuid():N}", isCollectible: true);
        LastLoadContext = new WeakReference(alc);
        try
        {
            alc.Resolving += (ctx, name) =>
            {
                if (name.Name == "ILGPU")
                    return typeof(ILGPU.Index1D).Assembly;
                return null;
            };

            var assembly = alc.LoadFromAssemblyPath(stubDll);
            var typeManager = new TypeInformationManager();
            var compiledSources = new Dictionary<string, string>();
            var skippedKernels = new List<string>();
            var classNamesByAccel =
                new Dictionary<AcceleratorType, List<string>>();

            foreach (var kernel in analysis.UniqueKernels)
            {
                // Inline lambdas and local functions resolve through the
                // production resolver of the ilgpuc-build path
                var method = ResolveKernelMethod(assembly, kernel)
                    ?? MainKernelProvider.ResolveKernelMethod(assembly, kernel);
                if (method is null)
                {
                    _output?.WriteLine(
                        $"Could not resolve kernel '{kernel.KernelName}', using stub");
                    continue;
                }

                // Extract user-facing C# type names from the Roslyn analysis
                var paramTypeNames = kernel.Parameters
                    .Select(p => LauncherStubGenerator.FormatTypeNamePublic(p.Type))
                    .ToArray();

                // Extract user property names for struct params (CPU marshaling).
                // Use LauncherStubGenerator.ExtractFieldAccessors so nested
                // struct fields are flattened to leaf accessors — required for
                // ArrayView2D/3D, whose Extent/Stride substructs the IR
                // decomposes into multiple primitive slots. The production
                // ilgpuc-build path uses the same helper from MainKernelProvider.
                // Coalesce null (non-struct param) to an empty array so the
                // jagged array type matches GenerateWrapper's non-nullable
                // inner-element contract.
                var fieldAccessors = kernel.Parameters
                    .Select(p =>
                        LauncherStubGenerator.ExtractFieldAccessors(p.Type) ?? [])
                    .ToArray();

                CompiledKernelGenerationResult result;
                try
                {
                    result = GenerateWrapper(
                        method, properties, typeManager, kernel.KernelName,
                        paramTypeNames, fieldAccessors,
                        kernel.GetEntryPointLaunch(),
                        kernel.RuntimeName);
                }
                catch (Exception e) when (
                    kernel.IsInstantiation &&
                    ReachableThrowException.IsCausedBy(e))
                {
                    // Like the build command: an instantiation found through a
                    // generic wrapper that throws for its type arguments is left
                    // out, so launching it throws at run time
                    _output?.WriteLine(
                        $"Skipped kernel '{kernel.KernelName}': {e.Message}");
                    skippedKernels.Add(kernel.KernelName);
                    continue;
                }
                compiledSources[kernel.KernelName] = result.SourceCode;
                _output?.WriteLine(
                    $"Compiled kernel: {kernel.KernelName} → {result.ClassName}");

                // Track class names per accelerator type for registrar
                if (!classNamesByAccel.TryGetValue(
                    result.AcceleratorType, out var classList))
                    classNamesByAccel[result.AcceleratorType] = classList = [];
                classList.Add(result.ClassName);
            }

            // Step 4: Rewrite with real compiled kernels
            // Use the ORIGINAL compilation and analysis — syntax node
            // references must match for CallSiteRewriter to find them.
            var provider = new PrecompiledKernelProvider(compiledSources);
            var rewriter = new CompilationRewriter(provider);
            var rewriteResult = rewriter.Rewrite(
                compilation,
                analysis.WithoutKernels(skippedKernels));

            // Step 4b: Generate kernel registrar(s) — [ModuleInitializer]
            // that registers compiled kernels with the ILGPU context so
            // LoadKernels() can find them during accelerator init.
            var finalCompilation = rewriteResult.Compilation;
            foreach (var (accelType, classNames) in classNamesByAccel)
            {
                var registrarSrc = KernelRegistrarGenerator.Generate(
                    accelType, classNames);
                _output?.WriteLine(
                    $"Generated {accelType} registrar for: " +
                    string.Join(", ", classNames));
                var tree = CSharpSyntaxTree.ParseText(registrarSrc);
                finalCompilation = finalCompilation.AddSyntaxTrees(tree);
            }

            // Step 5: Emit final executable
            var exePath = Path.Combine(_tempDir, "program.dll");
            RoslynCompiler.Emit(finalCompilation, exePath);
            _output?.WriteLine($"Compiled executable: {exePath}");

            // Step 6: Generate runtimeconfig.json
            GenerateRuntimeConfig(exePath);

            return exePath;
        }
        finally
        {
            try
            {
                EvictLoadContext(alc);
            }
            finally
            {
                alc.Unload();
            }
        }
    }

    /// <summary>
    /// Legacy path for programs that don't use stream.Launch() API.
    /// </summary>
    private string BuildExecutableLegacy(
        string[] sources,
        string[] kernelMethodFullNames,
        CompilationProperties properties)
    {
        var inputDll = Path.Combine(_tempDir, "input.dll");
        RoslynCompiler.CompileToLibrary(sources, inputDll);

        var alc = new AssemblyLoadContext(
            $"ProgramBuilder_{Guid.NewGuid():N}", isCollectible: true);
        LastLoadContext = new WeakReference(alc);
        try
        {
            alc.Resolving += (ctx, name) =>
            {
                if (name.Name == "ILGPU")
                    return typeof(ILGPU.Index1D).Assembly;
                return null;
            };

            var assembly = alc.LoadFromAssemblyPath(inputDll);
            var methods = ResolveKernelMethods(assembly, kernelMethodFullNames);

            var wrapperSources = new List<string>();
            var classNamesByAccel = new Dictionary<AcceleratorType, List<string>>();
            var typeManager = new TypeInformationManager();

            foreach (var method in methods)
            {
                var result = GenerateWrapper(method, properties, typeManager);
                wrapperSources.Add(result.SourceCode);

                if (!classNamesByAccel.TryGetValue(
                    result.AcceleratorType, out var list))
                    classNamesByAccel[result.AcceleratorType] = list = [];
                list.Add(result.ClassName);
            }

            var registrarSources = new List<string>();
            foreach (var (accelType, classNames) in classNamesByAccel)
            {
                registrarSources.Add(
                    KernelRegistrarGenerator.Generate(accelType, classNames));
            }

            var allSources = sources
                .Concat(wrapperSources)
                .Concat(registrarSources)
                .ToArray();

            var exePath = Path.Combine(_tempDir, "program.dll");
            RoslynCompiler.CompileToExecutable(allSources, exePath);
            GenerateRuntimeConfig(exePath);
            return exePath;
        }
        finally
        {
            try
            {
                EvictLoadContext(alc);
            }
            finally
            {
                alc.Unload();
            }
        }
    }

    /// <summary>
    /// Removes the entries of <see cref="s_frontendCache"/> that refer to an
    /// assembly of <paramref name="alc"/>, directly or through a type argument.
    /// </summary>
    private static void EvictLoadContext(AssemblyLoadContext alc)
    {
        // Enumerating a concurrent dictionary takes no locks, unlike its Keys
        foreach (var (key, _) in s_frontendCache.Disassembly)
        {
            if (IsFromContext(key, alc))
                s_frontendCache.Disassembly.TryRemove(key, out _);
        }
        foreach (var (key, _) in s_frontendCache.ConstantEvaluations)
        {
            if (IsFromContext(key.Method, alc))
                s_frontendCache.ConstantEvaluations.TryRemove(key, out _);
        }
        foreach (var (key, _) in s_frontendCache.Pdb)
        {
            if (IsFromContext(key, alc))
                s_frontendCache.Pdb.TryRemove(key, out _);
        }
        foreach (var (key, _) in s_frontendCache.AssemblyWalkability)
        {
            if (IsFromContext(key, alc))
                s_frontendCache.AssemblyWalkability.TryRemove(key, out _);
        }
    }

    private static bool IsFromContext(MethodBase method, AssemblyLoadContext alc)
    {
        if (method.DeclaringType is { } type && IsFromContext(type, alc))
            return true;
        if (method.IsGenericMethod && !method.IsGenericMethodDefinition)
        {
            foreach (var argument in method.GetGenericArguments())
            {
                if (IsFromContext(argument, alc))
                    return true;
            }
        }
        return false;
    }

    private static bool IsFromContext(Type type, AssemblyLoadContext alc)
    {
        if (IsFromContext(type.Assembly, alc))
            return true;
        if (type.IsFunctionPointer)
        {
            return IsFromContext(type.GetFunctionPointerReturnType(), alc) ||
                type.GetFunctionPointerParameterTypes()
                    .Any(parameter => IsFromContext(parameter, alc));
        }
        if (type.HasElementType)
            return IsFromContext(type.GetElementType()!, alc);
        if (type.IsGenericType && !type.IsGenericTypeDefinition)
        {
            foreach (var argument in type.GetGenericArguments())
            {
                if (IsFromContext(argument, alc))
                    return true;
            }
        }
        return false;
    }

    private static bool IsFromContext(Assembly assembly, AssemblyLoadContext alc) =>
        AssemblyLoadContext.GetLoadContext(assembly) == alc;

    /// <summary>
    /// Resolves a kernel method from a KernelDescriptor through its Roslyn
    /// symbol, which handles generic containing types, constructed type
    /// arguments and overloads the same way as the <c>build</c> command.
    /// </summary>
    private static MethodInfo? ResolveKernelMethod(
        Assembly assembly, KernelDescriptor kernel) =>
        kernel.KernelMethod is { } method
            ? RuntimeSymbolResolver.ResolveMethod(assembly, method)
            : null;

    /// <summary>
    /// Compiles the generated source of a kernel natively and returns the binary, or
    /// throws if the native compiler rejected the source or produced no binary.
    /// </summary>
    private byte[] CompileNative(
        Backend backend,
        CodeGenerationResult compiled,
        ICompilerManager compilerManager,
        CompilationProperties properties,
        string kernelName)
    {
        // GenerateWrapper is synchronous; match the existing sync-over-async
        // pattern used for the compiler manager
        var nativeResult = backend
            .CompileSourceAsync(compiled, compilerManager, properties)
            .GetAwaiter().GetResult();
        var binary = GetNativeBinary(_backend, nativeResult, kernelName);
        _output?.WriteLine($"Native binary: {binary.Length} bytes");
        return binary;
    }

    /// <summary>
    /// Returns the binary of a native compilation of a kernel of a backend that
    /// embeds binaries, and throws if the native compiler rejected the source, or
    /// produced no result or no output, since the kernel would silently embed its
    /// source instead, which the driver compiles again when the program runs.
    /// </summary>
    /// <param name="backendType">The backend that compiled the kernel.</param>
    /// <param name="nativeResult">The result of the native compilation.</param>
    /// <param name="kernelName">The name of the kernel.</param>
    /// <returns>The binary of the kernel.</returns>
    internal static byte[] GetNativeBinary(
        BackendType backendType,
        CompilationResult? nativeResult,
        string kernelName)
    {
        if (nativeResult is { Success: false })
        {
            var messages = new[] { nativeResult.StdErr, nativeResult.StdOut }
                .Where(message => !string.IsNullOrWhiteSpace(message));
            throw new InvalidOperationException(
                $"{backendType} native compilation of kernel " +
                $"'{kernelName}' failed " +
                $"(exit code {nativeResult.ExitCode}):" + Environment.NewLine +
                string.Join(Environment.NewLine, messages));
        }
        if (nativeResult is not { Output: not null })
        {
            throw new InvalidOperationException(
                $"{backendType} native compilation of kernel " +
                $"'{kernelName}' produced no binary.");
        }
        return Convert.FromBase64String(nativeResult.Output);
    }

    private CompiledKernelGenerationResult GenerateWrapper(
        MethodInfo method,
        CompilationProperties properties,
        TypeInformationManager typeManager,
        string? kernelName = null,
        string[]? launchParamTypeNames = null,
        string[][]? launchParamFieldAccessors = null,
        EntryPointLaunch? launch = null,
        string? displayName = null)
    {
        // Frontend: MethodInfo → Module
        var frontend = new ILFrontend(_backend, s_frontendCache, _tempDir);
        frontend.LoadMethods([method]);

        var moduleBuilder = new ModuleBuilder(
            properties,
            new Generation(),
            ILGPUC.IR.Location.Unknown,
            typeManager);
        frontend.GenerateCode(moduleBuilder, [method]);

        var entryPointHandle = moduleBuilder.GetMethod(method).Declaration.Handle;
        var module = moduleBuilder.Seal(entryPointHandle);

        // Optimize (pre-backend-transform module)
        var optTransformer = properties.OptimizationLevel.CreateTransformer();
        var optimizedModule = optTransformer.Apply(properties, typeManager, module);
        FailedMethodVerifier.Verify(optimizedModule, frontend.FailedMethods);

        // Backend codegen (applies backend transforms internally)
        var backend = CompilationHelper.CreateBackend(_backend, CpuSimdWidth);
        var compiled = backend.GenerateCode(
            properties, typeManager, optimizedModule, launch);

        DumpSource($"{kernelName ?? "kernel"}.{_backend}.txt", compiled.SourceCode);

        // Analyze the parameters of the CompiledKernel wrapper, which reports
        // parameters the launcher cannot marshal, before native compilation
        using var kernelGen = new CompiledKernelGenerator(
            backend.CreateCompiledKernelEmitter(),
            backend.CreateLauncherEmitter(),
            optimizedModule,  // pre-backend-transform (has ViewType)
            compiled,         // post-backend-transform code
            Guid.NewGuid(),
            kernelName: kernelName,
            launchParamTypeNames: launchParamTypeNames,
            launchParamFieldAccessors: launchParamFieldAccessors,
            launch: launch,
            displayName: displayName,
            embedSource: properties.EmbedKernelSource);

        // Native compilation: produce binary if possible (Metal→metallib,
        // CUDA→cubin, etc.). Like the build command, a kernel the native
        // compiler rejects fails the build instead of embedding its source,
        // which the driver would compile again when the program runs.
        byte[]? compiledBinary = null;
        byte[]? singleWarpBinary = null;
        byte[]? fallbackBinary = null;
        if (backend.CreateCompiledKernelEmitter().EmbedMode == KernelEmbedMode.Binary)
        {
            // GenerateWrapper is synchronous; match the existing
            // sync-over-async pattern used for CompileSourceAsync
            // below. The probe runs at most once per backend per
            // process so the blocking cost is bounded.
            var target = Availability.MapToTarget(_backend)
                ?? throw new InvalidOperationException(
                    $"Backend '{_backend}' has no native compilation target.");
            var compilerManager = _compilerManager ?? CompilerManagerFactory
                .ResolveAsync(target)
                .GetAwaiter().GetResult();
            compiledBinary = CompileNative(
                backend,
                compiled,
                compilerManager,
                properties,
                kernelName ?? method.Name);

            // The single-warp variant of the kernel is compiled as well
            if (compiled.SingleWarpVariant is { } variant)
            {
                singleWarpBinary = CompileNative(
                    backend,
                    variant.Code,
                    compilerManager,
                    properties,
                    $"{kernelName ?? method.Name} (single warp)");
            }

            // The fallback variant of the kernel is compiled as well
            if (compiled.FallbackVariant is { } fallback)
            {
                fallbackBinary = CompileNative(
                    backend,
                    fallback.Code,
                    compilerManager,
                    properties,
                    $"{kernelName ?? method.Name} (fallback)");
            }
        }

        // Generate CompiledKernel wrapper
        var genResult = kernelGen.Generate(
            compiledBinary,
            singleWarpBinary,
            fallbackBinary);

        DumpSource($"{genResult.ClassName}.cs", genResult.SourceCode);

        return genResult;
    }

    /// <summary>
    /// Writes <paramref name="source"/> to <paramref name="fileName"/> in the
    /// directory given by <c>ILGPU_DUMP_SOURCE</c>, if it is set.
    /// </summary>
    private static void DumpSource(string fileName, string source)
    {
        if (string.IsNullOrEmpty(SourceDumpDirectory))
            return;
        Directory.CreateDirectory(SourceDumpDirectory);
        File.WriteAllText(Path.Combine(SourceDumpDirectory, fileName), source);
    }

    private static MethodInfo[] ResolveKernelMethods(
        Assembly assembly, string[] fullNames)
    {
        return fullNames.Select(name =>
        {
            var lastDot = name.LastIndexOf('.');
            if (lastDot < 0)
                throw new ArgumentException(
                    $"Invalid kernel name '{name}'. Expected 'TypeName.MethodName'.");

            var typeName = name[..lastDot];
            var methodName = name[(lastDot + 1)..];

            var type = assembly.GetTypes()
                .FirstOrDefault(t => t.Name == typeName || t.FullName == typeName)
                ?? throw new ArgumentException(
                    $"Type '{typeName}' not found in assembly '{assembly.Location}'");

            return type.GetMethod(
                methodName,
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new ArgumentException(
                    $"Method '{methodName}' not found on type '{typeName}'");
        }).ToArray();
    }

    private static void GenerateRuntimeConfig(string exePath)
    {
        var major = Environment.Version.Major;
        var configPath = Path.ChangeExtension(exePath, ".runtimeconfig.json");
        File.WriteAllText(configPath, $$"""
            {
              "runtimeOptions": {
                "tfm": "net{{major}}.0",
                "framework": {
                  "name": "Microsoft.NETCore.App",
                  "version": "{{major}}.0.0"
                },
                "rollForward": "Major"
              }
            }
            """);
    }

    /// <summary>
    /// Copy ILGPU.dll (and potentially other dependencies) to the temp dir
    /// so Mono.Cecil (ILFrontend) can resolve assembly references.
    /// </summary>
    private void CopyDependencies()
    {
        var ilgpuPath = typeof(ILGPU.Index1D).Assembly.Location;
        if (!string.IsNullOrEmpty(ilgpuPath))
        {
            File.Copy(
                ilgpuPath,
                Path.Combine(_tempDir, "ILGPU.dll"),
                overwrite: true);

            // Copy ILGPU's dependencies (e.g., System.Numerics.Tensors)
            // so the subprocess can resolve them at runtime
            var ilgpuDir = Path.GetDirectoryName(ilgpuPath);
            if (ilgpuDir != null)
            {
                foreach (var dep in new[]
                {
                    "System.Numerics.Tensors.dll",
                })
                {
                    var depPath = Path.Combine(ilgpuDir, dep);
                    if (File.Exists(depPath))
                        File.Copy(
                            depPath,
                            Path.Combine(_tempDir, dep),
                            overwrite: true);
                }
            }
        }
    }

    private static void EnsureIntrinsicsInitialized()
    {
        if (Interlocked.CompareExchange(ref s_intrinsicsInitialized, 1, 0) == 0)
            Intrinsics.Init();
    }

    protected override void Dispose(bool disposing)
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch { /* best effort cleanup */ }

        base.Dispose(disposing);
    }
}
