// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Program.BuildCommand.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Compilers;
using ILGPUC.IR;
using ILGPUC.Roslyn.Generation;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using System;
using System.Collections.Generic;
using System.CommandLine;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security;
using System.Threading;
using System.Threading.Tasks;

namespace ILGPUC;

sealed partial class Program
{
    /// <summary>
    /// Represents the build command that compiles C# source files through the
    /// full Roslyn -> ILGPUC pipeline.
    /// </summary>
    sealed class BuildCommand
    {
        /// <summary>C# source files to compile.</summary>
        readonly Option<string[]> _compileItemsOption = new("--compile-items")
        {
            Description = "C# source files to compile",
            AllowMultipleArgumentsPerToken = true,
        };

        /// <summary>Assembly references to include in the Roslyn compilation.</summary>
        readonly Option<string[]> _referencesOption = new("--references")
        {
            Description = "Assembly references",
            AllowMultipleArgumentsPerToken = true,
        };

        /// <summary>Output directory for rewritten and generated files.</summary>
        readonly Option<string> _outputDirOption = new("--output-dir")
        {
            Description = "Output directory for rewritten and generated files",
        };

        /// <summary>Project root directory for relative path computation.</summary>
        readonly Option<string?> _projectDirOption = new("--project-dir")
        {
            Description = "Project root for relative path computation",
        };

        /// <summary>Target backend type(s) (Cuda, ROCm, OpenCL, Metal, or CPU).</summary>
        readonly Option<BackendType[]> _backendTypeOption = new("-b", "--backend")
        {
            Description = "Backend type(s) to compile for (may be repeated)",
            DefaultValueFactory = static _ => new[] { BackendType.CPU },
            AllowMultipleArgumentsPerToken = true,
        };

        /// <summary>
        /// When <see langword="true"/>, invokes platform compilers to embed binary
        /// artifacts instead of emitting source.
        /// </summary>
        readonly Option<bool> _compileOption = new("--compile")
        {
            Description =
                "Compile generated source code using platform compilers " +
                "and embed binary instead of source",
            DefaultValueFactory = static _ => false,
        };

        /// <summary>
        /// Zero or more base URLs of remote <c>ILGPUC.CompilerService</c>
        /// instances. Each URL is probed for capabilities; the first URL to
        /// advertise a target wins for that target. May be combined with the
        /// <c>ILGPU_*_SERVICE_URL</c> environment variables — explicit URLs
        /// take precedence.
        /// </summary>
        readonly Option<string[]> _compilerServiceOption = new("--compiler-service")
        {
            Description =
                "Base URL of a remote ILGPUC.CompilerService instance "
                + "(repeatable; first to advertise a backend wins)",
            AllowMultipleArgumentsPerToken = true,
            DefaultValueFactory = static _ => [],
        };

        /// <summary>
        /// When <see langword="true"/>, compiles all unique kernels concurrently
        /// using <see cref="Task.WhenAll(System.Collections.Generic.IEnumerable{Task})"/>
        /// instead of sequentially.
        /// </summary>
        readonly Option<bool> _parallelOption = new("-p", "--parallel")
        {
            Description =
                "Compile all unique kernels concurrently " +
                "(faster for multi-kernel or multi-backend builds)",
            DefaultValueFactory = static _ => false,
        };

        /// <summary>
        /// Pipeline stages at which to write normalized IR dump files to disk.
        /// </summary>
        readonly Option<IRDumpPoint[]> _dumpIRAtOption = new("--dump-ir-at")
        {
            Description =
                "Pipeline stages at which to emit normalized IR dumps. " +
                "Values: AfterFrontend, AfterGlobalOpt, AfterBackendTransforms, All. " +
                "May be space-separated or repeated.",
            AllowMultipleArgumentsPerToken = true,
            DefaultValueFactory = static _ => [],
        };

        /// <summary>
        /// Directory for IR dump files.
        /// Defaults to <c>--output-dir</c> when <c>--dump-ir-at</c> is set.
        /// </summary>
        readonly Option<string?> _dumpIRDirOption = new("--dump-ir-dir")
        {
            Description =
                "Directory to write normalized IR dump files. " +
                "Subdirs frontend/, global/, backend/<BackendType>/ are created " +
                "automatically. Defaults to --output-dir when --dump-ir-at is set.",
        };

