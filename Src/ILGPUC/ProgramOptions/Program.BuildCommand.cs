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
        async Task Execute(ParseResult parseResult, CancellationToken ct)
        {
            var compileItems = parseResult.GetValue(_compileItemsOption) ?? [];
            var references = parseResult.GetValue(_referencesOption) ?? [];
            var outputDir = parseResult.GetRequiredValue(_outputDirOption);
            var projectDir = parseResult.GetValue(_projectDirOption);

            if (compileItems.Length == 0)
            {
                await Console.Error.WriteLineAsync(
                    "Error: --compile-items requires at least one source file.");
                return;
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
                await Console.Error.WriteLineAsync(
                    "Error: No valid source files found.");
                return;
            }

            // Collect references
            var refs = new List<MetadataReference>();

            // Recorded in a process-wide map rather than a local one, because the
            // resolver consuming it is attached once per process (below). Refreshing
            // an identity in place keeps the newest path winning without disturbing a
            // build that is still running in another thread.
            foreach (var refPath in references)
            {
                if (!File.Exists(refPath))
                    continue;

                refs.Add(MetadataReference.CreateFromFile(refPath));

                // Record the deployed identity so the resolver below can find it again.
                //
                // GetAssemblyName reads the identity OUT OF THE FILE.
                // Merely constructing an
                // AssemblyName from the path would not parse it: the
                // whole string becomes the
                // name, keying the map by path and defeating the
                // lookup. Identity and file
                // name need not agree, which is exactly why the file is asked.
                try
                {
                    var assemblyIdentity = AssemblyName.GetAssemblyName(refPath);
                    if (assemblyIdentity is not null)
                    {
                        var identity = assemblyIdentity.Name;
                        var displayName = assemblyIdentity.FullName;
                        if (!string.IsNullOrEmpty(identity))
                        {
                            // Normalize ONCE, AT STORAGE. The resolver hands the
                            // recorded path back verbatim, so a relative token left
                            // raw here would be judged against whichever working
                            // directory held the floor when the probe arrived, not
                            // when the build ran.
                            var fullPath = Path.GetFullPath(refPath);

                            // Held for the asynchronous write BELOW the lock: the
                            // notice is diagnostic only, and suspending inside a
                            // monitored block would park the monitor across it.
                            string? conflictNotice = null;

                            lock (ReferenceSync)
                            {
                                // Two response-file entries may share an identity
                                // while naming different files. Surfacing the clash
                                // still matters — silently preferring one could hand
                                // a versioned request the wrong ABI and resurface as
                                // a MissingMethodException somewhere unrelated — but
                                // refusing the build does not. The display-name map
                                // populated just below retains every variant WHOSE
                                // DISPLAY NAME DIFFERS, so a versioned request still
                                // selects the right file in that case; the
                                // simple-name map is documented above to keep the
                                // newest winner. Aborting here would also strand the
                                // display-name machinery for the very case its
                                // comment describes.
                                //
                                // Folded case-insensitively, which trades a little
                                // fidelity for tolerance: on a case-INSENSITIVE
                                // volume, two spellings of one file are not a
                                // conflict. The cost lands on a case-SENSITIVE
                                // volume, where /libs/Utility.dll and
                                // /libs/utility.dll are genuinely two files and
                                // now go unreported. Deliberate: silencing the
                                // common duplicate spelling outweighs hiding a
                                // rare genuine collision. This folds RECORDED
                                // PATHS, not KEYS — SuppliedReferences is keyed
                                // ordinally because CLR identities distinguish
                                // case, and that distinction is untouched here.
                                // Symlinks are NOT absorbed either: fullPath came
                                // from Path.GetFullPath, which is purely lexical.
                                // As with TryGetSuppliedFilePath the fold applies
                                // to PATHS; here it arbitrates two recordings
                                // competing for one identity slot.
                                if (SuppliedReferences.TryGetValue(identity,
                                                                  out var recorded)
                                    && !string.Equals(recorded, fullPath,
                                                      StringComparison.OrdinalIgnoreCase))
                                    conflictNotice =
                                        $"Warning: Conflicting supplied references for " +
                                        $"identity '{identity}': '{recorded}' and " +
                                        $"'{fullPath}'. Keeping the latter. A request " +
                                        "carrying a full display name still resolves " +
                                        "precisely only when the two files differ in " +
                                        "version, culture or public key token.";

                                SuppliedReferences[identity] = fullPath;

                                // Record the display name too. Two supplied
                                // references can share a simple name while
                                // differing in version, and the simple-name map
                                // remembers only one of them; the display name
                                // lets a versioned request pick the right file.
                                // NOTE: keyed by FullName, so two files collapse
                                // here only when they agree on identity, version,
                                // culture AND public key token — the same axes the
                                // notice above enumerates. Differing on any one of
                                // them keeps separate slots.
                                if (!string.IsNullOrEmpty(displayName))
                                    SuppliedReferenceDisplayNames[displayName] = fullPath;
                            }

                            if (conflictNotice is not null)
                            {
                                // Caught locally: the enclosing handlers below exist
                                // to tolerate unparsable ASSEMBLY files, and a
                                // console that cannot accept the notice must not be
                                // mistaken for one — nor abort a build that
                                // otherwise succeeded. Any failure qualifies, not
                                // just IO: a closed Error stream raises
                                // ObjectDisposedException, a restricted handle
                                // raises UnauthorizedAccessException, and an
                                // encoder rejecting the text raises
                                // EncoderFallbackException — none of which the
                                // BadImageFormatException or IOException handlers
                                // below would swallow.
#pragma warning disable CA1031 // Do not catch general exception types
                                try
                                {
                                    await Console.Error.WriteLineAsync(
                                        conflictNotice);
                                }
                                catch (Exception)
                                {
                                    // Advisory only; the build carries on.
                                }
#pragma warning restore CA1031 // Do not catch general exception types
                            }
                        }
                    }
                }
                catch (BadImageFormatException)
                {
                    // Not a managed assembly; nothing to resolve.
                }
                catch (IOException)
                {
                    // Unreadable or malformed; leave it unresolved.
                }
            }

            // Teach this process to resolve the references it was handed.
            //
            // Binding and reflection are separate acts. Roslyn binds the
            // source against the
            // paths above, but the frontend subsequently reflects over the
            // compiled symbols,
            // and the runtime's default probing knows nothing of a path handed to it on a
            // command line. A kernel that touches any type outside the base libraries
            // therefore died before codegen began, blaming the reader for an assembly the
            // build had plainly supplied. Seeding the resolver puts the two views on the
            // same footing.
            //
            // Attached once per process. Resolve handlers run in subscription order and
            // the first non-null answer wins, so subscribing afresh on every invocation
            // would strand each earlier closure ahead of the current one: a second build
            // in the same process would resolve a superseded DLL and never reach the map
            // it had just refreshed.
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
                return;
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
        }

        /// <summary>
        /// Guards <see cref="SuppliedReferences"/> and the one-time resolver hookup.
        /// </summary>
        private static readonly object ReferenceSync = new();

        /// <summary>
        /// Maps a supplied assembly's identity to the file the build handed it, so the
        /// runtime can resolve references that exist only as command-line paths.
        /// </summary>
        /// <remarks>
        /// Keys are compared CASE-SENSITIVELY: CLR assembly identities distinguish case,
        /// so folding it collapses Utility.dll and utility.dll onto one slot and strands
        /// whichever lost the race for it.
        /// </remarks>
        private static readonly Dictionary<string, string> SuppliedReferences =
            new(StringComparer.Ordinal);

        /// <summary>
        /// Maps a supplied assembly's DISPLAY name — identity including version,
        /// culture and public key token — to the file the build handed it.
        /// </summary>
        /// <remarks>
        /// <see cref="SuppliedReferences"/> is keyed by simple name alone, so references
        /// that differ only in version collapse into a single entry. This map is the
        /// tiebreaker consulted first by <see cref="ResolveSuppliedReference"/> whenever
        /// the request itself carries a version. It is purely additive: a request that
        /// matches nothing here still falls back to the simple-name lookup.
        /// </remarks>
        private static readonly Dictionary<string, string> SuppliedReferenceDisplayNames =
            new(StringComparer.Ordinal);

        /// <summary>
        /// Tracks whether <see cref="ResolveSuppliedReference"/> is already subscribed.
        /// </summary>
        private static bool ReferenceResolverAttached;

        /// <summary>
        /// Answers an <see cref="AppDomain.AssemblyResolve"/> request out of the
        /// references a preceding <c>build</c> invocation supplied.
        /// </summary>
        /// <param name="sender">Unused.</param>
        /// <param name="args">The resolution request the runtime could not
        /// satisfy.</param>
        /// <returns>
        /// The assembly the build supplied, or <see langword="null"/> to let the runtime
        /// carry on with its own probing.
        /// </returns>
        private static Assembly? ResolveSuppliedReference(
            object? sender, ResolveEventArgs args)
        {
            // A request may arrive as a display name or, oddly, as a bare path.
            // Take the leading component either way, and only ever hand back a
            // file the build itself supplied — never an arbitrary location the
            // request nominated.
            var requested = args.Name;
            var comma = requested.IndexOf(',', StringComparison.Ordinal);
            var token = comma >= 0 ? requested.Substring(0, comma) : requested;

            string? path = null;
            lock (ReferenceSync)
            {
                // Prefer an exact display-name match. Requests that name a version can
                // thereby reach the file the build actually meant, even when another
                // supplied reference shares the simple name. Anything unmatched still
                // falls through to the simple-name and bare-path lookups below, so a
                // version-less request behaves exactly as it did before.
                if (SuppliedReferenceDisplayNames.TryGetValue(requested.Trim(),
                                                              out var exactMatch)
                    && File.Exists(exactMatch))
                {
                    path = exactMatch;
                }
                else if (SuppliedReferences.TryGetValue(token, out var mapped)
                         && File.Exists(mapped))
                {
                    path = mapped;
                }
                else
                {
                    // Hand back the proven path the comparison settled on, not the raw
                    // token the request happened to spell.
                    path = TryGetSuppliedFilePath(token);
                }
            }

            // LoadFrom, never Load: Load takes a display name, so handing it a path
            // fails and re-raises this very event, recursing until the stack gives out.
            if (path is null)
                return null;

#pragma warning disable CA1031 // Do not catch general exception types
            try
            {
                return Assembly.LoadFrom(path);
            }
            catch (Exception)
            {
                // A deleted, corrupt or replaced file degrades to ordinary probing;
                // throwing out of a resolve handler blames whoever tripped the probe.
                return null;
            }
#pragma warning restore CA1031 // Do not catch general exception types
        }

        /// <summary>
        /// Reports the reference a preceding <c>build</c> invocation supplied that names
        /// the same file as <paramref name="candidate"/>.
        /// </summary>
        /// <remarks>
        /// <see cref="SuppliedReferences"/> is keyed by assembly identity, so a request
        /// arriving as a bare path can only be recognised by comparing against the map's
        /// values. Matching the raw strings would miss every request spelled differently
        /// from the recorded path — relative rather than absolute, or a different
        /// case on a case-insensitive file system — which is exactly the situation
        /// the bare-path fallback exists for. Normalizing both sides keeps the
        /// promise that only a file the build itself supplied is ever handed back.
        /// Scanning every recorded reference is deliberately O(N) under the lock:
        /// bare-path probes are rare and narrowing the scan buys speed nobody measured.
        /// Callers must hold <see cref="ReferenceSync"/>.
        /// </remarks>
        /// <param name="candidate">The path-named token taken from the
        /// resolution request.</param>
        /// <returns>The RECORDED, NORMALIZED path of the matching supplied reference, or
        /// <see langword="null"/> when none of them names the same file.</returns>
        private static string? TryGetSuppliedFilePath(string candidate)
        {
            if (!File.Exists(candidate))
                return null;

            try
            {
                var normalizedCandidate = Path.GetFullPath(candidate);
                foreach (var supplied in SuppliedReferences.Values)
                {
                    // Case-INSENSITIVE here, unlike the identity maps above: this
                    // compares FILESYSTEM paths, where spelling differs legitimately.
                    if (string.Equals(normalizedCandidate, Path.GetFullPath(supplied),
                                      StringComparison.OrdinalIgnoreCase))
                        return supplied;
                }
            }
            catch (ArgumentException)
            {
                // Neither side names a usable path; let the runtime keep probing.
            }

            return null;
        }

        /// <summary>
        /// Returns <see langword="true"/> if <paramref name="path"/> names a trusted
        /// platform assembly that should be included as a Roslyn metadata reference.
        /// </summary>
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
