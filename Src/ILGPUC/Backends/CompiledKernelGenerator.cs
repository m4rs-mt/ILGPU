// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CompiledKernelGenerator.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime;
using ILGPU.Util;
using ILGPUC.IR.ModuleValues;
using ILGPUC.Util;
using Microsoft.CodeAnalysis.CSharp;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ILGPUC.Backends;

/// <summary>
/// Result of compiled kernel generation.
/// </summary>
/// <param name="SourceCode">The generated C# source code.</param>
/// <param name="ClassName">The name of the generated class.</param>
/// <param name="AcceleratorType">The backend's accelerator type.</param>
readonly record struct CompiledKernelGenerationResult(
    string SourceCode,
    string ClassName,
    AcceleratorType AcceleratorType);

/// <summary>
/// Generates a single self-contained C# class per kernel that derives from a
/// backend-specific <see cref="CompiledKernel"/> subclass.
/// Embeds kernel source, metadata, marshaling structs, and the launcher in one file.
/// </summary>
sealed class CompiledKernelGenerator : DisposeBase
{
    /// <summary>Backend-specific emitter for the compiled kernel class.</summary>
    private readonly CompiledKernelEmitter _compiledKernelEmitter;
    /// <summary>Backend-specific emitter for the launch body.</summary>
    private readonly LauncherEmitter _launcherEmitter;
    /// <summary>The pre-backend-transform IR module.</summary>
    private readonly Module _module;
    /// <summary>
    /// The code generation result containing source code and entry point name.
    /// </summary>
    private readonly CodeGenerationResult _compiled;
    /// <summary>The kernel's compile-time GUID.</summary>
    private readonly Guid _kernelGuid;
    /// <summary>Optional pre-compiled binary data.</summary>
    private byte[]? _compiledBinary;
    /// <summary>
    /// Optional pre-compiled binary data of the single-warp variant.
    /// </summary>
    private byte[]? _singleWarpBinary;
    /// <summary>
    /// Optional pre-compiled binary data of the fallback variant.
    /// </summary>
    private byte[]? _fallbackBinary;
    /// <summary>
    /// The effective embed mode after considering binary availability</summary>
    private KernelEmbedMode _effectiveEmbedMode;
    /// <summary>
    /// True if the generated classes embed the kernel source next to a
    /// pre-compiled binary as well.
    /// </summary>
    private readonly bool _embedSource;
    /// <summary>The kernel class name (for CPU backend).</summary>
    private readonly string? _kernelClassName;
    /// <summary>The SIMD width (for CPU backend).</summary>
    private readonly int _simdWidth;
    /// <summary>User-facing kernel name for the generated class.</summary>
    private readonly string? _kernelName;
    /// <summary>The name that errors and load statuses report for the kernel.</summary>
    private readonly string? _displayName;
    /// <summary>The name of the generated class, if not the default.</summary>
    private readonly string? _className;
    /// <summary>User-facing C# type names for Launch method parameters.</summary>
    private readonly string[]? _launchParamTypeNames;
    /// <summary>User property names per struct param for CPU marshaling.</summary>
    private readonly string[]?[]? _launchParamFieldAccessors;
    /// <summary>
    /// When set, overrides the heuristic index-dimension detection in
    /// <see cref="EmitLaunchMethod"/>. The Roslyn pipeline uses this to
    /// ensure the generated Launch signature matches the stub and call-site
    /// rewriter (which both derive dimensions from <c>LaunchVariant</c>).
    /// </summary>
    private readonly EntryPointLaunch _launch;
    /// <summary>The analyzed kernel parameters.</summary>
    private readonly List<ParameterInfo> _parameters;
    /// <summary>The string builder accumulating the generated source code.</summary>
    private readonly StringBuilder _builder;
    /// <summary>The text writer wrapping the string builder.</summary>
    private readonly StringWriter _writer;
    /// <summary>The current indentation level.</summary>
    private int _indent;

    /// <summary>
    /// Constructs a new compiled kernel generator.
    /// </summary>
    /// <param name="compiledKernelEmitter">
    /// Backend-specific emitter for the compiled kernel class.
    /// </param>
    /// <param name="launcherEmitter">
    /// Backend-specific emitter for the launch body.
    /// </param>
    /// <param name="module">
    /// The pre-backend-transform module (still has ViewType info).
    /// </param>
    /// <param name="compiled">
    /// The code generation result containing source code and entry point name.
    /// </param>
    /// <param name="kernelGuid">The kernel's compile-time GUID.</param>
    /// <param name="compiledBinary">
    /// Optional pre-compiled binary data, which <see cref="Generate"/> can give
    /// instead.
    /// </param>
    /// <param name="kernelClassName">The kernel class name (for CPU backend).</param>
    /// <param name="simdWidth">The SIMD width (for CPU backend).</param>
    /// <param name="kernelName">
    /// User-facing kernel method name. When provided, the generated class is named
    /// <c>{kernelName}_CompiledKernel</c> to match CallSiteRewriter expectations.
    /// When null, falls back to the internal entry point name.
    /// </param>
    /// <param name="className">
    /// The name of the generated class. When null, it is derived from the kernel
    /// name as above. Builds for several backends name the class of each backend
    /// and dispatch to them from <c>{kernelName}_CompiledKernel</c>.
    /// </param>
    /// <param name="launchParamTypeNames">
    /// User-facing C# type names for the Launch method parameters, extracted
    /// from the Roslyn KernelDescriptor. When provided, these override the
    /// IR-derived type names so the Launch signature matches the call site.
    /// </param>
    /// <param name="launchParamFieldAccessors">
    /// Per-parameter struct field/property accessor names (one inner array
    /// per parameter, <see langword="null"/> for non-struct params). Used by
    /// the launch-side marshaling code to access user struct fields by their
    /// original names instead of the synthetic <c>Field0</c>/<c>Field1</c>
    /// fallback.
    /// </param>
    /// <param name="launch">
    /// How the entry point is launched. The Roslyn pipeline passes the
    /// launch derived from <c>LaunchVariant</c> so the generated Launch
    /// signature matches the stub and the rewritten call site; when
    /// <see langword="null"/>, it is derived from the entry point's first
    /// parameter.
    /// </param>
    /// <param name="displayName">
    /// The name that errors and load statuses report for the kernel, in the scheme
    /// of the runtime launchers (Type.Method, with the position of an inline
    /// lambda). When null, the kernel name or the entry point name is reported.
    /// </param>
    /// <param name="singleWarpBinary">
    /// Optional pre-compiled binary data of the single-warp variant of the
    /// kernel (see <see cref="CodeGenerationResult.SingleWarpVariant"/>).
    /// </param>
    /// <param name="fallbackBinary">
    /// Optional pre-compiled binary data of the fallback variant of the kernel
    /// (see <see cref="CodeGenerationResult.FallbackVariant"/>).
    /// </param>
    /// <param name="embedSource">
    /// True to embed the kernel source next to a pre-compiled binary as well.
    /// </param>
    public CompiledKernelGenerator(
        CompiledKernelEmitter compiledKernelEmitter,
        LauncherEmitter launcherEmitter,
        Module module,
        CodeGenerationResult compiled,
        Guid kernelGuid,
        byte[]? compiledBinary = null,
        string? kernelClassName = null,
        int simdWidth = 8,
        string? kernelName = null,
        string[]? launchParamTypeNames = null,
        string[]?[]? launchParamFieldAccessors = null,
        EntryPointLaunch? launch = null,
        string? displayName = null,
        byte[]? singleWarpBinary = null,
        byte[]? fallbackBinary = null,
        bool embedSource = false,
        string? className = null)
    {
        _compiledKernelEmitter = compiledKernelEmitter;
        _launcherEmitter = launcherEmitter;
        _module = module;
        _compiled = compiled;
        _kernelGuid = kernelGuid;
        _compiledBinary = compiledBinary;
        _singleWarpBinary = singleWarpBinary;
        _fallbackBinary = fallbackBinary;
        _embedSource = embedSource;
        _kernelClassName = kernelClassName ?? compiled.KernelClassName;
        _simdWidth = simdWidth;
        _kernelName = kernelName;
        _displayName = displayName;
        _className = className;
        _embedSource = embedSource;
        _launchParamTypeNames = launchParamTypeNames;
        _launchParamFieldAccessors = launchParamFieldAccessors;
        _launch = EntryPointLaunch.Resolve(module, launch);
        _builder = new StringBuilder(16 * 1024);
        _writer = new StringWriter(_builder);

        // Analyze parameters (skip index param for auto-sized launches) before
        // native compilation, so that parameters the launcher cannot marshal
        // are reported without compiling the kernel first
        var entryPoint = _module.EntryPoint
            ?? throw new InvalidOperationException("Module has no entry point.");
        _parameters = AnalyzeParameters(entryPoint);
    }