        /// <summary>
        /// When <see langword="true"/>, prints normalized IR at every pipeline stage
        /// and the generated GPU source to stdout.
        /// Independent of <c>--dump-ir-at</c> / <c>--dump-ir-dir</c>.
        /// </summary>
        readonly Option<bool> _printIROption = new("--print-ir")
        {
            Description =
                "Print normalized IR at every pipeline stage and the generated GPU "
                + "source to stdout (useful for interactive debugging; independent of "
                + "--dump-ir-at)",
            DefaultValueFactory = static _ => false,
        };

        /// <summary>
        /// IR printer format used for all dump output (file and console).
        /// </summary>
        readonly Option<IRPrinterFormat> _irFormatOption = new("--ir-format")
        {
            Description =
                "IR printer format for dump files and console output. " +
                "ILGPU: ILGPU-native format with block-prefixed names and ILGPU " +
                "opcodes (default). LLVM: LLVM-style format with sequential %%N names " +
                "and standard LLVM mnemonics.",
            DefaultValueFactory = static _ => IRPrinterFormat.ILGPU,
        };

        /// <summary>
        /// Shared compilation-properties options registered on this command.
        /// </summary>
        readonly CompilationPropertiesOptions _compilationPropertiesOptions;

        /// <summary>
        /// Maps each <see cref="BackendType"/> to its backend-specific options object.
        /// </summary>
        readonly Dictionary<BackendType, BackendOptions> _backendOptions = new(2);

        /// <summary>
        /// Registers build command options and handlers with the given root command.
        /// </summary>
        /// <param name="rootCommand">
        /// The root command to attach the build sub-command to.
        /// </param>
        public BuildCommand(RootCommand rootCommand)
        {
            var command = new Command(
                "build",
                description:
                    "Compiles C# source files: finds kernel launch sites, " +
                    "compiles kernels via ILGPUC, and writes rewritten sources + " +
                    "compiled kernel classes to disk")
            {
                _compileItemsOption,
                _referencesOption,
                _outputDirOption,
                _projectDirOption,
                _backendTypeOption,
                _compileOption,
                _compilerServiceOption,
                _parallelOption,
                _dumpIRAtOption,
                _dumpIRDirOption,
                _printIROption,
                _irFormatOption,
            };

            _compilationPropertiesOptions = new(command);
            _backendOptions.Add(BackendType.Cuda, new CudaOptions(command));
            _backendOptions.Add(BackendType.ROCm, new ROCmOptions(command));
            _backendOptions.Add(BackendType.OpenCL, new OpenCLOptions(command));
            _backendOptions.Add(BackendType.Metal, new MetalOptions(command));
            _backendOptions.Add(BackendType.CPU, new CPUOptions(command));

            command.SetAction(Execute);

            rootCommand.Add(command);
        }

