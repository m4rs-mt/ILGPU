// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2017-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Backend.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Resources;
using ILGPU.Runtime;
using ILGPUC.Compilers;
using ILGPUC.Frontend;
using ILGPUC.IR;
using ILGPUC.IR.Analyses;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.IR.Transformations;
using ILGPUC.Roslyn.Analysis;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ILGPUC.Backends;

// These types will be consumed by external test frameworks
#pragma warning disable CA1515 // Consider making public types internal

/// <summary>
/// Represents the general type of a backend.
/// </summary>
public enum BackendType
{
    /// <summary>
    /// A metal backend.
    /// </summary>
    Metal,

    /// <summary>
    /// An OpenCL backend.
    /// </summary>
    OpenCL,

    /// <summary>
    /// A CUDA backend.
    /// </summary>
    Cuda,

    /// <summary>
    /// A ROCm backend.
    /// </summary>
    ROCm,

    /// <summary>
    /// A CPU backend for vectorized CPU execution.
    /// </summary>
    CPU,
}

/// <summary>
/// Represents a general ILGPU backend.
/// </summary>
/// <remarks>
/// Constructs a new generic backend.
/// </remarks>
/// <param name="backendType">The backend type.</param>
/// <param name="acceleratorType">The accelerator type.</param>
/// <param name="capabilities">The supported capabilities.</param>
abstract class Backend(
    BackendType backendType,
    AcceleratorType acceleratorType,
    AcceleratorCapabilities capabilities)
{
    /// <summary>
    /// Returns the associated backend type.
    /// </summary>
    public BackendType BackendType { get; } = backendType;

    /// <summary>
    /// Returns the associated accelerator type.
    /// </summary>
    public AcceleratorType AcceleratorType { get; } = acceleratorType;

    /// <summary>
    /// Returns the current warp size (if available).
    /// </summary>
    public virtual int? CurrentWarpSize { get; }

    /// <summary>
    /// Returns the supported capabilities.
    /// </summary>
    public AcceleratorCapabilities Capabilities { get; } = capabilities;

    /// <summary>
    /// Returns the underlying language configuration.
    /// </summary>
    public abstract LanguageConfiguration LanguageConfiguration { get; }

    /// <summary>
    /// Creates a platform-specific launcher emitter for this backend.
    /// </summary>
    public abstract LauncherEmitter CreateLauncherEmitter();

    /// <summary>
    /// Creates a platform-specific compiled kernel emitter for this backend.
    /// </summary>
    public abstract CompiledKernelEmitter CreateCompiledKernelEmitter();

    /// <summary>
    /// The maximum number of threads in a group of a GPU accelerator.
    /// </summary>
    internal const int MaxNumGPUThreadsPerGroup = 1024;

    /// <summary>
    /// Creates a new architecture specification used to specialize a module for this
    /// backend.
    /// </summary>
    protected abstract ArchitectureSpecification GetArchitectureSpecification();

    /// <summary>
    /// Creates a backend transformer to transform a given module into the right IR shape.
    /// </summary>
    /// <param name="properties">The compilation properties to use.</param>
    /// <param name="launch">
    /// How the entry point of the module is launched, if known.
    /// </param>
    /// <returns>The transformer to be used.</returns>
    public Transformer CreateBackendTransformer(
        CompilationProperties properties,
        EntryPointLaunch? launch = null) =>
        CreateBackendTransformer(GetLaunchSpecification(launch));

    /// <summary>
    /// Returns the architecture specification of this backend for the given
    /// launch.
    /// </summary>
    private ArchitectureSpecification GetLaunchSpecification(
        EntryPointLaunch? launch) =>
        GetArchitectureSpecification() with
        {
            GroupedLaunch = launch?.IsGrouped ?? false,
        };

    /// <summary>
    /// Creates a backend transformer for the given specification.
    /// </summary>
    private static Transformer CreateBackendTransformer(
        ArchitectureSpecification specification)
    {
        var builder = Transformer.CreateBuilder();

        // Specialize for this accelerator and launch
        builder.AddAcceleratorSpecializer(specification);

        // Add general optimizations
        builder.AddBasicOptimizations();

        return builder.ToTransformer();
    }

    /// <summary>
    /// Returns the specification of the single-warp variant of a kernel, which
    /// the generated launcher runs for groups of at most one warp: the
    /// specification of the launch with groups of at most one warp, so that the
    /// group collectives of the variant are warp collectives and its shared
    /// memory is sized for one warp. Only explicitly grouped kernels with a
    /// group reduction, scan, radix sort or broadcast, or a group-level
    /// predicate barrier on Metal, get a variant, on the backends whose warp
    /// size is known at compile time and whose groups can have more than one
    /// warp: CUDA, ROCm, Metal, and the OpenCL targets of one sub-group size
    /// (Intel and AMD; not the generic target, whose sub-group size the driver
    /// picks).
    /// </summary>
    /// <param name="specification">The specification of the launch.</param>
    /// <param name="module">The module before the backend transforms.</param>
    /// <returns>
    /// The specification of the variant, or <see langword="null"/> if the
    /// kernel gets no variant.
    /// </returns>
    private static ArchitectureSpecification? GetSingleWarpVariantSpecification(
        ArchitectureSpecification specification,
        Module module)
    {
        if (specification.AcceleratorType is not (
                AcceleratorType.Cuda or AcceleratorType.ROCm or
                AcceleratorType.Metal or AcceleratorType.OpenCL) ||
            !specification.GroupedLaunch ||
            specification.WarpSize is not int warpSize ||
            specification.SingleWarpGroups ||
            !HasSingleWarpGroupCollectives(specification, module))
        {
            return null;
        }
        return specification with { MaxNumThreadsPerGroup = warpSize };
    }

    /// <summary>
    /// Returns the specification of the fallback variant of a kernel, which
    /// accelerators load instead of the kernel on devices that cannot run it:
    /// the specification of the launch without the native group collectives
    /// that the code of the kernel uses, if the backend has native group
    /// collectives that are optional on its devices. No backend has them by
    /// default.
    /// </summary>
    /// <param name="specification">The specification of the launch.</param>
    /// <param name="result">The generated code of the kernel.</param>
    /// <param name="module">The final module of the kernel.</param>
    /// <returns>
    /// The specification of the variant, or <see langword="null"/> if the
    /// kernel gets no variant.
    /// </returns>
    protected virtual ArchitectureSpecification? GetFallbackVariantSpecification(
        ArchitectureSpecification specification,
        CodeGenerationResult result,
        Module module) =>
        null;

    /// <summary>
    /// Returns true if the given module has a group collective whose lowering
    /// differs in groups of one warp: a group reduction, scan, radix sort or
    /// broadcast, which become warp collectives, or a group-level predicate
    /// barrier on Metal, which lowers it to a group all-reduce. Group barriers
    /// and the native predicate barriers of the other backends are the same in
    /// groups of one warp.
    /// </summary>
    private static bool HasSingleWarpGroupCollectives(
        ArchitectureSpecification specification,
        Module module)
    {
        foreach (var method in module.Methods)
        {
            if (!method.HasImplementation)
                continue;
            foreach (var block in method.Blocks)
            {
                foreach (var entry in block)
                {
                    switch (entry.Value)
                    {
                        case GroupReduce or GroupScan or GroupRadixSort:
                        case Broadcast { Kind: BroadcastKind.GroupLevel }:
                        case PredicateBarrier { Kind: PredicateBarrierKind.GroupLevel }
                            when specification.AcceleratorType == AcceleratorType.Metal:
                            return true;
                    }
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Generates code for the given module.
    /// </summary>
    /// <param name="properties">Compilation properties to use.</param>
    /// <param name="typeInformationManager">Shared type manager to use.</param>
    /// <param name="module">The module to generate code for.</param>
    /// <param name="launch">
    /// How the entry point is launched; derived from the entry point's first
    /// parameter when <see langword="null"/>.
    /// </param>
    /// <returns>The generated code.</returns>
    public CodeGenerationResult GenerateCode(
        CompilationProperties properties,
        TypeInformationManager typeInformationManager,
        Module module,
        EntryPointLaunch? launch = null) =>
        GenerateCode(
            properties,
            typeInformationManager,
            module,
            dumpWriter: null,
            launch: launch);

    /// <summary>
    /// Generates code for the given module, optionally dumping the post-backend-
    /// transform IR to <paramref name="dumpWriter"/>.
    /// </summary>
    /// <param name="properties">Compilation properties to use.</param>
    /// <param name="typeInformationManager">Shared type manager to use.</param>
    /// <param name="module">The module to generate code for.</param>
    /// <param name="dumpWriter">
    /// Optional writer that receives a normalized IR dump after backend-specific
    /// transforms are applied. Pass <see langword="null"/> to skip the dump.
    /// </param>
    /// <param name="dumpFormat">
    /// The IR printer format to use when writing the dump.
    /// Defaults to <see cref="IRPrinterFormat.ILGPU"/>.
    /// </param>
    /// <param name="launch">
    /// How the entry point is launched; derived from the entry point's first
    /// parameter when <see langword="null"/>.
    /// </param>
    /// <param name="singleWarpDumpWriter">
    /// Optional factory of the writer that receives the normalized IR dump of
    /// the single-warp variant of the kernel after backend-specific transforms,
    /// called only if the kernel has a variant.
    /// </param>
    /// <param name="fallbackDumpWriter">
    /// Optional factory of the writer that receives the normalized IR dump of
    /// the fallback variant of the kernel after backend-specific transforms,
    /// called only if the backend generates a fallback variant of the kernel.
    /// </param>
    /// <returns>The generated code.</returns>
    /// <exception cref="KernelCompilationException">
    /// The kernel cannot be compiled for this backend.
    /// </exception>
    /// <exception cref="InternalCompilerException">
    /// The single-warp or fallback variant of the kernel cannot be generated
    /// although the kernel can.
    /// </exception>
    public CodeGenerationResult GenerateCode(
        CompilationProperties properties,
        TypeInformationManager typeInformationManager,
        Module module,
        TextWriter? dumpWriter,
        IRPrinterFormat dumpFormat = IRPrinterFormat.ILGPU,
        EntryPointLaunch? launch = null,
        Func<TextWriter?>? singleWarpDumpWriter = null,
        Func<TextWriter?>? fallbackDumpWriter = null)
    {
        var entryPointLaunch = EntryPointLaunch.Resolve(module, launch);
        var specification = GetLaunchSpecification(entryPointLaunch);
        var result = GenerateCode(
            properties,
            typeInformationManager,
            module,
            specification,
            entryPointLaunch,
            dumpWriter,
            dumpFormat,
            out var finalModule);

        // The variants are generated from the same module after the kernel, so
        // that the code of the kernel does not depend on them
        if (properties.EnableFallbackVariants &&
            GetFallbackVariantSpecification(specification, result, finalModule) is
                { } fallbackSpecification)
        {
            var fallback = GenerateVariant(
                properties,
                typeInformationManager,
                module,
                fallbackSpecification,
                entryPointLaunch,
                fallbackDumpWriter,
                dumpFormat,
                finalModule,
                CreateFallbackVariantException);

            // A variant that still uses native group collectives, such as group
            // broadcasts, cannot run on the devices it is for
            if (!fallback.UsesNativeGroupCollectives &&
                fallback.SourceCode != result.SourceCode)
            {
                result = result with { FallbackVariant = new(fallback) };
            }
        }

        if (!properties.EnableSingleWarpVariants ||
            GetSingleWarpVariantSpecification(specification, module) is not
                { } variantSpecification)
        {
            return result;
        }
        var variant = GenerateSingleWarpVariant(
            properties,
            typeInformationManager,
            module,
            variantSpecification,
            entryPointLaunch,
            singleWarpDumpWriter,
            dumpFormat,
            finalModule);

        // A variant without differences to the kernel is of no use, as when its
        // collectives are removed later
        return variant.SourceCode == result.SourceCode
            ? result
            : result with
            {
                SingleWarpVariant = new(
                    variant,
                    variantSpecification.MaxNumThreadsPerGroup),
            };
    }

    /// <summary>
    /// Generates the code of the given module for the given specification.
    /// </summary>
    private CodeGenerationResult GenerateCode(
        CompilationProperties properties,
        TypeInformationManager typeInformationManager,
        Module module,
        ArchitectureSpecification specification,
        EntryPointLaunch launch,
        TextWriter? dumpWriter,
        IRPrinterFormat dumpFormat,
        out Module finalModule)
    {
        var transformer = CreateBackendTransformer(specification);
        finalModule = transformer.Apply(properties, typeInformationManager, module);

        if (dumpWriter is not null)
        {
            finalModule.Dump(
                dumpWriter,
                IRDumpMode.Normalized,
                format: dumpFormat,
                point: IRDumpPoint.AfterBackendTransforms,
                annotation: $"backend: {BackendType}  " +
                $"opt: {properties.OptimizationLevel}");
        }

        if (!LanguageConfiguration.SupportsFeature(LanguageFeature.ExternalFunctions))
            VerifyNoExternalFunctions(finalModule);
        if (!LanguageConfiguration.SupportsFeature(LanguageFeature.GenericAddressSpace))
            VerifyNoGenericAddressSpaces(finalModule);
        else if (!LanguageConfiguration.SupportsFeature(
            LanguageFeature.GenericLocalAtomics))
        {
            VerifyNoGenericLocalAtomics(finalModule);
        }
        if (!LanguageConfiguration.SupportsFeature(LanguageFeature.Recursion))
            VerifyNoRecursion(finalModule);
        ArrayBufferVerifier.Verify(finalModule);

        var warning = VerifyParameterLimit(
            finalModule,
            launch,
            out int? largeParameterBytes);
        var result = GenerateCode(finalModule, launch) with
        {
            LargeParameterBytes = largeParameterBytes,
            MaxNumThreadsPerGroup = GetMaxNumThreadsPerGroup(
                finalModule,
                specification),
        };
        return warning is null
            ? result
            : result with { Warnings = [.. result.Warnings ?? [], warning] };
    }

    /// <summary>
    /// Generates the code of the single-warp variant of a kernel. The variant
    /// runs for the groups of at most one warp, so it reports this group size as
    /// its maximum even without shared memory, and it must take the parameters of
    /// the kernel, whose launcher passes the arguments to both.
    /// </summary>
    /// <exception cref="InternalCompilerException">
    /// The variant cannot be generated, or its parameters differ from the ones of
    /// the kernel.
    /// </exception>
    private CodeGenerationResult GenerateSingleWarpVariant(
        CompilationProperties properties,
        TypeInformationManager typeInformationManager,
        Module module,
        ArchitectureSpecification specification,
        EntryPointLaunch launch,
        Func<TextWriter?>? dumpWriter,
        IRPrinterFormat dumpFormat,
        Module kernelModule)
    {
        var result = GenerateVariant(
            properties,
            typeInformationManager,
            module,
            specification,
            launch,
            dumpWriter,
            dumpFormat,
            kernelModule,
            CreateSingleWarpVariantException);
        return result with
        {
            MaxNumThreadsPerGroup = specification.MaxNumThreadsPerGroup,
        };
    }

    /// <summary>
    /// Generates the code of a variant of a kernel for the given specification,
    /// which must take the parameters of the kernel, whose launcher passes the
    /// arguments to both.
    /// </summary>
    /// <param name="properties">Compilation properties to use.</param>
    /// <param name="typeInformationManager">Shared type manager to use.</param>
    /// <param name="module">The module before the backend transforms.</param>
    /// <param name="specification">The specification of the variant.</param>
    /// <param name="launch">How the entry point is launched.</param>
    /// <param name="dumpWriter">
    /// Optional factory of the writer of the IR dump of the variant.
    /// </param>
    /// <param name="dumpFormat">The IR printer format of the dump.</param>
    /// <param name="kernelModule">The final module of the kernel.</param>
    /// <param name="createException">
    /// Creates the exception reporting that the variant of the kernel with the
    /// given name cannot be generated, for the given reason and inner exception.
    /// </param>
    /// <exception cref="InternalCompilerException">
    /// The variant cannot be generated, or its parameters differ from the ones of
    /// the kernel.
    /// </exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Every failure of the variant is a compiler error")]
    private CodeGenerationResult GenerateVariant(
        CompilationProperties properties,
        TypeInformationManager typeInformationManager,
        Module module,
        ArchitectureSpecification specification,
        EntryPointLaunch launch,
        Func<TextWriter?>? dumpWriter,
        IRPrinterFormat dumpFormat,
        Module kernelModule,
        Func<string, string, Exception?, InternalCompilerException> createException)
    {
        var kernelName = module.EntryPoint?.Name ?? string.Empty;
        CodeGenerationResult result;
        Module finalModule;
        try
        {
            using var writer = dumpWriter?.Invoke();
            result = GenerateCode(
                properties,
                typeInformationManager,
                module,
                specification,
                launch,
                writer,
                dumpFormat,
                out finalModule);
        }
        catch (Exception exception)
        {
            throw createException(kernelName, exception.Message, exception);
        }
        if (!HaveSameParameters(kernelModule, finalModule))
        {
            throw createException(
                kernelName,
                "its parameters differ from the parameters of the kernel",
                null);
        }
        return result;
    }

    /// <summary>
    /// Creates the exception reporting that the single-warp variant of a kernel
    /// cannot be generated or compiled.
    /// </summary>
    /// <param name="kernelName">The name of the kernel.</param>
    /// <param name="reason">Why the variant cannot be generated or compiled.</param>
    /// <param name="innerException">The exception of the failure, if any.</param>
    internal InternalCompilerException CreateSingleWarpVariantException(
        string kernelName,
        string reason,
        Exception? innerException)
    {
        var message = string.Format(
            CultureInfo.InvariantCulture,
            "The single-warp variant of kernel '{0}' for {1} cannot be compiled, " +
            "although the kernel can: {2} This is a compiler error. Compile " +
            "without single-warp variants (--single-warp-variants false, or the " +
            "ILGPUSingleWarpVariants MSBuild property) to work around it.",
            kernelName,
            BackendType,
            reason.TrimEnd('.') + ".");
        return innerException is null
            ? new InternalCompilerException(message)
            : new InternalCompilerException(message, innerException);
    }

    /// <summary>
    /// Creates the exception reporting that the fallback variant of a kernel
    /// cannot be generated or compiled.
    /// </summary>
    /// <param name="kernelName">The name of the kernel.</param>
    /// <param name="reason">Why the variant cannot be generated or compiled.</param>
    /// <param name="innerException">The exception of the failure, if any.</param>
    internal InternalCompilerException CreateFallbackVariantException(
        string kernelName,
        string reason,
        Exception? innerException)
    {
        var message = string.Format(
            CultureInfo.InvariantCulture,
            "The fallback variant of kernel '{0}' for {1} cannot be compiled, " +
            "although the kernel can: {2} This is a compiler error. Compile " +
            "without fallback variants (--fallback-variants false, or the " +
            "ILGPUFallbackVariants MSBuild property) to work around it.",
            kernelName,
            BackendType,
            reason.TrimEnd('.') + ".");
        return innerException is null
            ? new InternalCompilerException(message)
            : new InternalCompilerException(message, innerException);
    }

    /// <summary>
    /// Returns true if the entry points of both modules take parameters of the
    /// same types, so that one launcher passes the arguments to both.
    /// </summary>
    private static bool HaveSameParameters(Module first, Module second)
    {
        var firstEntryPoint = first.EntryPoint;
        var secondEntryPoint = second.EntryPoint;
        if (firstEntryPoint is null || secondEntryPoint is null)
            return firstEntryPoint == secondEntryPoint;
        if (firstEntryPoint.NumParameters != secondEntryPoint.NumParameters)
            return false;
        for (int i = 0; i < firstEntryPoint.NumParameters; ++i)
        {
            if (!firstEntryPoint.Parameters[i].Type.Equals(
                secondEntryPoint.Parameters[i].Type))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Returns the maximum number of threads per group of the given specification
    /// if the given module uses shared memory, which can be sized for every thread
    /// or every warp of the largest group (group-wide collectives and
    /// <c>Group.GetSharedMemoryPerThread</c>, for example), or
    /// <see langword="null"/> otherwise.
    /// </summary>
    /// <param name="module">The final module after all transformations.</param>
    /// <param name="specification">The specification of the module.</param>
    private static int? GetMaxNumThreadsPerGroup(
        Module module,
        ArchitectureSpecification specification)
    {
        foreach (var global in module.Globals)
        {
            if (global.AddressSpace == MemoryAddressSpace.Shared)
                return specification.MaxNumThreadsPerGroup;
        }
        return null;
    }

    /// <summary>
    /// Rejects calls to external methods with an <c>[External]</c> name, such as the
    /// <c>CudaLibDevice</c> functions, which call functions of the CUDA math API
    /// that this backend does not provide. Calls in code that checks
    /// <c>CudaLibDevice.IsSupported</c> are removed before this check.
    /// </summary>
    /// <param name="module">The final module after all transformations.</param>
    private void VerifyNoExternalFunctions(Module module)
    {
        foreach (var method in module.Methods)
        {
            if (!method.HasImplementation)
                continue;
            method.ForEachValue<MethodCall>(call =>
            {
                if (call.Target.ExternalName is not { } name)
                    return;
                throw new KernelCompilationException(
                    KernelDiagnostic.UnsupportedConstructId,
                    string.Format(
                        ErrorMessages.KernelDiagnosticExternalFunction,
                        call.Target.Source is { } source
                            ? FrontendDisplay.Format(source)
                            : call.Target.Name,
                        name,
                        BackendType),
                    call.Location);
            });
        }
    }

    /// <summary>
    /// Rejects kernels whose parameters exceed the hard parameter limit of the
    /// backend (see <see cref="LanguageConfiguration.ParameterLimit"/>),
    /// counting the hidden launch parameters, or warns about kernels whose
    /// parameters exceed the portable limit that every device supports. The
    /// diagnostic is located at the kernel method, which builds report at the
    /// launch site of the kernel.
    /// </summary>
    /// <param name="module">The final module after all transformations.</param>
    /// <param name="launch">How the entry point is launched.</param>
    /// <param name="largeParameterBytes">
    /// Receives the bytes of the parameters if they exceed the portable limit.
    /// </param>
    /// <returns>The warning about the parameters, if any.</returns>
    private KernelCompilationWarning? VerifyParameterLimit(
        Module module,
        EntryPointLaunch launch,
        out int? largeParameterBytes)
    {
        largeParameterBytes = null;
        if (LanguageConfiguration.ParameterLimit is not { } limit)
            return null;

        int total = CountParameters(module, launch, limit, out int hidden);
        if (total <= limit.PortableLimit)
            return null;

        var entryPoint = module.EntryPoint;
        string unit = limit.CountsBuffers ? "buffers" : "bytes";
        if (total <= limit.HardLimit)
        {
            if (!limit.CountsBuffers)
                largeParameterBytes = total;
            return new KernelCompilationWarning(
                KernelDiagnostic.ParameterSizeId,
                string.Format(
                    CultureInfo.InvariantCulture,
                    ErrorMessages.KernelDiagnosticParameterSize,
                    GetDisplayName(entryPoint),
                    total,
                    limit.PortableLimit,
                    BackendType,
                    limit.PortableDetail),
                entryPoint.Location);
        }

        var message = string.Format(
            CultureInfo.InvariantCulture,
            ErrorMessages.KernelDiagnosticParameterLimit,
            GetDisplayName(entryPoint),
            total,
            unit,
            limit.HardLimit,
            BackendType);

        // Suggest 32-bit launch indices if the hidden launch values of 64-bit
        // launch indices push the kernel over the limit
        var narrowLaunch = launch with { Uses32BitIndices = true };
        if (!launch.Uses32BitIndices &&
            CountParameters(module, narrowLaunch, limit, out _) <= limit.HardLimit)
        {
            message += " " + string.Format(
                CultureInfo.InvariantCulture,
                ErrorMessages.KernelDiagnosticParameterLimitLaunchIndices,
                hidden,
                unit);
        }
        throw new KernelCompilationException(
            KernelDiagnostic.ParameterLimitId,
            message,
            entryPoint.Location);
    }

    /// <summary>
    /// Counts the kernel parameters of the entry point in the unit of the given
    /// limit: buffers or bytes, including the hidden launch parameters.
    /// </summary>
    /// <param name="module">The final module after all transformations.</param>
    /// <param name="launch">How the entry point is launched.</param>
    /// <param name="limit">The parameter limit of the backend.</param>
    /// <param name="hidden">Receives the part of the hidden parameters.</param>
    /// <returns>The number of buffers or bytes of the parameters.</returns>
    private int CountParameters(
        Module module,
        EntryPointLaunch launch,
        KernelParameterLimit limit,
        out int hidden)
    {
        var config = LanguageConfiguration;
        var entryPoint = module.EntryPoint;
        bool skipsIndex = config.SkipsIndexParameter && launch.HasIndexParameter;
        int total = 0;
        foreach (var param in entryPoint.Parameters)
        {
            if (skipsIndex && param.Index == 0)
                continue;
            if (limit.CountsBuffers)
            {
                ++total;
                continue;
            }
            var (size, alignment) = config.GetKernelParameterLayout(param.Type);
            total = (total + alignment - 1) / alignment * alignment + size;
        }

        // The hidden launch parameters are longs, packed into one buffer or
        // trailing the kernel's own parameters
        int numHidden = config.SkipsIndexParameter &&
            config.LaunchExtentTypeName is not null
            ? launch.GetHiddenParameterNames(config.GuardsUnchunkedLaunches).Count()
            : 0;
        if (numHidden < 1)
            hidden = 0;
        else if (limit.CountsBuffers)
            hidden = config.FormatPackedLaunchParameter(0) is null ? numHidden : 1;
        else
        {
            int aligned = (total + sizeof(long) - 1) / sizeof(long) * sizeof(long);
            hidden = aligned - total + numHidden * sizeof(long);
        }
        return total + hidden;
    }

    /// <summary>
    /// Rejects recursive calls, which this backend cannot run. The methods of a
    /// call cycle are never inlined, so the cycle remains unless optimization
    /// removes the calls that close it.
    /// </summary>
    /// <param name="module">The final module after all transformations.</param>
    private void VerifyNoRecursion(Module module)
    {
        var cycles = CallCycle.FindAll(module.Methods.ToArray());
        if (cycles.Count < 1)
            return;

        var cycle = cycles[0];
        throw new KernelCompilationException(
            KernelDiagnostic.UnsupportedRecursionId,
            string.Format(
                ErrorMessages.KernelDiagnosticUnsupportedRecursion,
                cycle.FormatMethodNames(),
                BackendType),
            cycle.Calls[0].Location);
    }

    /// <summary>
    /// Rejects atomic operations on generic pointers that can point to thread-local
    /// memory, which this backend has no atomic instructions for: atomic operations
    /// on pointers into the local address space have been lowered to plain
    /// read-modify-write operations (see <see cref="LowerLocalAtomics"/>), but a
    /// pointer that can point to local and other memory, such as the reference
    /// parameter of a helper method that is called with both, remains generic.
    /// </summary>
    /// <param name="module">The final module after all transformations.</param>
    private void VerifyNoGenericLocalAtomics(Module module)
    {
        AddressSpaceResults? results = null;
        foreach (var method in module.Methods)
        {
            if (!method.HasImplementation)
                continue;
            method.ForEachValue<AtomicValue>(atomic =>
            {
                if (atomic.TargetAddressSpace != MemoryAddressSpace.Generic)
                    return;
                results ??= PointerAddressSpaces.AnalyzeModule(
                    module.EntryPoint,
                    PointerAddressSpaces.AnalysisFlags.IgnoreGenericAddressSpace);
                if ((results.Value[atomic.Target].Flags & AddressSpaceFlags.Local) ==
                    AddressSpaceFlags.None)
                {
                    return;
                }
                throw new KernelCompilationException(
                    KernelDiagnostic.UnsupportedConstructId,
                    string.Format(
                        ErrorMessages.KernelDiagnosticGenericLocalAtomic,
                        GetDisplayName(method),
                        BackendType),
                    atomic.Location);
            });
        }
    }

    /// <summary>
    /// Rejects generic pointers and references into shared or local memory,
    /// which this backend cannot express: they remain generic when they can
    /// point to several address spaces, are returned by a helper method or are
    /// stored to memory. Generic pointers into global memory or with an unknown
    /// address space (for example, pointers loaded from memory) are emitted in
    /// the backend's default (global) address space and are not rejected.
    /// </summary>
    /// <remarks>
    /// Comparisons and generic pointers merged with pointers of unknown origin
    /// are verified last: once no pointer into shared or local memory is stored
    /// in memory that holds generic pointers, held in a generic structure field
    /// or passed across methods as a generic pointer, generic pointers of
    /// unknown origin point to global memory.
    /// </remarks>
    /// <param name="module">The final module after all transformations.</param>
    private void VerifyNoGenericAddressSpaces(Module module)
    {
        var results = PointerAddressSpaces.AnalyzeModule(
            module.EntryPoint,
            PointerAddressSpaces.AnalysisFlags.IgnoreGenericAddressSpace);
        var visited = new HashSet<Value>();
        var worklist = new Stack<Value>();
        var addresses = new IntegerAddresses(module, results);
        var deferred = new List<(Method Method, Value Value)>();
        foreach (var method in module.Methods)
        {
            if (!method.HasImplementation)
                continue;

            foreach (var param in method.Parameters)
                VerifyNotGeneric(module, results, method, param);

            // Pure values and returned values are not part of the value chain
            // of any block: reach them as operands
            foreach (var block in method.Blocks)
            {
                foreach (var value in block)
                    worklist.Push(value);
                if (block.TerminationValue is { } terminationValue)
                    worklist.Push(terminationValue);
            }
            while (worklist.TryPop(out var value))
            {
                if (value is Method or TypeValue or BasicBlock || !visited.Add(value))
                    continue;
                VerifyNotGeneric(module, results, method, value);
                if (value is Store store)
                    VerifyNotStoredGeneric(module, results, method, store);
                if (addresses.TryGetAddressInteger(value, out var integer))
                {
                    VerifyIntegerPointer(
                        addresses,
                        method,
                        integer,
                        value.Location);
                }
                // Structure values are verified completely above: the verification
                // of their fields does not depend on the origin of generic pointers
                if (value is CompareValue ||
                    (value.Type is not StructureType &&
                    (results[value].Flags & AddressSpaceFlags.Generic) !=
                    AddressSpaceFlags.None))
                {
                    deferred.Add((method, value));
                }
                foreach (var operand in value.Values)
                    worklist.Push(operand);
            }
        }
        foreach (var (method, value) in deferred)
        {
            if (value is CompareValue compare)
                VerifyPointerComparison(results, method, compare);
            else
                VerifyNotGeneric(module, results, method, value, unknownIsGlobal: true);
        }
    }

    /// <summary>
    /// Throws if the given generic pointer or view can point to shared or local
    /// memory in a way the target cannot express: it can point to several
    /// address spaces, or it crosses a method boundary as a parameter or call
    /// result. A generic value that provably points into a single address space
    /// inside a method is emitted in that address space, except phis created
    /// after address space inference, which are emitted as pointers to global
    /// memory. Generic fields of structure values are emitted as pointers to
    /// global memory and must not point to shared or local memory.
    /// </summary>
    /// <param name="module">The final module.</param>
    /// <param name="results">The address spaces of all values.</param>
    /// <param name="method">The method of the value.</param>
    /// <param name="value">The value to verify.</param>
    /// <param name="unknownIsGlobal">
    /// True if pointers of unknown origin point to global memory, which holds
    /// once all other values have been verified.
    /// </param>
    private void VerifyNotGeneric(
        Module module,
        AddressSpaceResults results,
        Method method,
        Value value,
        bool unknownIsGlobal = false)
    {
        if (value.Type is StructureType structureType)
        {
            VerifyGenericFields(module, results, method, value, structureType);
            return;
        }
        if (value.Type is not AddressSpaceType
            {
                AddressSpace: MemoryAddressSpace.Generic
            })
        {
            return;
        }

        const AddressSpaceFlags Spaces = AddressSpaceFlags.Global |
            AddressSpaceFlags.Shared | AddressSpaceFlags.Local;
        var flags = (unknownIsGlobal
            ? GetKnownSpaces(results, value)
            : results[value].Flags) & Spaces;
        if ((flags & (AddressSpaceFlags.Shared | AddressSpaceFlags.Local)) ==
            AddressSpaceFlags.None)
        {
            return;
        }

        bool severalSpaces = (flags & (flags - 1)) != AddressSpaceFlags.None;
        bool crossesMethod = value is Parameter || IsPassedAcrossMethods(value);
        string reason;
        if (severalSpaces)
        {
            reason = $"can point to {FormatSpaces(flags)} memory";
        }
        else if (crossesMethod)
        {
            reason = $"points to {FormatSpaces(flags)} memory but is passed to or " +
                "returned from a helper method as a generic pointer";
        }
        else if (value is PhiValue &&
            (unknownIsGlobal ||
            (results[value].Flags & AddressSpaceFlags.Generic) ==
            AddressSpaceFlags.None))
        {
            // Address space inference specializes the phis that point into a
            // single address space, but not the phis that SSA construction
            // creates after it from allocations holding generic pointers, such
            // as the phis of a structure local at O0 once the helpers taking
            // its address have been inlined: they are emitted as pointers to
            // global memory
            reason = $"points to {FormatSpaces(flags)} memory but is stored to " +
                "memory as a generic pointer";
        }
        else
        {
            return;
        }

        throw GetGenericPointerException(
            module,
            method,
            GetSourceLocation(value),
            reason);
    }

    /// <summary>
    /// Throws if the given store writes a generic pointer or view into shared or
    /// local memory to memory, directly or as a structure field: a pointer loaded
    /// from memory points into the backend's default (global) address space.
    /// </summary>
    private void VerifyNotStoredGeneric(
        Module module,
        AddressSpaceResults results,
        Method method,
        Store store)
    {
        static bool IsGeneric(TypeValue type) =>
            type is AddressSpaceType
            {
                AddressSpace: MemoryAddressSpace.Generic
            };

        var value = store.Value;
        var info = results.GetAnalysisValue(value);
        var flags = AddressSpaceFlags.None;
        if (IsGeneric(value.Type))
        {
            flags = info.Data.Flags;
        }
        else if (value.Type is StructureType structureType)
        {
            for (int i = 0; i < structureType.NumFields; ++i)
            {
                if (!IsGeneric(structureType[i]))
                    continue;
                flags |= info.IsStructure && i < info.NumFields
                    ? info[i].Flags
                    : info.Data.Flags;
            }
        }

        flags &= AddressSpaceFlags.Shared | AddressSpaceFlags.Local;
        if (flags == AddressSpaceFlags.None)
            return;

        throw GetGenericPointerException(
            module,
            method,
            store.Location,
            $"points to {FormatSpaces(flags)} memory but is stored to memory " +
            "as a generic pointer");
    }

    /// <summary>
    /// Throws if the given structure value holds a pointer or reference into
    /// shared or local memory in a generic field, which the backend emits as a
    /// pointer into its default (global) address space.
    /// </summary>
    private void VerifyGenericFields(
        Module module,
        AddressSpaceResults results,
        Method method,
        Value value,
        StructureType structureType)
    {
        var flags = GetGenericFieldSpaces(results, value, structureType);
        if (flags == AddressSpaceFlags.None)
            return;
        throw GetGenericPointerException(
            module,
            method,
            GetSourceLocation(value),
            $"points to {FormatSpaces(flags)} memory but is held in a structure " +
            "field that holds generic pointers");
    }

    /// <summary>
    /// The address spaces that generic pointers cannot point into on this
    /// backend.
    /// </summary>
    private const AddressSpaceFlags SharedOrLocal =
        AddressSpaceFlags.Shared | AddressSpaceFlags.Local;

    /// <summary>
    /// Returns the shared and local address spaces that the generic pointer and
    /// view fields of the given structure value can point into.
    /// </summary>
    private static AddressSpaceFlags GetGenericFieldSpaces(
        AddressSpaceResults results,
        Value value,
        StructureType structureType)
    {
        var analysis = results.GetAnalysisValue(value);
        var flags = AddressSpaceFlags.None;
        for (int i = 0; i < structureType.NumFields; ++i)
        {
            if (structureType[i] is AddressSpaceType
                {
                    AddressSpace: MemoryAddressSpace.Generic
                })
            {
                flags |= analysis.IsStructure && i < analysis.NumFields
                    ? analysis[i].Flags
                    : analysis.Data.Flags;
            }
        }
        return flags & SharedOrLocal;
    }

    /// <summary>
    /// Returns the source location of the given value or, for values without
    /// one, such as phis, the source location of the first of its users or
    /// operands that has one.
    /// </summary>
    private static Location GetSourceLocation(Value value)
    {
        if (value.Location is FileLocation)
            return value.Location;
        foreach (var use in value.Uses)
        {
            if (use.Target.Location is FileLocation location)
                return location;
        }
        foreach (var operand in value.Values)
        {
            if (operand.Location is FileLocation location)
                return location;
        }
        return value.Location;
    }

    /// <summary>
    /// Returns the exception rejecting a generic pointer or reference of the
    /// given method for the given reason.
    /// </summary>
    private KernelCompilationException GetGenericPointerException(
        Module module,
        Method method,
        Location location,
        string reason)
    {
        var kernel = module.EntryPoint;
        var where = method == kernel
            ? string.Empty
            : $" in '{GetDisplayName(method)}'";
        return new KernelCompilationException(
            KernelDiagnostic.GenericPointerId,
            $"Kernel '{GetDisplayName(kernel)}': a pointer or reference{where} " +
            $"{reason}. {BackendType} does not support generic pointers; make " +
            "each pointer or reference point into a single address space.",
            location);
    }

    /// <summary>
    /// Throws if the given integer, which becomes an address, holds the address
    /// of shared or local memory (see
    /// <see cref="IntegerAddresses.GetLocalSpaces(Value)"/>).
    /// </summary>
    private void VerifyIntegerPointer(
        IntegerAddresses addresses,
        Method method,
        Value integer,
        Location location)
    {
        var flags = addresses.GetLocalSpaces(integer);
        if (flags == AddressSpaceFlags.None)
            return;

        throw new KernelCompilationException(
            KernelDiagnostic.IntegerToPointerId,
            string.Format(
                CultureInfo.InvariantCulture,
                ErrorMessages.KernelDiagnosticIntegerToPointer,
                GetDisplayName(method),
                FormatSpaces(flags),
                BackendType),
            location);
    }

    /// <summary>
    /// Throws if the given comparison compares pointers into different address
    /// spaces. Without generic pointers, addresses in different address spaces
    /// can be equal. Pointers of unknown origin are treated as pointers to
    /// global memory.
    /// Null pointers point into no address space and can be compared with any
    /// pointer.
    /// </summary>
    private void VerifyPointerComparison(
        AddressSpaceResults results,
        Method method,
        CompareValue compare)
    {
        if (compare.Left.Type is not PointerType)
            return;

        var left = GetKnownSpaces(results, compare.Left);
        var right = GetKnownSpaces(results, compare.Right);
        if (left == AddressSpaceFlags.None || right == AddressSpaceFlags.None ||
            left == right)
        {
            return;
        }

        throw new KernelCompilationException(
            KernelDiagnostic.PointerComparisonId,
            string.Format(
                CultureInfo.InvariantCulture,
                ErrorMessages.KernelDiagnosticPointerComparison,
                GetDisplayName(method),
                FormatSpaces(left),
                FormatSpaces(right),
                BackendType),
            compare.Location);
    }

    /// <summary>
    /// Returns the address spaces the given pointer can point into, where
    /// pointers of unknown origin are treated as pointers into global memory
    /// (see <see cref="VerifyNoGenericAddressSpaces"/>).
    /// </summary>
    private static AddressSpaceFlags GetKnownSpaces(
        AddressSpaceResults results,
        Value pointer)
    {
        var flags = results[pointer].Flags;
        if ((flags & AddressSpaceFlags.Generic) != AddressSpaceFlags.None)
            flags = (flags & ~AddressSpaceFlags.Generic) | AddressSpaceFlags.Global;
        return flags;
    }

    /// <summary>
    /// Returns true if the given value is returned from its method or passed to
    /// a called method.
    /// </summary>
    private static bool IsPassedAcrossMethods(Value value)
    {
        foreach (Use use in value.Uses)
        {
            if (use.Target is MethodCall ||
                use.Target is BasicBlock
                {
                    TerminationKind: BlockTerminationKind.Return
                })
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Returns the address spaces of the given flags as a readable list.
    /// </summary>
    private static string FormatSpaces(AddressSpaceFlags flags) =>
        string.Join(
            " and ",
            new[]
            {
                (AddressSpaceFlags.Global, "global"),
                (AddressSpaceFlags.Shared, "shared"),
                (AddressSpaceFlags.Local, "local"),
            }
            .Where(space => (flags & space.Item1) != AddressSpaceFlags.None)
            .Select(space => space.Item2));

    /// <summary>
    /// Returns the user-facing name of a method.
    /// </summary>
    private static string GetDisplayName(Method method) =>
        method.Source is { } source
            ? $"{source.DeclaringType?.Name}.{source.Name}".TrimStart('.')
            : method.Name;

    /// <summary>
    /// Generates code for the given module.
    /// </summary>
    /// <param name="module">The module to generate code for.</param>
    /// <param name="launch">How the entry point is launched.</param>
    /// <returns>The generated code.</returns>
    /// <remarks>
    /// The group limit of the kernel is attached to the result by the caller of
    /// this method, so overrides do not need to set it.
    /// </remarks>
    protected virtual CodeGenerationResult GenerateCode(
        Module module,
        EntryPointLaunch launch)
    {
        var codeGenerator = new CodeGenerator(module, LanguageConfiguration, launch);
        return codeGenerator.GenerateCode();
    }

    /// <summary>
    /// Compiles generated source code into a platform binary using the given compiler
    /// manager.
    /// </summary>
    /// <typeparam name="TManager">
    /// A type that implements <see cref="ICompilerManager"/>.
    /// </typeparam>
    /// <param name="source">The code generation result containing source code.</param>
    /// <param name="manager">The compiler manager to use.</param>
    /// <param name="properties">
    /// The compilation properties driving this compile. Used by backends to map the
    /// ILGPU <see cref="CompilationProperties.OptimizationLevel"/> to a native
    /// compiler optimization flag.
    /// </param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>
    /// The compilation result, or null if this backend does not support compilation.
    /// </returns>
    public virtual Task<CompilationResult?> CompileSourceAsync<TManager>(
        CodeGenerationResult source,
        TManager manager,
        CompilationProperties properties,
        CancellationToken ct = default)
        where TManager : ICompilerManager =>
        Task.FromResult<CompilationResult?>(null);

    /// <summary>
    /// Returns the native compiler flag that disables multiply-add fusion
    /// if <see cref="CompilationProperties.FusedMultiplyAddMode"/> turns it off.
    /// </summary>
    /// <param name="properties">The compilation properties.</param>
    /// <param name="flag">The flag of the native compiler.</param>
    /// <returns>The flag, or an empty string if fusion is allowed.</returns>
    protected static string GetFusionFlag(
        CompilationProperties properties,
        string flag) =>
        properties.FusedMultiplyAddMode == FusedMultiplyAddMode.Off
            ? flag
            : string.Empty;

    /// <summary>
    /// Returns the native compiler flag that makes signed integer arithmetic
    /// wrap around if <see cref="CompilationProperties.SignedOverflowMode"/>
    /// requests it.
    /// </summary>
    /// <param name="properties">The compilation properties.</param>
    /// <param name="flag">The flag of the native compiler.</param>
    /// <returns>
    /// The flag, or an empty string if the native compiler may assume that
    /// signed overflow never happens.
    /// </returns>
    protected static string GetSignedOverflowFlag(
        CompilationProperties properties,
        string flag) =>
        properties.SignedOverflowMode == SignedOverflowMode.Wrap
            ? flag
            : string.Empty;

    /// <summary>
    /// Translates an ILGPU <see cref="OptimizationLevel"/> to the corresponding
    /// <see cref="NativeOptimizationLevel"/>. ILGPU exposes O0..O2; we offset by one
    /// (O0 → native O1, O1 → native O2, O2 → native O3) so even an "unoptimized" IR
    /// build still gets basic register allocation and inlining from the native
    /// toolchain.
    /// </summary>
    /// <param name="level">The IR optimization level.</param>
    /// <returns>
    /// The native optimization level, never <see cref="NativeOptimizationLevel.O0"/>.
    /// </returns>
    protected static NativeOptimizationLevel GetNativeOptLevel(OptimizationLevel level)
        => level switch
        {
            OptimizationLevel.O0 => NativeOptimizationLevel.O1,
            OptimizationLevel.O1 => NativeOptimizationLevel.O2,
            OptimizationLevel.O2 => NativeOptimizationLevel.O3,
            _ => NativeOptimizationLevel.O2,
        };
}

#pragma warning restore CA1515