    /// <summary>
    /// Returns the embed mode of a kernel with the given binary: binary embedding
    /// requires actual binary data, and falls back to source otherwise.
    /// </summary>
    private KernelEmbedMode GetEffectiveEmbedMode(byte[]? binary) =>
        _compiledKernelEmitter.EmbedMode switch
        {
            KernelEmbedMode.Binary when binary is not null =>
                KernelEmbedMode.Binary,
            KernelEmbedMode.Binary when binary is null =>
                KernelEmbedMode.Source, // fallback
            var mode => mode,
        };

    /// <summary>
    /// Returns true if a generated class with the given embed mode embeds the
    /// kernel source: in source mode, and next to the binary if requested.
    /// </summary>
    private bool EmbedsSourceFor(KernelEmbedMode embedMode) =>
        embedMode == KernelEmbedMode.Source ||
        embedMode == KernelEmbedMode.Binary && _embedSource;

    /// <summary>
    /// Returns the name of the kernel that errors and load statuses report, as a C#
    /// string literal.
    /// </summary>
    private string KernelNameLiteral => SymbolDisplay.FormatLiteral(
        _displayName ?? _kernelName ?? _compiled.EntryPointName,
        quote: true);

    /// <summary>
    /// Returns the name of the generated class.
    /// </summary>
    private string ClassName => _className ?? (_kernelName is not null
        ? $"{_kernelName}_CompiledKernel"
        : $"{_compiled.EntryPointName}_CompiledKernel");

    /// <summary>
    /// Generates the complete compiled kernel class.
    /// </summary>
    /// <param name="compiledBinary">
    /// Optional pre-compiled binary data, which replaces the one given to the
    /// constructor.
    /// </param>
    /// <param name="singleWarpBinary">
    /// Optional pre-compiled binary data of the single-warp variant, which
    /// replaces the one given to the constructor.
    /// </param>
    /// <param name="fallbackBinary">
    /// Optional pre-compiled binary data of the fallback variant, which replaces
    /// the one given to the constructor.
    /// </param>
    public CompiledKernelGenerationResult Generate(
        byte[]? compiledBinary = null,
        byte[]? singleWarpBinary = null,
        byte[]? fallbackBinary = null)
    {
        _compiledBinary = compiledBinary ?? _compiledBinary;
        _singleWarpBinary = singleWarpBinary ?? _singleWarpBinary;
        _fallbackBinary = fallbackBinary ?? _fallbackBinary;

        // Compute effective embed mode: Binary requires actual binary data
        _effectiveEmbedMode = GetEffectiveEmbedMode(_compiledBinary);

        var className = ClassName;
        var parameters = _parameters;

        // Emit file header
        EmitHeader();

        // Emit class declaration
        WriteLine($"internal sealed class {className} : " +
            $"{_compiledKernelEmitter.BaseClassName}");
        OpenScope();

        // 1. GeneralAcceleratorType (ICompiledKernelKind), which the registrar
        // relies on, is inherited from the base class of the backend: declaring
        // it again would hide the inherited member (CS0108)

        // 2. Kernel GUID
        WriteLine($"public static readonly Guid KernelId = " +
            $"new Guid(\"{_kernelGuid}\");");
        WriteLine();

        // 2b. The instance that the registrar registers and the launcher passes
        // to the accelerator, which keeps the loaded kernel of each instance
        WriteLine($"public static readonly {className} Instance = new();");
        WriteLine();

        // 2c. The name of the kernel in messages and load statuses
        WriteLine($"public override string DisplayName => {KernelNameLiteral};");
        WriteLine();

        // 3. Note if binary was requested but not available. Every kernel of a
        // build without --compile takes this path, so this is a comment: a
        // #warning would fail projects built with TreatWarningsAsErrors
        if (_compiledKernelEmitter.EmbedMode == KernelEmbedMode.Binary
            && _effectiveEmbedMode == KernelEmbedMode.Source)
        {
            WriteLine("// Kernel source embedded as fallback — " +
                "use --compile to embed pre-compiled binary for better " +
                "load performance.");
            WriteLine();
        }

        // 4-5b. Kernel data, constructor, capabilities and group size limit
        EmitKernelPayload(className, _compiled, _compiledBinary, _effectiveEmbedMode);

        // 5c. The single-warp variant, which the launcher runs for groups of at
        // most one warp
        if (_compiled.SingleWarpVariant is { } singleWarpVariant)
            EmitSingleWarpVariant(singleWarpVariant);

        // 5d. The fallback variant, which accelerators load instead of the kernel
        // on devices that cannot run it
        if (_compiled.FallbackVariant is { } fallbackVariant)
            EmitFallbackVariant(fallbackVariant);

        // 6. Marshaled struct types for structs with views
        EmitMarshaledStructTypes(parameters);

        // 7. KernelArgs struct if needed
        if (_launcherEmitter.NeedsKernelArgsStruct)
            EmitKernelArgsStruct(parameters);

        // 8. Launch method
        EmitLaunchMethod(className, parameters);

        CloseScope(); // class

        return new CompiledKernelGenerationResult(
            _writer.ToString(),
            className,
            _compiledKernelEmitter.AcceleratorType);
    }

    /// <summary>
    /// The name of the nested class of the single-warp variant of a kernel.
    /// </summary>
    private const string SingleWarpClassName = "SingleWarp";