        /// <summary>
        /// Parses source files, analyzes kernel launch sites, compiles kernels via
        /// ILGPUC, and writes rewritten sources and registrar files to disk.
        /// </summary>
        /// <param name="parseResult">The command-line parse result.</param>
        /// <param name="ct">Cancellation token.</param>
        async Task<int> Execute(ParseResult parseResult, CancellationToken ct)
        {
            var compileItems = parseResult.GetValue(_compileItemsOption) ?? [];
            var references = parseResult.GetValue(_referencesOption) ?? [];
            var outputDir = parseResult.GetRequiredValue(_outputDirOption);
            var projectDir = parseResult.GetValue(_projectDirOption);

            if (compileItems.Length == 0)
            {
                await Console.Error.WriteLineAsync(
                    "Error: --compile-items requires at least one source file.");
                return 1;
            }

            // Parse source files
            var syntaxTrees = new List<SyntaxTree>();
            foreach (var source in compileItems)
            {
                if (!File.Exists(source))
                {
                    await Console.Error.WriteLineAsync(
                        $"Warning: Source file not found: {source}");
                    continue;
                }

                var text = SourceText.From(
                    await File.ReadAllTextAsync(source, cancellationToken: ct),
                    System.Text.Encoding.UTF8);
                var tree = CSharpSyntaxTree.ParseText(
                    text,
                    CSharpParseOptions.Default
                        .WithLanguageVersion(LanguageVersion.Latest),
                    path: Path.GetFullPath(source),
                    cancellationToken: ct);
                syntaxTrees.Add(tree);
            }

            if (syntaxTrees.Count == 0)
            {
                // Exiting 0 here would let MSBuild report success while no manifest is
                // written, leaving ILGPUSwapSources gated off and csc compiling the
                // ORIGINAL sources — a green build that silently skipped the rewrite.
                await Console.Error.WriteLineAsync(
                    "Error: No valid source files found.");
                return 1;
            }

            // Collect references
            var refs = new List<MetadataReference>();

            // Each readable managed reference contributes its identity. Ambiguity is
            // judged on this list, so nothing process-wide is written.
            var suppliedIdentities = new List<(string Identity, string FullPath)>();
            var seenPaths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var refPath in references)
            {
                // Normalize away '..' segments before recording. Two spellings of one
                // file ('lib/../lib/Lib.dll' and 'lib/Lib.dll') are the same file, and
                // refusing them would blame the caller for a duplicate they never wrote.
                // Symlinks and case are deliberately NOT resolved:
                // telling those apart needs the file system, and guessing wrong would
                // silently drop a reference, so they stay refused.
                var normalizedPath = Path.GetFullPath(refPath)
                                         .TrimEnd(Path.DirectorySeparatorChar);

                // The same normalized path twice is one reference. Skipping the repeat
                // before anything is read keeps Roslyn and the set on one list, and a
                // repeated native shim does not warn twice.
                if (!seenPaths.Add(normalizedPath))
                    continue;

                // A reference the command line asked for is a commitment. Dropping one
                // silently would let the build proceed against a different reference
                // set than the caller named, which surfaces much later as unrelated
                // compile errors or, worse, as a successful build with the wrong ABI.
                if (!File.Exists(refPath))
                {
                    await Console.Error.WriteLineAsync(
                        $"Error: Referenced assembly file not found: '{refPath}'");
                    return 1;
                }

                string? identity;
                try
                {
                    // GetAssemblyName reads the identity OUT OF THE FILE. Building an
                    // AssemblyName from the path would key the set by path instead.
                    identity = AssemblyName.GetAssemblyName(refPath).Name;
                }
                catch (BadImageFormatException)
                {
                    // The MSBuild integration hands over the WHOLE %(ReferencePath)
                    // closure unfiltered, so native interop shims ride along, and
                    // refusing them would break projects that built fine before. Only a
                    // file whose header positively identifies a native format is skipped.
                    // Any other file that fails to parse was meant to be managed.
                    // Dropping it would let the build succeed against a reference set
                    // the caller did not name, and a truncated or corrupt copy looks
                    // the same.
                    if (!NativeBinary.IsPositivelyNative(refPath))
                    {
                        await Console.Error.WriteLineAsync(
                            $"Error: Referenced file is neither a managed assembly nor " +
                            $"a recognized native binary: '{refPath}'");
                        return 1;
                    }

                    await Console.Error.WriteLineAsync(
                        $"Warning: Skipping native reference '{refPath}'.");
                    continue;
                }
                catch (Exception ex) when (ex is FileLoadException
                                               or IOException
                                               or UnauthorizedAccessException
                                               or SecurityException)
                {
                    // Present but unreadable: a permission denial or a truncated copy.
                    // Unlike a foreign-format file this one WAS meant to be managed, so
                    // proceeding would silently shrink the reference set.
                    await Console.Error.WriteLineAsync(
                        $"Error: Referenced assembly file could not be read: " +
                        $"'{refPath}' ({ex.Message})");
                    return 1;
                }

                if (string.IsNullOrEmpty(identity))
                {
                    await Console.Error.WriteLineAsync(
                        $"Warning: Skipping reference with no assembly name: " +
                        $"'{refPath}'");
                    continue;
                }

                refs.Add(MetadataReference.CreateFromFile(refPath));
                suppliedIdentities.Add((identity, normalizedPath));
            }

