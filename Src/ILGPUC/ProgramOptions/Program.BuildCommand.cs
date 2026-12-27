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
            // The set this invocation was handed, once it has one. The activation
            // scope lives inside the build body and restores the ambient set when
            // the body ends, so the gate reads this reference instead of
            // SuppliedReferenceSet.Current. The instance keeps its refusal tally
            // after the scope is gone.
            SuppliedReferenceSet? suppliedRefs = null;

            return await ExecuteGatedAsync(
                BuildAsync, () => suppliedRefs, Console.Error);

            async Task<int> BuildAsync()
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
                    // Expand and validate the path BEFORE asking the file system
                    // about it. File.Exists SWALLOWS path exceptions and answers
                    // false, so validating afterwards would divert an unusable path
                    // into the benign "not found" warning below and leave the
                    // diagnostic underneath unreachable. Ordering mirrors the
                    // reference loop further down.
                    //
                    // The SAME rejection as a reference path: an unusable source path
                    // must fail the build with a clean diagnostic, not escape as an
                    // unhandled exception carrying a stack trace.
                    string sourceFull;
                    try
                    {
                        sourceFull = NormalizeReferencePath(source);
                    }
                    catch (Exception ex) when (ex is ArgumentException
                                                or NotSupportedException
                                                or IOException)
                    {
                        await Console.Error.WriteLineAsync(
                            $"Error: Source file path is not valid: " +
                            $"'{source}' ({ex.Message})");
                        return 1;
                    }

                    // Probe, read and label the tree with the SAME normalized path:
                    // normalizing trims a trailing separator, so the raw spelling
                    // can name no readable file while sourceFull does. An unusable
                    // path has already exited above with a clean diagnostic.
                    if (!File.Exists(sourceFull))
                    {
                        await Console.Error.WriteLineAsync(
                            $"Warning: Source file not found: {source}");
                        continue;
                    }

                    var text = SourceText.From(
                        await File.ReadAllTextAsync(sourceFull, cancellationToken: ct),
                        System.Text.Encoding.UTF8);

                    var tree = CSharpSyntaxTree.ParseText(
                        text,
                        CSharpParseOptions.Default
                            .WithLanguageVersion(LanguageVersion.Latest),
                        path: sourceFull,
                        cancellationToken: ct);
                    syntaxTrees.Add(tree);
                }

                if (syntaxTrees.Count == 0)
                {
                    // Exiting 0 here would let MSBuild report success while no
                    // manifest is written, leaving ILGPUSwapSources gated off and
                    // csc compiling the ORIGINAL sources — a green build that
                    // silently skipped the rewrite.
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
                    //  file ('lib/../lib/Lib.dll' and 'lib/Lib.dll') are the same file,
                    // and
                    //  refusing them would blame the caller for a duplicate they never
                    // wrote.
                    // Symlinks and case are deliberately NOT resolved:
                    // telling those apart needs the file system, and guessing wrong would
                    // silently drop a reference, so they stay refused.
                    string normalizedPath;
                    try
                    {
                        normalizedPath = NormalizeReferencePath(refPath);
                    }
                    catch (Exception ex) when (ex is ArgumentException
                                               or NotSupportedException
                                               or IOException)
                    {
                        // An unusable path (an embedded NUL, an unsupported scheme, a
                        // path over the maximum length) makes GetFullPath throw.
                        // Reporting it plainly beats crashing the build with a stack
                        // trace.
                        await Console.Error.WriteLineAsync(
                            $"Error: Referenced assembly path is not valid: " +
                            $"'{refPath}' ({ex.Message})");
                        return 1;
                    }

                    //  The same normalized path twice is one reference. Skipping the
                    // repeat
                    // before anything is read keeps Roslyn and the set on one list, and a
                    // repeated native shim does not warn twice.
                    if (!seenPaths.Add(normalizedPath))
                        continue;

                    // PROBE AND READ THROUGH THE NORMALIZED PATH, EXACTLY AS
                    // THE SOURCE LOOP ABOVE DOES. Normalizing strips a trailing
                    // separator, so a '--references lib.dll/' spelling names no
                    // readable file while normalizedPath does. Diagnostics keep
                    // echoing the caller's OWN spelling (refPath) so the message
                    // quotes what was typed. An unusable path already exited.
                    //
                    // A reference the command line asked for is a commitment.
                    // Dropping one silently would let the build proceed against a
                    // different reference set than the caller named, which
                    // surfaces much later as unrelated compile errors or, worse,
                    // as a successful build with the wrong ABI.
                    if (!File.Exists(normalizedPath))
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
                        identity = AssemblyName.GetAssemblyName(
                            normalizedPath).Name;
                    }
                    catch (BadImageFormatException)
                    {
                        // The MSBuild integration hands over the WHOLE %(ReferencePath)
                        // closure unfiltered, so native interop shims ride along, and
                        //  refusing them would break projects that built fine before.
                        // Only a
                        //  file whose header positively identifies a native format is
                        // skipped.
                        // Any other file that fails to parse was meant to be managed.
                        // Dropping it would let the build succeed against a reference set
                        // the caller did not name, and a truncated or corrupt copy looks
                        // the same.
                        if (!NativeBinary.IsPositivelyNative(normalizedPath))
                        {
                            await Console.Error.WriteLineAsync(
                                $"Error: Referenced file is neither a managed " +
                                $"assembly nor a recognized native binary: " +
                                $"'{refPath}'");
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
                        //  Present but unreadable: a permission denial or a truncated
                        // copy.
                        //  Unlike a foreign-format file this one WAS meant to be managed,
                        // so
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

                    refs.Add(MetadataReference.CreateFromFile(normalizedPath));
                    suppliedIdentities.Add((identity, normalizedPath));
                }

                // Every reference the caller named was skipped, so none can bind. Falling
                //  through to the platform fallback below would compile against the
                // tool's own
                // ILGPU and System.* instead of what was named.
                if (references.Length > 0 && refs.Count == 0)
                {
                    await Console.Error.WriteLineAsync(
                        "Error: none of the named references is a managed assembly.");
                    return 1;
                }

                // Two different files that supply one identity leave the runtime with no
                //  deterministic answer. Refuse the build here, before any compilation
                // runs.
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
                // A build handed no references clears the active set rather than leaving
                // an outer one visible, so an ACTIVE set always means this build was
                // handed references. A future reader can therefore test
                // `Current is not null`.
                using var suppliedScope = SuppliedReferenceSet.Activate(
                    suppliedIdentities.Count == 0 ? null : suppliedSet);

                // Captured immediately after activation so the gate sees this
                // invocation's set after the scope above disposes. Null when the
                // build was handed no references, which is precisely the case that
                // cannot record a refusal.
                suppliedRefs = suppliedIdentities.Count == 0 ? null : suppliedSet;

                // Teach this process to resolve the references it was handed.
                //
                //  Binding and reflection are separate acts. Roslyn binds the source
                // against
                //  the paths above, but the frontend reflects over the compiled symbols,
                // and
                //  the runtime's default probing knows nothing of a path handed on a
                // command
                // line. Seeding the resolver puts the two views on the same footing.
                //
                //  Attached once per process. The handler answers only from the set
                // active on
                //  the requesting flow, so a request raised on a thread that does not
                // carry
                // that flow gets no answer from the build's references.
                lock (ReferenceSync)
                {
                    if (!ReferenceResolverAttached)
                    {
                        ReferenceResolverAttached = true;
                        AppDomain.CurrentDomain.AssemblyResolve +=
                            ResolveSuppliedReference;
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
                                .Where(p =>
                                    File.Exists(p) && IsTrustedPlatformAssembly(p))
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

                // Stop before anything is written. MSBuild treats the manifest as proof
                // of an up-to-date compile, so writing one here would make the next
                // build skip this step and succeed with the refused kernels.
                if (suppliedRefs?.HasRefusal == true)
                    return 1;

                // Rewrite to disk with real compiled kernel sources
                var realRewriter = new CompilationRewriter(provider);
                int rewrittenCount =
                    realRewriter.RewriteToDisk(compilation, outputDir, projectDir);

                // Also write ILGPUC registrar files into generated/
                var generatedDir = Path.Combine(outputDir, "generated");
                Directory.CreateDirectory(generatedDir);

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

                return 0;
            }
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
                AnnounceRefusal(set, $"Error: {refusal}");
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
                // copy raises BadImageFormatException. Throwing out of a resolve handler
                // would blame whoever tripped the probe for a file this build merely
                // offered, so the handler absorbs the throw.
                //
                // Absorbing is not PERMISSION. Returning null here would hand the request
                // back to ordinary probing, which can bind a DIFFERENT assembly under the
                // same identity and let the build succeed against a reference the caller
                // never got. Record the failure instead: the diagnostic names the
                // path and the reason, and ExecuteGatedAsync turns the refusal into a
                // nonzero exit regardless of how the build body ends.
                AnnounceRefusal(
                    set,
                    $"Error: Could not load supplied reference '{path}': {ex.Message}");
                MarkSuppliedFailure();
                return null;
            }
#pragma warning restore CA1031
        }

        /// <summary>
        /// Records a supplied reference that could not be loaded as a refusal.
        /// </summary>
        /// <remarks>
        /// A load failure escapes the resolve handler as a <see langword="null"/> answer,
        /// which sends the request back to ordinary probing. Recording the refusal is
        /// what stops that degradation becoming a silent substitute: the gate in
        /// <see cref="ExecuteGatedAsync"/> raises the exit code from the tally on the
        /// invocation's own set, so the build fails even when probing finds something
        /// plausible and the body would otherwise return 0.
        /// <para>
        /// There is no set to record against when the handler ran on a flow that carried
        /// none, and the diagnostic emitted alongside this call is then the only record.
        /// </para>
        /// </remarks>
        private static void MarkSuppliedFailure()
        {
            SuppliedReferenceSet.Current?.RecordFailedResolution();
        }

        /// <summary>
        /// Announces a refusal the first time <paramref name="set"/> meets it.
        /// </summary>
        /// <remarks>
        /// The runtime repeats a failed request for every member that needs it.
        /// </remarks>
        private static void AnnounceRefusal(SuppliedReferenceSet set, string message)
        {
            if (set.IsFirstReport(message))
                AnnounceDiagnostic(message);
        }

        /// <summary>
        /// Writes a diagnostic, tolerating a console that cannot accept the write.
        /// </summary>
        /// <remarks>
        /// Used wherever losing a message is acceptable: inside an
        /// <see cref="AppDomain.AssemblyResolve"/> handler, where an escaped
        /// exception would surface as a bogus load failure for an unrelated type,
        /// and on early-exit error paths, where a stderr whose reader went away —
        /// routine under MSBuild node reuse — would otherwise turn a clean
        /// <c>return 1</c> into an unhandled-write crash. Losing the diagnostic is
        /// preferable to either.
        /// </remarks>
        /// <param name="message">The complete line to write.</param>
        internal static void AnnounceDiagnostic(string message)
        {
            try
            {
                Console.Error.WriteLine(message);
            }
#pragma warning disable CA1031 // Best-effort diagnostics must not propagate
            catch (Exception)
            {
                // Diagnostics are best-effort; the operation continues degraded.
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
        /// it with <c>--references</c>, which is checked for ambiguity. The compiler
        /// keeps using its own ILGPU, so a supplied one that is a different build is
        /// refused as soon as a kernel uses it.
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

    /// <summary>
    /// Runs a build and settles its exit code against the refusals recorded on
    /// the supplied reference set.
    /// </summary>
    /// <remarks>
    /// A refusal is recorded by the assembly-resolution callback, which fires
    /// from anywhere in the compilation pipeline, so no individual return in the
    /// build can be trusted to consult it. Wrapping the whole build gates every
    /// exit, including one cut short by an exception. The gate only raises the
    /// exit code, never lowers it.
    /// <para>
    /// An exception that follows a refusal, or a failed lookup in a conflicting
    /// reference, is printed as one <c>Error:</c> line after its cause. A stack
    /// trace would present a reference problem as a compiler crash.
    /// Cancellation always propagates.
    /// </para>
    /// <para>
    /// A TRANSLATED exception is caught, printed as one <c>Error:</c> line and
    /// turned into exit code 1. Untouched, it would unwind past
    /// <c>Program.Main</c> and print a stack trace, which blames the tool for a
    /// defect in the caller's source. Translation is narrow on purpose: only
    /// <see cref="TranslateBuildException"/> recognises a message, and anything
    /// it does not recognise keeps propagating, so a genuine internal fault is
    /// still diagnosable rather than laundered into a polite one-liner.
    /// </para>
    /// </remarks>
    /// <param name="build">The build body.</param>
    /// <param name="supplied">
    /// Yields the invocation's reference set, or <see langword="null"/> when the
    /// build ended before it had one. Read after <paramref name="build"/> ends.
    /// </param>
    /// <param name="error">Receives the refusal diagnostic.</param>
    /// <returns>
    /// 1 when a supplied reference was refused or a translated exception aborted
    /// the build; otherwise the build's own code.
    /// </returns>
    internal static async Task<int> ExecuteGatedAsync(
        Func<Task<int>> build,
        Func<SuppliedReferenceSet?> supplied,
        TextWriter error)
    {
        var exitCode = 1;
        string? failure = null;
        IReadOnlyList<string> suspects = [];
        try
        {
            exitCode = await build();
        }
        catch (Exception ex) when (TranslateBuildException(ex) is { } diagnostic)
        {
            failure = diagnostic;
            suspects = supplied()?.Suspects ?? [];
        }
        catch (Exception ex) when (ex is not OperationCanceledException &&
                                   supplied() is { } set &&
                                   (set.HasRefusal || set.Suspects.Count > 0))
        {
            failure = $"Error: {ex.GetBaseException().Message}";
            suspects = supplied()?.Suspects ?? [];
        }
        finally
        {
            // Runs for a propagating exception too, so its cause is still reported.
            var conflicts = supplied()?.Conflicts ?? [];
            foreach (var message in conflicts.Union(suspects))
                await WriteDiagnosticAsync(error, $"Error: {message}");
            if (failure is not null)
                await WriteDiagnosticAsync(error, failure);
            if (supplied()?.HasRefusal == true)
            {
                exitCode = 1;
                await WriteDiagnosticAsync(
                    error, "Error: One or more supplied references were refused.");
            }
        }

        return exitCode;
    }

    /// <summary>
    /// Writes a diagnostic, tolerating a writer that cannot accept it.
    /// </summary>
    /// <remarks>
    /// The reader of stderr can be gone, which is common when MSBuild reuses nodes. A
    /// failed write must not replace the exit code or the exception being reported.
    /// </remarks>
    private static async Task WriteDiagnosticAsync(TextWriter error, string message)
    {
        try
        {
            await error.WriteLineAsync(message);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The exit code still reports the failure.
        }
    }

    /// <summary>
    /// Turns a build-aborting exception into a one-line diagnostic, or answers
    /// <see langword="null"/> when the exception is not ours to translate.
    /// </summary>
    /// <remarks>
    /// <para>
    /// WHY MATCHING IS NECESSARY AT ALL. Several passes raise
    /// <see cref="InvalidOperationException"/> for faults that are the CALLER'S
    /// responsibility — an entry point that is already external, one that cannot
    /// be disassembled, a temp assembly that failed to emit — while other
    /// <see cref="InvalidOperationException"/> throws in the same pipeline signal
    /// a genuine internal inconsistency. Printing every one of them as a tidy
    /// <c>Error:</c> line would dress internal faults up as user mistakes, so the
    /// translation is keyed to the messages the frontend states deliberately,
    /// each of which quotes the offending method by name.
    /// </para>
    /// <para>
    /// Matching on MESSAGE TEXT is weaker than matching on a dedicated exception
    /// type, and the weakness is accepted knowingly: introducing
    /// <c>KernelEntryPointException</c> would ripple through every frontend
    /// caller and every test that catches the current type. The sentinel phrases
    /// below are quoted verbatim from the throw sites in
    /// <c>Frontend/ILFrontend.cs</c>, <c>Roslyn/Generation/MainKernelProvider.cs</c>
    /// and, for unsupported uses of <c>Atomic.MakeAtomic</c>,
    /// <c>IR/Transformations/LowerCustomAtomic.cs</c>;
    /// a reworded throw silently disables its translation, which degrades to
    /// today's stack-trace behaviour rather than to a wrong diagnostic.
    /// </para>
    /// <para>
    /// INNER EXCEPTIONS ARE DELIBERATELY IGNORED. The undisassemblable-entry-point
    /// throw attaches the disassembler's own failure as its inner exception, and
    /// that inner message routinely names an unsupported IL opcode — noise for a
    /// reader who only needs to know WHICH method could not be compiled.
    /// </para>
    /// </remarks>
    /// <param name="exception">The exception escaping the build body.</param>
    /// <returns>
    /// The formatted diagnostic, or <see langword="null"/> when the caller must
    /// let the exception continue unwinding.
    /// </returns>
    internal static string? TranslateBuildException(Exception exception)
    {
        if (exception is NotSupportedException unsupported &&
            unsupported.Message.Contains("Atomic.MakeAtomic", StringComparison.Ordinal))
            return $"Error: {unsupported.Message}";

        if (exception is not InvalidOperationException message)
            return null;

        // Sentinels quoted from the throw sites; see the remarks above.
        if (message.Message.Contains("cannot serve as a kernel entry point",
                                      StringComparison.Ordinal))
            return $"Error: {message.Message}";

        if (message.Message.Contains("No compilable methods remain",
                                      StringComparison.Ordinal))
            return $"Error: {message.Message}";

        if (message.Message.Contains("Failed to emit temp assembly",
                                      StringComparison.Ordinal))
            return $"Error: {message.Message}";

        return null;
    }

    /// <summary>
    /// Expands a caller-supplied path to its full form and records it canonically.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Lives on <see cref="Program"/> rather than inside <c>BuildCommand</c> so the
    /// normalization contract is reachable from the test suite (via
    /// <c>InternalsVisibleTo</c>) independently of the command plumbing.
    /// </para>
    /// <para>
    /// Throws <see cref="ArgumentException"/> (embedded NUL, empty string),
    /// <see cref="NotSupportedException"/> (an unsupported URI scheme) and
    /// <see cref="IOException"/> (which SUBSUMES <see cref="PathTooLongException"/>,
    /// raised over the maximum length on Windows; POSIX raises the latter rarely
    /// enough that catching the wider base keeps both hosts honest). Callers
    /// translate those into a clean diagnostic instead of letting the build die
    /// with a stack trace.
    /// </para>
    /// <para>
    /// Trims ONE trailing separator, not every trailing character: roots like
    /// <c>/</c> and <c>C:\</c> must keep their identity distinct from <c></c>
    /// and <c>C:</c> respectively. The trim is skipped when removing the last
    /// character would leave a bare volume identifier behind — trimming
    /// <c>C:\</c> to <c>C:</c> would silently turn an ABSOLUTE path into a
    /// RELATIVE one, pointing at the current directory instead of the volume
    /// root. Separately, a DOUBLED separator immediately before the trimmed
    /// one survives untouched, guarding a degenerate root shape such as
    /// <c>//</c>. Neither caveat is reachable everywhere:
    /// <see cref="Path.GetFullPath(string)"/>
    /// collapses <c>//</c> — and therefore real UNC prefixes — before this
    /// runs on POSIX hosts, and the volume arm only bites on Windows, where
    /// <c>:</c> separates the volume letter.
    /// </para>
    /// </remarks>
    /// <param name="path">The path exactly as the caller spelled it.</param>
    /// <returns>The expanded path, minus one trailing separator when safe.</returns>
    internal static string NormalizeReferencePath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (fullPath.Length <= 1 ||
            fullPath[^1] != Path.DirectorySeparatorChar)
            return fullPath;

        // Drop the trailing separator unless doing so would strand a root or
        // a bare volume identifier. See StrandsRootIdentifier for the two
        // shapes checked and why they matter.
        var stripped = fullPath[..^1];
        if (StrandsRootIdentifier(stripped,
                                 Path.DirectorySeparatorChar,
                                 Path.VolumeSeparatorChar))
            return fullPath;

        return stripped;
    }

    /// <summary>
    /// Reports whether dropping the LAST character of <paramref name="candidate"/>
    /// — assumed to be a directory separator — would destroy a root or a volume
    /// identifier, so the candidate must be kept verbatim.
    /// </summary>
    /// <remarks>
    /// Host-independent BY DESIGN: the characters arrive as parameters instead of
    /// being read from <see cref="Path"/>, so the decision is exercised on every
    /// host regardless of which separators that host uses.
    /// <para>TWO SHAPES ARE PROTECTED.</para>
    /// <list type="bullet">
    /// <item><description>A bare volume identifier: <c>"C:"</c> (volume letter
    /// plus <see cref="Path.VolumeSeparatorChar"/>). Its trailing separator is
    /// what marks the path as the VOLUME ROOT; without it the same letters
    /// denote the CURRENT DIRECTORY ON THAT VOLUME, a different location.
    /// </description></item>
    /// <item><description>A doubled separator straddling the cut, i.e. a
    /// DEGENERATE root shape such as <c>//</c>: the retained character is
    /// itself a separator, so trimming would consume half of the pair. Real
    /// UNC prefixes reach this helper COLLAPSED (<c>GetFullPath</c> strips the
    /// redundancy beforehand), so this arm is a defensive degenerate-shape
    /// guard, NOT UNC-prefix protection. ORDERING CAVEAT: the VOLUME arm above
    /// PRECEDES this one and SHADOWS it whenever the two separator characters
    /// COINCIDE — on a pairing where <c>DirectorySeparator == VolumeSeparator</c>
    /// (both <c>'/'</c>, as on Unix-like hosts), a two-character candidate such
    /// as <c>"//"</c> satisfies the volume test first and returns from THERE, so
    /// the outcome is identical but the deciding arm is the volume one. Attribute
    /// such inputs accordingly; the separator arm decides only when the
    /// characters differ or the candidate is longer than two.</description></item>
    /// </list>
    /// Everything else — <c>"/"</c> handled by the CALLER'S length check,
    /// <c>"/usr/"</c>, <c>"C:\dir\"</c> — trims normally.
    /// </remarks>
    /// <param name="candidate">
    /// The path with its trailing separator ALREADY removed. Must be non-null;
    /// shorter strings than the volume shape simply answer
    /// <see langword="false"/>.
    /// </param>
    /// <param name="directorySeparator">Host directory separator character.</param>
    /// <param name="volumeSeparator">Host volume separator character.</param>
    /// <returns>
    /// <see langword="true"/> when keeping the candidate's trailing separator is
    /// required to preserve a root or volume identity.
    /// </returns>
    internal static bool StrandsRootIdentifier(
        string candidate, char directorySeparator, char volumeSeparator)
    {
        // Volume root: "<letter>:". Exactly two characters, the second being
        // the volume separator. NOTE the length is TWO, not one — a single
        // character can never carry both a letter and a separator.
        if (candidate.Length == 2 &&
            candidate[1] == volumeSeparator)
            return true;

        // Doubled separator: the retained character is itself a separator, so
        // the pair straddles the cut. Needs at least two characters to observe.
        // Reached only when the VOLUME arm above did NOT fire first — with
        // DirectorySeparator == VolumeSeparator a two-character candidate like
        // "//" is claimed by the volume test, though the boolean agrees.
        return candidate.Length >= 2 &&
               candidate[^1] == directorySeparator;
    }
}