    /// <summary>
    /// Emits the single-warp variant of the kernel as a nested class of the
    /// compiled kernel, with its own id, code and group size limit, and the
    /// property of the compiled kernel that returns it. The variant is not
    /// registered: accelerators find it through the compiled kernel.
    /// </summary>
    private void EmitSingleWarpVariant(SingleWarpVariant variant)
    {
        WriteLine(
            "public override CompiledKernel? SingleWarpVariant => " +
            $"{SingleWarpClassName}.Instance;");
        WriteLine();

        WriteLine(
            $"// The kernel for groups of at most one warp of {variant.GroupSize} " +
            "threads, whose group collectives are warp collectives");
        WriteLine(
            $"internal sealed class {SingleWarpClassName} : " +
            _compiledKernelEmitter.BaseClassName);
        OpenScope();
        WriteLine(
            "public static readonly Guid KernelId = " +
            $"new Guid(\"{Guid.NewGuid()}\");");
        WriteLine();
        WriteLine(
            $"public static readonly {SingleWarpClassName} Instance = new();");
        WriteLine();
        var displayName = SymbolDisplay.FormatLiteral(
            $"{_kernelName ?? _compiled.EntryPointName} (single warp)",
            quote: true);
        WriteLine($"public override string DisplayName => {displayName};");
        WriteLine();
        EmitKernelPayload(
            SingleWarpClassName,
            variant.Code,
            _singleWarpBinary,
            GetEffectiveEmbedMode(_singleWarpBinary));
        WriteLine(
            "public override int? SingleWarpGroupSize => " +
            $"{variant.GroupSize};");
        CloseScope();
        WriteLine();
    }

    /// <summary>
    /// The name of the nested class of the fallback variant of a kernel.
    /// </summary>
    private const string FallbackClassName = "Fallback";

    /// <summary>
    /// Emits the fallback variant of the kernel as a nested class of the compiled
    /// kernel, with its own id, code, capabilities and group size limit, and the
    /// property of the compiled kernel that returns it. The variant is not
    /// registered: accelerators find it through the compiled kernel.
    /// </summary>
    private void EmitFallbackVariant(FallbackVariant variant)
    {
        WriteLine(
            "public override CompiledKernel? FallbackVariant => " +
            $"{FallbackClassName}.Instance;");
        WriteLine();

        WriteLine(
            "// The kernel for devices without the native group collectives of " +
            "the kernel, whose group collectives use shared memory instead");
        WriteLine(
            $"internal sealed class {FallbackClassName} : " +
            _compiledKernelEmitter.BaseClassName);
        OpenScope();
        WriteLine(
            "public static readonly Guid KernelId = " +
            $"new Guid(\"{Guid.NewGuid()}\");");
        WriteLine();
        WriteLine(
            $"public static readonly {FallbackClassName} Instance = new();");
        WriteLine();
        var displayName = SymbolDisplay.FormatLiteral(
            $"{_kernelName ?? _compiled.EntryPointName} (fallback)",
            quote: true);
        WriteLine($"public override string DisplayName => {displayName};");
        WriteLine();
        EmitKernelPayload(
            FallbackClassName,
            variant.Code,
            _fallbackBinary,
            GetEffectiveEmbedMode(_fallbackBinary));
        CloseScope();
        WriteLine();
    }

    /// <summary>
    /// Emits the data of a kernel, its constructor, its capabilities and its group
    /// size limit, based on the given embed mode.
    /// </summary>
    private void EmitKernelPayload(
        string className,
        CodeGenerationResult compiled,
        byte[]? binary,
        KernelEmbedMode embedMode)
    {
        var context = CreateEmissionContext(compiled, embedMode);

        // 4. Embed kernel data and constructor based on effective mode
        switch (embedMode)
        {
            case KernelEmbedMode.Binary:
                EmitKernelBinary(binary!);
                if (EmbedsSourceFor(embedMode))
                    EmitKernelSource(compiled);
                EmitConstructor(className, compiled, context);
                WriteLine(
                    "public override ReadOnlyMemory<byte> " +
                    "GetCompiledBinary() => KernelBinary;");
                WriteLine(
                    "public override ReadOnlyMemory<byte> " +
                    "GetCompiledBinaryOrDefault() => KernelBinary;");
                if (EmbedsSourceFor(embedMode))
                {
                    WriteLine(
                        "public override string " +
                        "GetSourceAsString() => KernelSource;");
                }
                WriteLine();
                break;

            case KernelEmbedMode.Source:
                EmitKernelSource(compiled);
                EmitConstructor(className, compiled, context);
                WriteLine(
                    "public override string " +
                    "GetSourceAsString() => KernelSource;");
                WriteLine();
                break;

            case KernelEmbedMode.InlineCode:
                EmitKernelCodeInline();
                EmitConstructor(className, compiled, context);
                // No GetSourceAsString override — the base class
                // (e.g., CPUCompiledKernel) already seals it.
                WriteLine();
                break;
        }

        // 5. RequiredCapabilities override
        _compiledKernelEmitter.EmitRequiredCapabilitiesProperty(context);
        WriteLine();

        // 5b. The group size the shared memory of the kernel is sized for, which
        // limits the groups the kernel can be launched with
        if (compiled.MaxNumThreadsPerGroup is int maxNumThreadsPerGroup)
        {
            WriteLine(
                "public override int? MaxNumThreadsPerGroup => " +
                $"{maxNumThreadsPerGroup};");
            WriteLine();
        }

        // 5c. The size of parameters beyond what every device supports, which
        // the runtime checks while loading the kernel
        if (compiled.LargeParameterBytes is int largeParameterBytes)
        {
            WriteLine(
                "public override int? LargeParameterBytes => " +
                $"{largeParameterBytes};");
            WriteLine();
        }
    }

    #region Kernel Source Embedding

    /// <summary>
    /// Emits the pre-compiled kernel binary as a base64-encoded byte array.
    /// </summary>
    private void EmitKernelBinary(byte[] binary)
    {
        var base64 = Convert.ToBase64String(binary);
        WriteLine(
            "private static readonly byte[] KernelBinary = " +
            "Convert.FromBase64String(");
        _indent++;
        WriteLine($"@\"{base64}\");");
        _indent--;
        WriteLine();
    }

    /// <summary>
    /// Emits the kernel source code as a verbatim string constant.
    /// </summary>
    private void EmitKernelSource(CodeGenerationResult compiled)
    {
        // Escape for verbatim string: only " → ""
        var escaped = compiled.SourceCode.Replace(
            "\"",
            "\"\"",
            StringComparison.InvariantCultureIgnoreCase);
        WriteLine("private const string KernelSource = @\"");
        // Write raw source lines (already indented in the verbatim string)
        _writer.Write(escaped);
        _writer.WriteLine("\";");
        WriteLine();
    }