            // Every reference the caller named was skipped, so none can bind. Falling
            // through to the platform fallback below would compile against the tool's own
            // ILGPU and System.* instead of what was named.
            if (references.Length > 0 && refs.Count == 0)
            {
                await Console.Error.WriteLineAsync(
                    "Error: none of the named references is a managed assembly.");
                return 1;
            }

            // Two different files that supply one identity leave the runtime with no
            // deterministic answer. Refuse the build here, before any compilation runs.
            var suppliedSet = SuppliedReferenceSet.TryCreate(
                suppliedIdentities,
                out var ambiguity);
            if (suppliedSet is null)
            {
                await Console.Error.WriteLineAsync($"Error: {ambiguity}");
                return 1;
            }

            // Scope LOOKUPS to this invocation; the scope ends with Execute. Loaded
            // assemblies still land in the process-wide default context, so a second
            // build in one process would see the first build's assemblies. The CLI
            // performs one build per process, and the MSBuild integration runs one
            // `ilgpuc build` per project.
            //
            // A build handed no references clears the active set rather than leaving an
            // outer one visible, so an ACTIVE set always means this build was handed
            // references. A future reader can therefore test `Current is not null`.
            using var suppliedScope = SuppliedReferenceSet.Activate(
                suppliedIdentities.Count == 0 ? null : suppliedSet);

            // Teach this process to resolve the references it was handed.
            //
            // Binding and reflection are separate acts. Roslyn binds the source against
            // the paths above, but the frontend reflects over the compiled symbols, and
            // the runtime's default probing knows nothing of a path handed on a command
            // line. Seeding the resolver puts the two views on the same footing.
            //
            // Attached once per process. The handler answers only from the set active on
            // the requesting flow, so a request raised on a thread that does not carry
            // that flow gets no answer from the build's references.
            lock (ReferenceSync)
            {
                if (!ReferenceResolverAttached)
                {
                    ReferenceResolverAttached = true;
                    AppDomain.CurrentDomain.AssemblyResolve += ResolveSuppliedReference;
                }
            }

            // If no explicit references, use trusted platform assemblies
            if (refs.Count == 0)
            {
                var trustedAssemblies =
                    AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
                if (trustedAssemblies != null)
                {
                    refs.AddRange(
                        trustedAssemblies
                            .Split(Path.PathSeparator)
                            .Where(p => File.Exists(p) && IsTrustedPlatformAssembly(p))
                            .Select(p => MetadataReference.CreateFromFile(p)));
                }
            }

            var compilation =
                CSharpCompilation.Create(
                    "ILGPUKernelCompilation",
                    syntaxTrees: syntaxTrees,
                    references: refs,
                    options: new CSharpCompilationOptions(
                        OutputKind.DynamicallyLinkedLibrary,
                        allowUnsafe: true));

            // Resolve compilation properties and backends
            var properties =
                _compilationPropertiesOptions.GetProperties(parseResult);
            var backendTypes = parseResult.GetRequiredValue(_backendTypeOption);
            var backends = backendTypes
                .SelectMany(bt => _backendOptions[bt]
                    .CreateBackends(properties, parseResult))
                .ToArray();

            // Create compiler manager if --compile is set. Walks the full
            // resolution chain (explicit --compiler-service URIs → per-target
            // env vars → global env var → Docker default ports → local
            // toolchain). The local toolchain is included as a last-resort
            // fallback so single-machine builds keep working.
            ICompilerManager? compilerManager = null;
            if (parseResult.GetValue(_compileOption))
            {
                var rawUrls = parseResult.GetValue(_compilerServiceOption)
                    ?? [];
                var serviceUrls = rawUrls
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Select(s => new Uri(s))
                    .ToArray();
                compilerManager = await CompilerManagerFactory.CreateAsync(
                    serviceUrls,
                    allowLocal: true,
                    ct);
            }

            // Analyze the compilation
            var compiler = new KernelCompiler(properties);
            var analysis = CompilationRewriter.Analyze(compilation);

            if (analysis.AllKernels.Count == 0)
            {
                // No launch sites — write empty manifest
                Directory.CreateDirectory(outputDir);
                await File.WriteAllTextAsync(
                    Path.Combine(outputDir, "manifest.txt"), "",
                    cancellationToken: ct);
                await Console.Out.WriteLineAsync(
                    "ILGPU build: No kernel launch sites found.");

                // Ensure the build fails if any supplied assembly was refused due to
                // version mismatch or unreadability, regardless of where the load throw
                // lands in the compilation pipeline.
                if (SuppliedReferenceSet.Current?.HasRefusal == true)
                {
                    await Console.Error.WriteLineAsync(
                        "Error: One or more supplied references were refused.");
                    return 1;
                }

                return 0;
            }

            Console.WriteLine(
                $"ILGPU build: Found {analysis.UniqueKernels.Count} " +
                $"unique kernel(s), compiling for {backends.Length} backend(s)...");

            // Resolve IR dump settings
            IRDumpPoint dumpPoints = IRDumpPoint.None;
            foreach (var p in parseResult.GetValue(_dumpIRAtOption) ?? [])
                dumpPoints |= p;
            var dumpDir = parseResult.GetValue(_dumpIRDirOption);
            if (dumpPoints != IRDumpPoint.None && dumpDir is null)
                dumpDir = outputDir;
            var printIR = parseResult.GetValue(_printIROption);
            var irFormat = parseResult.GetValue(_irFormatOption);
            var dump = new IRDumpSettings(dumpPoints, dumpDir, printIR, irFormat);

            // Two-phase compile: stubs -> temp assembly -> resolve -> real kernels
            var parallel = parseResult.GetValue(_parallelOption);
            var provider =
                await MainKernelProvider
                    .CreateAsync(
                        compilation,
                        analysis,
                        backends,
                        compiler,
                        compilerManager,
                        parallel,
                        dump,
                        ct)
                    .ConfigureAwait(false);

            // Rewrite to disk with real compiled kernel sources
            var realRewriter = new CompilationRewriter(provider);
            int rewrittenCount =
                realRewriter.RewriteToDisk(compilation, outputDir, projectDir);

            // Also write ILGPUC registrar files into generated/
            var generatedDir = Path.Combine(outputDir, "generated");
            Directory.CreateDirectory(generatedDir);

            // Compile all methods to get registrar info
            var methods = new List<MethodInfo>();
            foreach (var kernel in analysis.UniqueKernels)
            {
                if (kernel.KernelMethod is not null)
                {
                    // We need to resolve from the temp assembly again — but
                    // the provider already compiled them. For registrars, we
                    // can generate from the batch results.
                }
            }

            // Generate registrars from the compiled kernel class names.
            // Skip dispatch stubs — they are pure static classes, not
            // CompiledKernel subclasses.
            var dispatchNames = new HashSet<string>(
                analysis.DispatchKernels.Select(d => d.KernelName));
            var kernelsByAccelType =
                new Dictionary<AcceleratorType, List<string>>();
            foreach (var kernel in analysis.UniqueKernels)
            {
                if (dispatchNames.Contains(kernel.KernelName))
                    continue;

                foreach (var backend in backends)
                {
                    if (!kernelsByAccelType.TryGetValue(
                        backend.AcceleratorType, out var names))
                    {
                        kernelsByAccelType[backend.AcceleratorType] =
                            names = [];
                    }
                    names.Add($"{kernel.KernelName}_CompiledKernel");
                }
            }

            foreach (var (accelType, classNames) in kernelsByAccelType)
            {
                var registrarSource =
                    Backends.KernelRegistrarGenerator.Generate(
                        accelType, classNames);
                await File.WriteAllTextAsync(
                    Path.Combine(
                        generatedDir,
                        $"{accelType}KernelRegistrar.cs"),
                    registrarSource,
                    cancellationToken: ct);
            }

            Console.WriteLine(
                $"ILGPU build: {rewrittenCount} file(s) rewritten, " +
                $"output -> {outputDir}");

            // Ensure the build fails if any supplied assembly was refused due to
            // version mismatch or unreadability, regardless of where the load throw
            // lands in the compilation pipeline.
            if (SuppliedReferenceSet.Current?.HasRefusal == true)
            {
                await Console.Error.WriteLineAsync(
                    "Error: One or more supplied references were refused.");
                return 1;
            }

            return 0;
        }