    /// <summary>
    /// Emits the kernel source code directly as inline code in the class body.
    /// The source code already contains a static class wrapper.
    /// </summary>
    private void EmitKernelCodeInline()
    {
        // Write each line of the kernel source with proper indentation.
        // Skip 'using' directives and standalone comment headers — these
        // belong at the file level and are already emitted by EmitHeader.
        using var reader = new StringReader(_compiled.SourceCode);
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("using ", StringComparison.Ordinal)
                || trimmed.StartsWith("// ---", StringComparison.Ordinal)
                || trimmed.StartsWith("// Generated by", StringComparison.Ordinal))
                continue;
            // Skip blank lines that follow stripped directives
            if (trimmed.Length == 0)
                continue;
            WriteLine(line);
        }
        WriteLine();
    }

    #endregion

    #region Constructor

    /// <summary>
    /// Emits the constructor calling base with kernel metadata and platform-specific
    /// arguments.
    /// </summary>
    private void EmitConstructor(
        string className,
        CodeGenerationResult compiled,
        LauncherEmissionContext context)
    {
        // Constructor calling base with explicit metadata
        WriteLine($"public {className}()");
        _indent++;
        WriteLine(": base(");
        _indent++;
        WriteLine($"KernelId,");
        WriteLine($"\"{compiled.EntryPointName}\",");
        WriteLine($"CompiledKernelType.Auto,");
        WriteLine($"CompiledKernelSharedMemoryMode.Static,");
        _compiledKernelEmitter.EmitPlatformConstructorArgs(context);
        _indent--;
        _indent--;
        OpenScope();
        CloseScope();
        WriteLine();
    }

    #endregion

    #region Parameter Analysis

    /// <summary>
    /// Analyzes the entry point's parameters, classifying each for marshaling.
    /// </summary>
    private List<ParameterInfo> AnalyzeParameters(Method entryPoint)
    {
        var result = new List<ParameterInfo>();

        // Skip parameter 0 if it is the thread index. Grouped kernels
        // without a KernelIndex parameter take only real kernel params.
        int startParam = _launch.HasIndexParameter ? 1 : 0;
        var source = entryPoint.Source;
        var managedParameters = source?.GetParameters() ?? [];
        int managedOffset = source?.GetParameterOffset() ?? 0;
        for (int i = startParam; i < entryPoint.NumParameters; i++)
        {
            var param = entryPoint.Parameters[i];

            var kind = AnalyzeParameter(param.Type);
            var csharpType = GetCSharpTypeName(param.Type, kind);

            // Entry point type names come from the post-backend-transform
            // module (CPU backend only).
            var paramIdx = i - startParam;
            var entryPointType = _compiled.EntryPointParamTypeNames is not null
                && paramIdx < _compiled.EntryPointParamTypeNames.Length
                ? _compiled.EntryPointParamTypeNames[paramIdx]
                : null;

            // User field accessors for struct marshaling, paired with the
            // fields of the structure type of the managed parameter
            var fieldAccessors = _launchParamFieldAccessors is not null
                && paramIdx < _launchParamFieldAccessors.Length
                ? _launchParamFieldAccessors[paramIdx]
                : null;
            int managedIndex = i - managedOffset;
            var managedParameter = managedIndex >= 0 &&
                managedIndex < managedParameters.Length
                ? managedParameters[managedIndex]
                : null;

            // User-facing C# type name from the Roslyn frontend (when
            // available); falls back to IR-derived. Resolved here so the
            // KernelArgs struct (emitted before EmitLaunchMethod) can use
            // it for plain-struct parameters whose synthetic
            // <c>Struct_{id}</c> name is never declared.
            var launchType = _launchParamTypeNames is not null
                && paramIdx < _launchParamTypeNames.Length
                ? _launchParamTypeNames[paramIdx]
                : csharpType;

            // Marshaled type lives in the KernelArgs struct. For plain
            // structs we use the user-facing type directly so the field
            // type matches the kernel argument type that the user passes.
            var marshaledType = kind == ParameterKind.StructPlain
                ? launchType
                : GetMarshaledTypeName(param.Type, kind);

            var info = new ParameterInfo
            {
                Index = i,
                Name = $"param_{param.Name}",
                Type = param.Type,
                Kind = kind,
                CSharpTypeName = csharpType,
                MarshaledTypeName = marshaledType,
                EntryPointTypeName = entryPointType,
                ManagedParameter = managedParameter,
                LaunchTypeName = launchType,
            };

            // Pair the user fields of struct parameters that the launcher
            // marshals field by field with the fields of their structure types
            if (param.Type is StructureType structureType &&
                _launcherEmitter.MarshalsFieldByField(info))
            {
                info.UserFieldAccessors = fieldAccessors is null
                    ? UserFieldAccessors.GetFieldNames(structureType)
                    : UserFieldAccessors.Map(
                        structureType,
                        fieldAccessors,
                        managedParameter,
                        param.Location);
            }
            result.Add(info);
        }

        return result;
    }

    /// <summary>
    /// Classifies an IR type into its marshaling kind.
    /// </summary>
    private static ParameterKind AnalyzeParameter(TypeValue type)
    {
        return type switch
        {
            ViewType => ParameterKind.View,
            PointerType => ParameterKind.Pointer,
            StructureType st when st.HasFlags(TypeFlags.ViewDependent) =>
                ParameterKind.StructWithViews,
            StructureType => ParameterKind.StructPlain,
            _ => ParameterKind.Primitive,
        };
    }

    #endregion

    #region Type Name Resolution

    /// <summary>
    /// Returns the C# type name for a parameter in the Launch method signature.
    /// </summary>
    private static string GetCSharpTypeName(TypeValue type, ParameterKind kind)
    {
        return kind switch
        {
            ParameterKind.View => $"ArrayView<{GetElementTypeName((ViewType)type)}>",
            ParameterKind.Pointer => "IntPtr",
            ParameterKind.StructWithViews => GetStructUserTypeName((StructureType)type),
            ParameterKind.StructPlain => GetStructUserTypeName((StructureType)type),
            _ => GetPrimitiveTypeName(type),
        };
    }

    /// <summary>
    /// Returns the marshaled type name for a parameter in the KernelArgs struct.
    /// </summary>
    private string GetMarshaledTypeName(TypeValue type, ParameterKind kind)
    {
        return kind switch
        {
            // Struct-element views: declare the KernelArgs field as
            // ViewImplementation<byte> to match the assignment site, which
            // also uses <byte> (line ~723). The IR struct name (e.g.
            // "struct_613") referenced by GetElementTypeName has no
            // declaration in the C# wrapper file. Same memory layout
            // either way under [StructLayout(Sequential)].
            ParameterKind.View when ((ViewType)type).ElementType is StructureType =>
                "ViewImplementation<byte>",
            ParameterKind.View =>
                $"ViewImplementation<{GetElementTypeName((ViewType)type)}>",
            ParameterKind.Pointer => "IntPtr",
            ParameterKind.StructWithViews =>
                GetMarshaledStructName((StructureType)type),
            ParameterKind.StructPlain =>
                GetStructUserTypeName((StructureType)type),
            _ => GetPrimitiveTypeName(type),
        };
    }

    /// <summary>
    /// Returns the C# primitive type keyword for an IR type.
    /// </summary>
    private static string GetPrimitiveTypeName(TypeValue type)
    {
        return type.BasicValueType switch
        {
            BasicValueType.Int1 => "bool",
            BasicValueType.Int8 => "byte",
            BasicValueType.Int16 => "short",
            BasicValueType.Int32 => "int",
            BasicValueType.Int64 => "long",
            BasicValueType.Float16 => "System.Half",
            BasicValueType.Float32 => "float",
            BasicValueType.Float64 => "double",
            _ => "int",
        };
    }

    /// <summary>
    /// Returns the C# element type name for a view type.
    /// </summary>
    private static string GetElementTypeName(ViewType viewType) =>
        viewType.ElementType is StructureType st
            ? $"struct_{st.Id}"
            : GetPrimitiveTypeName(viewType.ElementType);

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="typeName"/> is a
    /// C# primitive-keyword name (one that supports an explicit
    /// <c>(target)source</c> cast between any pair). Used by the launcher
    /// emitter to decide whether a user-facing parameter type can be
    /// bridged to its IR-flattened type with a plain cast or needs an
    /// <c>Unsafe.BitCast</c> bitwise reinterpret.
    /// </summary>
    private static bool IsPrimitiveCSharpTypeName(string? typeName) =>
        typeName is "bool" or "byte" or "sbyte"
            or "short" or "ushort" or "char"
            or "int" or "uint" or "nint" or "nuint"
            or "long" or "ulong"
            or "System.Half" or "float" or "double";

    /// <summary>
    /// Returns the generated user-facing struct name for a structure type.
    /// </summary>
    private static string GetStructUserTypeName(StructureType st) =>
        $"Struct_{st.Id}";

    /// <summary>
    /// Returns the generated marshaled struct name for a structure type with views.
    /// </summary>
    private string GetMarshaledStructName(StructureType st) =>
        $"Marshaled_{st.Id}";

    #endregion

    #region Marshaled Struct Emission

    /// <summary>
    /// Emits marshaled struct types for all parameters that contain views.
    /// </summary>
    private void EmitMarshaledStructTypes(List<ParameterInfo> parameters)
    {
        var emitted = new HashSet<IR.ValueId>();

        foreach (var param in parameters)
        {
            if (param.Kind != ParameterKind.StructWithViews)
                continue;

            var st = (StructureType)param.Type;
            EmitMarshaledStructType(st, emitted);
        }
    }

    /// <summary>
    /// Emits a single marshaled struct declaration, recursing into nested view-dependent
    /// structs.
    /// </summary>
    private void EmitMarshaledStructType(StructureType st, HashSet<IR.ValueId> emitted)
    {
        if (!emitted.Add(st.Id))
            return;

        for (int i = 0; i < st.NumFields; i++)
        {
            var fieldType = st.Fields[i];
            if (fieldType is StructureType nested &&
                nested.HasFlags(TypeFlags.ViewDependent))
            {
                EmitMarshaledStructType(nested, emitted);
            }
        }

        // Explicit offsets and size of the IR type: it holds the padding of
        // value tuples and nested structures as fields, which the device
        // structure carries as well, so that the arguments of a launch have
        // the same offsets on the host and on the device
        WriteLine($"[StructLayout(LayoutKind.Explicit, Size = {st.Size})]");
        WriteLine($"private unsafe struct {GetMarshaledStructName(st)}");
        OpenScope();

        for (int i = 0; i < st.NumFields; i++)
        {
            var fieldType = st.Fields[i];
            var fieldName = StructureType.GetFieldName(i);
            var fieldTypeName = GetMarshaledFieldTypeName(fieldType);

            WriteLine(
                $"[FieldOffset({st.GetOffset(i)})] public {fieldTypeName} {fieldName};");
        }

        CloseScope();
        WriteLine();
    }

    /// <summary>
    /// Returns the marshaled type name for a struct field, converting views to
    /// ViewImplementation.
    /// </summary>
    private string GetMarshaledFieldTypeName(TypeValue type)
    {
        return type switch
        {
            // For struct-element views, use the user-facing element type
            // in ViewImplementation (same memory layout). The IR struct
            // type name would reference post-backend IDs not declared here.
            ViewType vt when vt.ElementType is StructureType =>
                $"ViewImplementation<byte>",
            ViewType vt =>
                $"ViewImplementation<{GetElementTypeName(vt)}>",
            StructureType st when st.HasFlags(TypeFlags.ViewDependent) =>
                GetMarshaledStructName(st),
            StructureType st => GetStructUserTypeName(st),
            PointerType => "IntPtr",
            _ => GetPrimitiveTypeName(type),
        };
    }

    #endregion

    #region KernelArgs Struct

    /// <summary>
    /// Emits the flat KernelArgs struct used by FlatStructLauncherEmitter backends.
    /// Also emits a <c>KernelArgsSize</c> constant whose value is the exact
    /// CUDA / HIP parameter-buffer size required by the generated device-side
    /// kernel signature. This is NOT the same as <c>sizeof(KernelArgs)</c>:
    /// the C# struct may include trailing padding (e.g. an <c>int</c>
    /// following an 8-byte-aligned struct rounds the C# struct size up to
    /// the next 8-byte boundary), but CUDA's <c>cuLaunchKernel</c> requires
    /// the user buffer size to match the kernel's parameter list size
    /// exactly -- supplying a larger buffer returns
    /// CUDA_ERROR_LAUNCH_OUT_OF_RESOURCES (701). The constant is computed
    /// at codegen time by replaying the marshaled-field layout (views ->
    /// 16-byte ViewImplementation, pointers -> 8-byte IntPtr, structs ->
    /// recursive flat size with C-style internal padding) and stopping at
    /// the end of the final field with no trailing alignment pad.
    /// </summary>
    private void EmitKernelArgsStruct(List<ParameterInfo> parameters)
    {
        WriteLine("[StructLayout(LayoutKind.Sequential)]");
        WriteLine("private unsafe struct KernelArgs");
        OpenScope();

        foreach (var param in parameters)
        {
            WriteLine($"public {param.MarshaledTypeName} {param.Name};");
        }

        // Hidden launch-extent arguments (appended after the kernel's own
        // parameters, matching the device signature).
        // The offsets and the grid dimension of chunked launches follow them.
        var hiddenNames = GetHiddenLaunchParameterNames();
        foreach (var name in hiddenNames)
            WriteLine($"public long {name};");

        CloseScope();
        WriteLine();

        // Emit the exact CUDA-side parameter-buffer size (no trailing pad)
        int argsSize = ComputeKernelArgsSize(parameters);
        foreach (var _ in hiddenNames)
            argsSize = AlignUp(argsSize, sizeof(long)) + sizeof(long);
        WriteLine($"private const int KernelArgsSize = {argsSize};");
        WriteLine();
    }

    /// <summary>
    /// Returns the names of the hidden launch arguments the kernel takes (see
    /// <see cref="EntryPointLaunch.GetHiddenParameterNames"/>).
    /// </summary>
    private List<string> GetHiddenLaunchParameterNames() =>
        _launcherEmitter.PassesLaunchExtents
            ? [.. _launch.GetHiddenParameterNames(
                _launcherEmitter.GuardsUnchunkedLaunches)]
            : [];

    /// <summary>
    /// Computes the total CUDA / HIP parameter-buffer size for the given
    /// parameter list. Each field is placed at its natural marshaled
    /// alignment with C-style internal padding; no trailing alignment pad
    /// is added at the end of the buffer (CUDA's parameter list is a
    /// concatenation of params, not a struct).
    /// </summary>
    private static int ComputeKernelArgsSize(List<ParameterInfo> parameters)
    {
        int offset = 0;
        foreach (var param in parameters)
        {
            var (size, align) = ComputeMarshaledLayout(param.Type, param.Kind);
            offset = AlignUp(offset, align);
            offset += size;
        }
        return offset;
    }

    /// <summary>
    /// Returns (size, align) of a parameter as it appears in the CUDA
    /// parameter buffer. Mirrors <see cref="GetMarshaledTypeName"/>:
    /// views -> 16/8 (ViewImplementation), pointers -> 8/8 (IntPtr),
    /// view-dependent structs -> recursive flat layout, plain structs ->
    /// IR struct layout, primitives -> IR type size/align.
    /// </summary>
    private static (int Size, int Align) ComputeMarshaledLayout(
        TypeValue type,
        ParameterKind kind)
    {
        switch (kind)
        {
            case ParameterKind.View:
                // ViewImplementation<T>: void* Ptr (8) + long Length (8) = 16
                return (16, 8);
            case ParameterKind.Pointer:
                // IntPtr on a 64-bit host -- ILGPUC only targets 64-bit
                // CUDA / ROCm devices today.
                return (8, 8);
            case ParameterKind.StructWithViews:
                return ComputeMarshaledStructLayout((StructureType)type);
            case ParameterKind.StructPlain:
                // Plain structs already lay out identically in C# and in
                // the emitted CUDA C++ struct (no view substitution).
                var plain = (StructureType)type;
                return (plain.Size, plain.Alignment);
            default:
                // Primitives -- TypeValue.Size matches both sizeof(T)
                // in C# and the natural CUDA scalar size.
                return (type.Size, type.Alignment);
        }
    }

    /// <summary>
    /// Returns the (size, align) of a view-dependent marshaled struct, which
    /// are those of its IR type: the marshaled struct places every field at
    /// the offset of the IR type (see <see cref="EmitMarshaledStructType"/>), so
    /// that it has the layout of the device structure, whose padding the IR type
    /// holds (value tuples, nested structures), and tiles in arrays and outer
    /// structs like it.
    /// </summary>
    private static (int Size, int Align) ComputeMarshaledStructLayout(
        StructureType st) => (st.Size, st.Alignment);

    /// <summary>
    /// Returns <paramref name="value"/> rounded up to the next multiple
    /// of <paramref name="alignment"/>. Returns the input unchanged for
    /// non-positive alignment.
    /// </summary>
    private static int AlignUp(int value, int alignment) =>
        alignment <= 1 ? value : (value + alignment - 1) / alignment * alignment;

    #endregion

    #region Launch Method

    /// <summary>
    /// Emits the static Launch method with stream, config, and kernel parameters.
    /// </summary>
    private void EmitLaunchMethod(
        string className,
        List<ParameterInfo> parameters)
    {
        // Multi-dim implicit launches pass the extent per dimension so the
        // launcher can reconstruct Index2D / Index3D.
        int indexDims = _launch.IsImplicit ? _launch.IndexDimensions : 1;

        var sigParams = new List<string>
        {
            "AcceleratorStream stream",
            "KernelConfig config",
            "long userExtent"
        };

        // Add dimension parameters for multi-dim index reconstruction, long
        // for long and int indices alike
        if (indexDims >= 2)
        {
            sigParams.Add("long _dimX");
            sigParams.Add("long _dimY");
        }
        if (indexDims >= 3)
            sigParams.Add("long _dimZ");

        // Use Roslyn-extracted type names when available (matches call site).
        // Fall back to IR-derived names for non-Roslyn-frontend paths.
        // Also store the resolved type name on each ParameterInfo so the
        // launcher emitter can use it for sizeof/ViewImplementation.
        for (int i = 0; i < parameters.Count; i++)
        {
            var param = parameters[i];
            var typeName = _launchParamTypeNames is not null
                && i < _launchParamTypeNames.Length
                ? _launchParamTypeNames[i]
                : param.CSharpTypeName;
            param.LaunchTypeName = typeName;
            sigParams.Add($"{typeName} {param.Name}");
        }

        var paramList = string.Join(",\n        ", sigParams);
        var layoutChecks = GetHostLayoutChecks(parameters);

        WriteLine("[MethodImpl(MethodImplOptions.AggressiveOptimization)]");
        WriteLine("internal static unsafe void Launch(");
        _indent++;
        WriteLine($"{paramList})");
        _indent--;
        OpenScope();
        if (layoutChecks.Count > 0)
            WriteLine("VerifyHostLayouts();");

        var ctx = CreateEmissionContext();
        ctx.IndexDimensions = _launch.IsGrouped
            ? _launch.IndexDimensions
            : indexDims;
        ctx.Launch = _launch;

        // Grouped kernels that take a KernelIndex as their first parameter
        // need the launcher to construct a per-thread KernelIndex struct
        // before calling KernelEntryPoint. The backend surfaces the
        // post-backend-transform struct name via EntryPointIndexTypeName.
        ctx.KernelIndexTypeName = _compiled.EntryPointIndexTypeName;

        _launcherEmitter.EmitLaunchBody(ctx, parameters);

        CloseScope();
        WriteLine();

        if (layoutChecks.Count > 0)
            EmitHostLayoutVerification(layoutChecks);
    }

    /// <summary>
    /// Returns the calls of the verification of the types of the parameters and of
    /// the elements of the views in the parameters whose layout the compiler
    /// measured on its own runtime, such as value tuples. The views in structures
    /// holding views are marshaled field by field, but the kernel reads their
    /// elements at the layout of the compiler as well.
    /// </summary>
    private List<string> GetHostLayoutChecks(List<ParameterInfo> parameters)
    {
        var checks = new List<string>();

        // The synthetic type names of the IR are not declared in user code
        if (_launchParamTypeNames is null)
            return checks;
        var kernelName = SymbolDisplay.FormatLiteral(
            _kernelName ?? _compiled.EntryPointName,
            quote: true);
        foreach (var param in parameters)
        {
            var managedType = param.ManagedParameter?.ParameterType;
            if (managedType is null)
                continue;
            switch (param.Kind)
            {
                case ParameterKind.StructPlain when HasHostLayout(managedType):
                    checks.Add(
                        $"HostLayoutVerifier.Verify({kernelName}, " +
                        $"typeof({param.LaunchTypeName}), " +
                        $"{FormatLayout(managedType)});");
                    break;
                case ParameterKind.View
                    when GetViewElementType(managedType) is { } elementType &&
                        HasHostLayout(elementType):
                    checks.Add(
                        $"HostLayoutVerifier.VerifyViewElement({kernelName}, " +
                        $"typeof({param.LaunchTypeName}), null, " +
                        $"{FormatLayout(elementType)});");
                    break;
                case ParameterKind.StructWithViews:
                    var structure = (StructureType)param.Type;
                    var accessors = param.UserFieldAccessors;
                    for (int i = 0; i < structure.NumFields; ++i)
                    {
                        var accessor = accessors?[i];
                        if (accessor is null || structure.Fields[i] is not ViewType)
                            continue;
                        if (GetViewElementType(
                            HostLayoutVerifier.ResolveField(managedType, accessor))
                            is { } fieldElementType &&
                            HasHostLayout(fieldElementType))
                        {
                            checks.Add(
                                "HostLayoutVerifier.VerifyViewElement(" +
                                $"{kernelName}, typeof({param.LaunchTypeName}), " +
                                $"{SymbolDisplay.FormatLiteral(accessor, true)}, " +
                                $"{FormatLayout(fieldElementType)});");
                        }
                    }
                    break;
            }
        }
        return checks;
    }

    /// <summary>
    /// Returns the element type of the given view type, or null if it is not a view
    /// type.
    /// </summary>
    private static Type? GetViewElementType(Type? viewType) =>
        viewType is { IsGenericType: true }
            ? viewType.GetGenericArguments()[0]
            : null;

    /// <summary>
    /// Returns the layout of the given type on the compiler's runtime as an
    /// expression of the generated code.
    /// </summary>
    private static string FormatLayout(Type type) =>
        "new[] { " +
        string.Join(
            ", ",
            Array.ConvertAll(
                HostLayoutVerifier.Measure(type),
                value => value.ToString(CultureInfo.InvariantCulture))) +
        " }";

    /// <summary>
    /// Returns true if the layout of the given type follows the layout the
    /// compiler measured on its own runtime: value tuples and the structures
    /// that hold them.
    /// </summary>
    private static bool HasHostLayout(Type type) =>
        type.IsValueType && !type.IsPrimitive && !type.IsEnum &&
        (type.IsValueTuple() ||
            Array.Exists(
                type.GetFields(
                    System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.NonPublic),
                field => HasHostLayout(field.FieldType)));

    /// <summary>
    /// Emits the verification that the runtime lays out the given types like the
    /// kernel was compiled for, which runs once before the first launch. The
    /// compiler measures the layout of value tuples on its own runtime, a 64-bit
    /// .NET runtime, which other runtimes may not share. It compares the sizes and
    /// alignments of the types and the offsets of their fields.
    /// </summary>
    private void EmitHostLayoutVerification(List<string> checks)
    {
        WriteLine("private static bool _hostLayoutsVerified;");
        WriteLine();
        WriteLine("private static void VerifyHostLayouts()");
        OpenScope();
        WriteLine("if (_hostLayoutsVerified)");
        _indent++;
        WriteLine("return;");
        _indent--;
        foreach (var check in checks)
            WriteLine(check);
        WriteLine("_hostLayoutsVerified = true;");
        CloseScope();
        WriteLine();
    }

    #endregion

    #region Marshaling Helpers

    /// <summary>
    /// Emits the marshaling block that converts all parameters into the KernelArgs
    /// structure.
    /// </summary>
    private void EmitArgsMarshalingBlock(List<ParameterInfo> parameters)
    {
        WriteLine("var args = new KernelArgs();");

        foreach (var param in parameters)
        {
            switch (param.Kind)
            {
                case ParameterKind.View:
                    var viewType = (ViewType)param.Type;
                    if (viewType.ElementType is StructureType)
                    {
                        // Struct-element view: ViewImplementation<byte> has
                        // no constructor that takes ArrayView<UserStruct>,
                        // so build the (pointer, length) pair via Unsafe —
                        // mirrors EmitStructMarshalingCode's view branch.
                        // Use the basic ArrayView<T> form (the BaseView of
                        // ArrayView1D views) so LoadEffectiveAddress<T> can
                        // infer T;
                        // guard against IsValid==false to avoid taking the
                        // address of a default-initialized view.
                        var baseView = param.BaseViewExpression;
                        WriteLine(
                            $"args.{param.Name} = {baseView}.IsValid" +
                            $" ? new ViewImplementation<byte>(" +
                            $"Unsafe.AsPointer(ref {baseView}" +
                            $".LoadEffectiveAddress()), {baseView}.Length)" +
                            $" : default(ViewImplementation<byte>);");
                    }
                    else
                    {
                        // Use the raw (pointer, length) constructor, which
                        // tolerates element types that differ between the
                        // view of the user (ArrayView<nint>, ArrayView<ushort>)
                        // and the marshaled IR element type (long, short): the
                        // constructor of the view requires the same type.
                        var argElemType = GetElementTypeName(viewType);
                        var plainView = param.BaseViewExpression;
                        WriteLine(
                            $"args.{param.Name} = " +
                            $"new ViewImplementation<{argElemType}>(" +
                            $"{plainView}.IsValid ? " +
                            $"Unsafe.AsPointer(ref {plainView}" +
                            $".LoadEffectiveAddress()) : null, " +
                            $"{plainView}.Length);");
                    }
                    break;

                case ParameterKind.StructWithViews:
                    EmitStructMarshalingCode(
                        (StructureType)param.Type,
                        param.Name,
                        $"args.{param.Name}",
                        param.UserFieldAccessors);
                    break;

                case ParameterKind.StructPlain:
                    // KernelArgs field type IS the user type (set in
                    // AnalyzeParameters), so direct assignment works.
                    WriteLine($"args.{param.Name} = {param.Name};");
                    break;

                default:
                    // Primitive: cast to the marshaled (IR) type to bridge
                    // signedness mismatches like sbyte → byte (IR maps both
                    // Int8 / UInt8 to "byte"). The cast is identity for
                    // matched types.
                    //
                    // User struct flattened to a primitive by IR transforms
                    // (e.g. a single-long closure collapses into a long)
                    // needs a bitwise reinterpret —
                    // a plain `(long)closure` cast does not compile because
                    // there is no user-defined conversion. Detect this by
                    // checking whether the launch type name is a C#
                    // primitive keyword; if not, the user-facing parameter
                    // is still a struct and BitCast is the right bridge.
                    var userIsPrimitive = IsPrimitiveCSharpTypeName(
                        param.LaunchTypeName);
                    if (!userIsPrimitive
                        && param.LaunchTypeName != param.MarshaledTypeName)
                    {
                        WriteLine(
                            $"args.{param.Name} = Unsafe.BitCast<" +
                            $"{param.LaunchTypeName}, " +
                            $"{param.MarshaledTypeName}>({param.Name});");
                    }
                    else
                    {
                        WriteLine(
                            $"args.{param.Name} = " +
                            $"({param.MarshaledTypeName}){param.Name};");
                    }
                    break;
            }
        }

        WriteLine();
    }

    /// <summary>
    /// Recursively emits field-by-field marshaling code for a struct with
    /// views. The destination uses IR-internal field names
    /// (<c>Field0</c>/<c>Field1</c>/...) because it writes into the synthesized
    /// <c>Marshaled_xxx</c> struct. The source uses user-side accessor names
    /// (e.g. <c>BaseView</c>, <c>Extent</c>, <c>Stride</c>) when
    /// <paramref name="userFieldAccessors"/> is provided so that the wrapper
    /// can compile against user-facing types like
    /// <c>ArrayView1D&lt;T, Stride1D.Dense&gt;</c>.
    /// </summary>
    private void EmitStructMarshalingCode(
        StructureType st,
        string sourcePrefix,
        string destPrefix,
        string?[]? userFieldAccessors = null)
    {
        for (int i = 0; i < st.NumFields; i++)
        {
            var fieldType = st.Fields[i];
            var irFieldName = StructureType.GetFieldName(i);
            // Source side uses user-facing accessor; dest stays IR-internal.
            // Fields without a user value, such as padding fields, keep the
            // zeros of the marshaled struct.
            var srcAccessor = userFieldAccessors is null
                ? irFieldName
                : userFieldAccessors[i];
            if (srcAccessor is null)
                continue;
            var src = $"{sourcePrefix}.{srcAccessor}";
            var dst = $"{destPrefix}.{irFieldName}";

            switch (fieldType)
            {
                case ViewType vt:
                    // Always use the raw (ptr, length) constructor: it
                    // tolerates element-type mismatches between the user
                    // view (e.g. ArrayView<uint>) and the marshaled type
                    // (ViewImplementation<int> — IR maps both Int32 and
                    // UInt32 to "int"), and works for struct-element
                    // views (ViewImplementation<byte>) the same way.
                    var marshalElemType = vt.ElementType is StructureType
                        ? "byte"
                        : GetElementTypeName(vt);
                    WriteLine(
                        $"{dst} = {src}.IsValid" +
                        $" ? new ViewImplementation<{marshalElemType}>(" +
                        $"Unsafe.AsPointer(ref {src}.LoadEffectiveAddress()), " +
                        $"{src}.Length)" +
                        $" : default(ViewImplementation<{marshalElemType}>);");
                    break;

                case StructureType nested when
                    nested.HasFlags(TypeFlags.ViewDependent):
                    // Nested view-dependent structs: we don't have
                    // user-side accessors at this level, so fall back to
                    // IR field names — works only when the user nested
                    // type also exposes Field0/1/... (rare).
                    EmitStructMarshalingCode(nested, src, dst);
                    break;

                default:
                    // Use Unsafe.WriteUnaligned to bit-cast the user value
                    // (e.g. LongIndex1D, which has the same memory layout as
                    // long but no implicit conversion) into the IR-typed
                    // marshaled struct field. The user type and IR type
                    // must have compatible sizes; LongIndex1D ↔ long is the
                    // common case for ArrayView*D.Extent.
                    var irTypeName = GetPrimitiveTypeName(fieldType);
                    WriteLine(
                        $"Unsafe.WriteUnaligned(" +
                        $"ref Unsafe.As<{irTypeName}, byte>(ref {dst}), " +
                        $"{src});");
                    break;
            }
        }
    }

    #endregion

    #region Emission Context

    /// <summary>
    /// Creates a <see cref="LauncherEmissionContext"/> bridging this generator's helpers
    /// to platform-specific emitters.
    /// </summary>
    private LauncherEmissionContext CreateEmissionContext() =>
        CreateEmissionContext(_compiled, _effectiveEmbedMode);

    /// <summary>
    /// Creates a <see cref="LauncherEmissionContext"/> for the code of the given
    /// kernel, which is the kernel of this generator or its single-warp variant,
    /// embedded in the given mode.
    /// </summary>
    private LauncherEmissionContext CreateEmissionContext(
        CodeGenerationResult compiled,
        KernelEmbedMode embedMode) =>
        new()
        {
            WriteLine = WriteLine,
            OpenScope = OpenScope,
            CloseScope = CloseScope,
            IncrementIndent = () => _indent++,
            DecrementIndent = () => _indent--,
            EmitArgsMarshalingBlock = EmitArgsMarshalingBlock,
            EmitStructMarshalingCode = EmitStructMarshalingCode,
            GetElementTypeName = GetElementTypeName,
            GetPrimitiveTypeName = GetPrimitiveTypeName,
            GetMarshaledStructName = GetMarshaledStructName,
            KernelClassName = _kernelClassName,
            CompiledKernelInstance = $"{ClassName}.Instance",
            KernelNameLiteral = KernelNameLiteral,
            AcceleratorTypeExpression =
                $"ILGPU.Runtime.AcceleratorType.{_compiledKernelEmitter.AcceleratorType}",
            SimdWidth = _simdWidth,
            BufferPool = compiled.BufferPool,
            ActiveEmbedMode = embedMode,
            EmbedsSource = EmbedsSourceFor(embedMode),
            MathMode = _module.MathMode,
            FusedMultiplyAddMode = _module.FusedMultiplyAddMode,
            FlushToZero = _module.EnableMathFlushToZero,
            NullSafeLocals = _module.EnableMetalNullSafeLocals,
            RequiredFeatures = compiled.RequiredFeatures,
            WarpUsage = compiled.WarpUsage,
            UsesNativeGroupCollectives = compiled.UsesNativeGroupCollectives,
            SingleWarpVariantInstance = _compiled.SingleWarpVariant is not null
                ? $"{ClassName}.{SingleWarpClassName}.Instance"
                : null,
            SingleWarpGroupSize = _compiled.SingleWarpVariant?.GroupSize ?? 0,
        };

    #endregion

    #region Header

    /// <summary>
    /// Emits the file header with standard and backend-specific using directives.
    /// </summary>
    private void EmitHeader()
    {
        // Analyzers skip generated code and the compiler gives it a disabled
        // nullable context, so projects that turn analyzer or nullable
        // warnings into errors build
        WriteLine("// <auto-generated/>");
        WriteLine("// ---------------------------------------------------");
        WriteLine("// Generated by ILGPU Compiler — Compiled Kernel");
        WriteLine("// ---------------------------------------------------");
        WriteLine();
        // CS0164 unreferenced label, CS0649 field never assigned, and
        // CS1717 self-assignment are artifacts of the IR → C# lowering and
        // are benign in generated code — disable them so downstream
        // consumers (samples, user projects) don't get noise.
        WriteLine("#pragma warning disable CS0164, CS0649, CS1717");
        WriteLine();
        WriteLine("using System;");
        WriteLine("using System.Runtime.CompilerServices;");
        WriteLine("using System.Runtime.InteropServices;");
        WriteLine("using ILGPU;");
        WriteLine("using ILGPU.Runtime;");

        // Merge usings from both emitters (deduplicate)
        var allUsings = new HashSet<string>(
            _compiledKernelEmitter.RequiredUsings);
        foreach (var u in _launcherEmitter.RequiredUsings)
            allUsings.Add(u);

        foreach (var u in allUsings)
            WriteLine(u);

        WriteLine();
    }

    #endregion

    #region Text Output Helpers

    /// <summary>
    /// Writes an indented line of source code to the output.
    /// </summary>
    private void WriteLine(string text = "")
    {
        if (!string.IsNullOrEmpty(text))
        {
            for (int i = 0; i < _indent; i++)
                _writer.Write("    ");
            _writer.WriteLine(text);
        }
        else
        {
            _writer.WriteLine();
        }
    }

    /// <summary>
    /// Opens a new brace scope and increments indentation.
    /// </summary>
    private void OpenScope()
    {
        WriteLine("{");
        _indent++;
    }

    /// <summary>
    /// Closes the current brace scope and decrements indentation.
    /// </summary>
    private void CloseScope()
    {
        _indent--;
        WriteLine("}");
    }

    #endregion

    #region IDisposable

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        _writer.Dispose();

        base.Dispose(disposing);
    }


    #endregion
}