        /// <summary>
        /// Guards the one-time resolver hookup.
        /// </summary>
        private static readonly object ReferenceSync = new();

        /// <summary>
        /// Tracks whether <see cref="ResolveSuppliedReference"/> is already subscribed.
        /// </summary>
        private static bool ReferenceResolverAttached;

        /// <summary>
        /// Answers an <see cref="AppDomain.AssemblyResolve"/> request out of the
        /// references that the build invocation active on the requesting flow was handed.
        /// </summary>
        /// <param name="sender">Unused.</param>
        /// <param name="args">
        /// The resolution request the runtime could not satisfy.
        /// </param>
        /// <returns>
        /// The assembly the build supplied, or <see langword="null"/> to let the runtime
        /// carry on with its own probing.
        /// </returns>
        private static Assembly? ResolveSuppliedReference(
            object? sender, ResolveEventArgs args)
        {
            // With no set active on this flow, nothing here was handed to a build.
            var set = SuppliedReferenceSet.Current;
            if (set is null)
                return null;

            var path = set.Find(args.Name, out var refusal);
            if (refusal is not null)
            {
                // An older supplied file would bind silently under the runtime's rules.
                // Refusing it names both versions, and the load then fails.
                AnnounceDiagnostic($"Error: {refusal}");
                return null;
            }

            if (path is null)
                return null;

            // LoadFrom, never Load: Load takes a display name, so handing it a path
            // fails and re-raises this very event, recursing until the stack gives out.
            try
            {
                return Assembly.LoadFrom(path);
            }
#pragma warning disable CA1031 // A resolve handler must absorb every load failure
            catch (Exception ex)
            {
                // Deliberately general. LoadFrom can fail for reasons no narrower filter
                // anticipates — an expired strong-name signature raises
                // CryptographicException, a locked file raises IOException, a truncated
                // copy raises BadImageFormatException. Whatever the cause, throwing out
                // of a resolve handler blames whoever tripped the probe for a file this
                // build merely offered, so the load degrades to ordinary probing.
                AnnounceDiagnostic(
                    $"Warning: Could not load supplied reference '{path}': {ex.Message}");
                return null;
            }
#pragma warning restore CA1031
        }

        /// <summary>
        /// Writes a diagnostic from the reference resolver, tolerating a console that
        /// cannot accept the write.
        /// </summary>
        /// <remarks>
        /// Called from inside an <see cref="AppDomain.AssemblyResolve"/> handler. A
        /// stderr whose reader went away — routine under MSBuild node reuse — raises
        /// from the write, and an exception escaping the handler would surface as a
        /// bogus load failure for an unrelated type. Losing the diagnostic is preferable
        /// to that.
        /// </remarks>
        /// <param name="message">The complete line to write.</param>
        private static void AnnounceDiagnostic(string message)
        {
            try
            {
                Console.Error.WriteLine(message);
            }
#pragma warning disable CA1031 // Best-effort diagnostics must not propagate
            catch (Exception)
            {
                // Diagnostics are best-effort; the load still degrades to probing.
            }
#pragma warning restore CA1031
        }

        /// <summary>
        /// Returns <see langword="true"/> if <paramref name="path"/> names a trusted
        /// platform assembly that should be included as a Roslyn metadata reference.
        /// </summary>
        /// <remarks>
        /// The ILGPU family stays in this list because the fallback seeds the whole
        /// reference set from it when the command line named no references, and the
        /// compiler needs ILGPU to analyse launch sites. Removing it made every
        /// zero-reference build report no kernel launch sites, so the list stays.
        /// The fallback is a convenience for exploratory runs, not a way to pin an
        /// ILGPU build. A caller who cares which ILGPU is compiled against must pass
        /// it with <c>--references</c>, which is checked for ambiguity. Whether that
        /// supplied ILGPU then replaces the process copy at runtime is not verified.
        /// </remarks>
        /// <param name="path">Absolute path to the assembly file.</param>
        private static bool IsTrustedPlatformAssembly(string path)
        {
            var fileName = Path.GetFileName(path);
            return fileName.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
                || fileName.StartsWith("ILGPU", StringComparison.OrdinalIgnoreCase)
                || fileName is "mscorlib.dll" or "netstandard.dll";
        }
    }
}
