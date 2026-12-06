// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CodeGenerator.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


using ILGPU.Util;
using ILGPUC.Backends.CPU;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.ModuleValues;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ILGPUC.Backends;

/// <summary>
/// Represents the result of a launcher code generation operation.
/// </summary>
/// <param name="LauncherSourceCode">The generated C# launcher source code.</param>
/// <param name="LauncherClassName">The name of the generated launcher class.</param>
readonly record struct LauncherGenerationResult(
    string LauncherSourceCode,
    string LauncherClassName);

/// <summary>
/// Represents the result of a code generation operation.
/// </summary>
/// <param name="SourceCode">The generated source code.</param>
/// <param name="EntryPointName">The name of the entry point function.</param>
/// <param name="Launcher">Optional launcher generation result.</param>
/// <param name="BufferPool">
/// Optional buffer pool metadata for CPU backend pooling.
/// </param>
/// <param name="KernelClassName">
/// The kernel class name that was used during generation.
/// </param>
/// <param name="EntryPointParamTypeNames">
/// The entry point kernel parameter type names that were used.
/// </param>
/// <param name="EntryPointIndexTypeName">
/// The post-backend-transform type name of the entry point's implicit
/// thread-index parameter, if any (e.g., <c>KernelIndex</c> for grouped
/// launches that expose a GridIndex/GroupIndex struct). <see langword="null"/>
/// when the entry point receives a scalar index or no index at all.
/// </param>
/// <param name="RequiredFeatures">
/// The optional device features the generated code uses.
/// </param>
/// <param name="WarpUsage">
/// The hardware warp operations of the generated code, if the backend
/// determines them.
/// </param>
/// <param name="UsesNativeGroupCollectives">
/// True if the generated code calls native group collective functions, such
/// as the OpenCL work-group functions, if the backend determines them.
/// </param>
/// <param name="MaxNumThreadsPerGroup">
/// The maximum number of threads per group the shared memory of the kernel is
/// sized for, or <see langword="null"/> if the kernel uses no shared memory.
/// </param>
/// <param name="LargeParameterBytes">
/// The size in bytes of the kernel parameters if they exceed the size that
/// every device of the backend supports, or <see langword="null"/> otherwise.
/// Runtimes check that the device can launch such kernels when loading them.
/// </param>
/// <param name="SingleWarpVariant">
/// The single-warp variant of the kernel, which the launcher runs for groups
/// of at most one warp, or <see langword="null"/> if the kernel has none.
/// </param>
/// <param name="FallbackVariant">
/// The fallback variant of the kernel, which accelerators load instead of the
/// kernel on devices that cannot run it, or <see langword="null"/> if the kernel
/// has none.
/// </param>
/// <param name="Warnings">
/// The warnings about the kernel found by the backend, if any.
/// </param>
/// <param name="UsesDeviceOutput">
/// True if the generated code writes device output, which the Metal compiler
/// and runtime only support with logging enabled.
/// </param>
readonly record struct CodeGenerationResult(
    string SourceCode,
    string EntryPointName,
    LauncherGenerationResult? Launcher = null,
    BufferPoolMetadata? BufferPool = null,
    string? KernelClassName = null,
    string[]? EntryPointParamTypeNames = null,
    string? EntryPointIndexTypeName = null,
    KernelFeatures RequiredFeatures = KernelFeatures.None,
    WarpUsage WarpUsage = WarpUsage.None,
    bool UsesNativeGroupCollectives = false,
    int? MaxNumThreadsPerGroup = null,
    int? LargeParameterBytes = null,
    SingleWarpVariant? SingleWarpVariant = null,
    FallbackVariant? FallbackVariant = null,
    IReadOnlyList<KernelCompilationWarning>? Warnings = null,
    bool UsesDeviceOutput = false);

/// <summary>
/// Describes the hardware warp operations that generated code uses.
/// </summary>
[Flags]
enum WarpUsage
{
    /// <summary>
    /// The code uses no hardware warp operation.
    /// </summary>
    None = 0,

    /// <summary>
    /// The code uses a hardware warp operation: a lane or warp index, the warp
    /// dimension, a shuffle, broadcast, reduction or scan of a warp, or a warp
    /// barrier or vote. Its results depend on the warp size of the device.
    /// </summary>
    Operations = 1 << 0,

    /// <summary>
    /// The code shuffles values between the lanes of a warp.
    /// </summary>
    Shuffles = 1 << 1,
}

/// <summary>
/// The single-warp variant of a kernel: the code of the kernel for groups of at
/// most one warp, whose group collectives are warp collectives.
/// </summary>
/// <param name="Code">
/// The generated code of the variant. It takes the parameters of the kernel.
/// </param>
/// <param name="GroupSize">
/// The number of threads of a warp, which the code of the kernel and of the
/// variant assume, and the largest group the variant runs.
/// </param>
sealed record class SingleWarpVariant(CodeGenerationResult Code, int GroupSize);

/// <summary>
/// The fallback variant of a kernel: the code of the kernel without the native
/// group collectives that are optional on the devices of the backend, such as
/// the OpenCL work-group functions, for devices that do not provide them.
/// </summary>
/// <param name="Code">
/// The generated code of the variant. It takes the parameters of the kernel.
/// </param>
sealed record class FallbackVariant(CodeGenerationResult Code);

/// <summary>
/// Abstract base class for generating source code from ILGPU IR.
/// This class provides the core infrastructure for transforming a Module
/// into executable source code for C-like languages (Metal, OpenCL, CUDA, etc).
/// </summary>
/// <remarks>
/// Constructs a new code generator.
/// </remarks>
/// <param name="module">The module to generate code for.</param>
/// <param name="languageConfig">Language-specific configuration.</param>
/// <param name="launch">How the entry point is launched.</param>
sealed class CodeGenerator(
    Module module,
    LanguageConfiguration languageConfig,
    EntryPointLaunch launch)
{
    /// <summary>
    /// Generates source code for the entire module.
    /// This is the main entry point for code generation.
    /// </summary>
    /// <returns>The generated source code and entry point information.</returns>
    public CodeGenerationResult GenerateCode()
    {
        var builder = new StringBuilder(16 * 1024);
        using var writer = new StringWriter(builder);
        var context = new GenerationContext(module, languageConfig, writer, launch);
        var typeEmitter = new TypeEmitter(context);
        bool usesDeviceOutput = UsesDeviceOutput(module);

        // Generate code in the proper order
        GenerateHeader(context, usesDeviceOutput);
        int helperFunctionsPosition = builder.Length;
        GenerateTypeDeclarations(context);
        GenerateGlobalDeclarations(context);
        GenerateMethodDeclarations(context, typeEmitter);
        GenerateMethodImplementations(context, typeEmitter);

        // Define the helper functions the code calls after the header
        var helperFunctions = string.Concat(context.HelperFunctions.Select(
            definition => definition + Environment.NewLine + Environment.NewLine));
        builder.Insert(helperFunctionsPosition, helperFunctions);

        return new CodeGenerationResult(
            writer.ToString(),
            GetEntryPointName(module.EntryPoint),
            RequiredFeatures: languageConfig.GetRequiredTypeFeatures(module)
                | context.IntrinsicEmitter.RequiredFeatures,
            UsesDeviceOutput: usesDeviceOutput);
    }

    /// <summary>
    /// Returns true if a method of the given module writes device output.
    /// </summary>
    private static bool UsesDeviceOutput(Module module)
    {
        foreach (var method in module.Methods)
        {
            foreach (var block in method.Blocks)
            {
                foreach (var (value, _) in block.BasicBlockValues)
                {
                    if (value is WriteToOutput)
                        return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Generates the file header (includes, pragmas, etc).
    /// </summary>
    private void GenerateHeader(GenerationContext context, bool usesDeviceOutput)
    {
        // Emit header comment
        context.WriteLine("// ---------------------------------------------------");
        context.WriteLine("// Generated by ILGPU Compiler");
        context.WriteLine("// ---------------------------------------------------");
        context.WriteLine();

        // Emit includes/imports
        foreach (var include in languageConfig.GetHeaderIncludes())
            context.WriteLine(include);
        if (usesDeviceOutput)
        {
            foreach (var include in languageConfig.GetDeviceOutputIncludes())
                context.WriteLine(include);
        }
        context.WriteLine();

        // Emit pragmas
        var pragmas = languageConfig.GetPragmas(module).ToArray();
        foreach (var pragma in pragmas)
            context.WriteLine(pragma);

        if (pragmas.Length > 0)
            context.WriteLine();
    }

    /// <summary>
    /// Generates all type declarations (structures, etc).
    /// Types must be declared in dependency order.
    /// </summary>
    private static void GenerateTypeDeclarations(GenerationContext context)
    {
        var typeEmitter = new TypeEmitter(context);
        typeEmitter.EmitTypeDeclarations();
    }

    /// <summary>
    /// Generates file-scope global variable declarations.
    /// Globals whose address space is not file-scope-eligible
    /// (e.g. Metal thread/thread-group) are deferred to function scope.
    /// </summary>
    private void GenerateGlobalDeclarations(GenerationContext context)
    {
        var typeEmitter = new TypeEmitter(context);
        bool any = false;

        foreach (var global in module.Globals)
        {
            if (!languageConfig.IsFileScopeAddressSpace(global.AddressSpace))
                continue;
            EmitGlobalDeclaration(context, typeEmitter, global);
            any = true;
        }

        if (any)
            context.WriteLine();
    }

    /// <summary>
    /// Emits a single global variable declaration.
    /// </summary>
    internal static void EmitGlobalDeclaration(
        GenerationContext context,
        TypeEmitter typeEmitter,
        Global global)
    {
        var addressSpace = global.AddressSpace;
        var addressSpaceKeyword = context.LanguageConfig.GetGlobalStorageKeyword(
            global);
        var typeName = context.LanguageConfig.HoldsHalfTableAsBits(global)
            ? "unsigned short"
            : typeEmitter.GetTypeName(global.AllocType);
        var globalName = context.GetValueName(global);

        // Emit with address space qualifier
        var qualifiedTypeName = context.LanguageConfig.GetQualifiedTypeName(
            typeName, addressSpaceKeyword);

        if (addressSpace == MemoryAddressSpace.Local &&
            global.ArrayLength.HasValue &&
            context.OffsetsLocalArrays)
        {
            // Start the array one element into a longer zeroed array, which
            // keeps it away from address 0, the null pointer
            var length = global.ArrayLength.Value.Int32Value + 1;
            if (global.TableData is { } offsetTable)
            {
                context.Write(
                    $"{qualifiedTypeName} {globalName}_storage[{length}] = ");
                GlobalTableEmitter.WriteInitializer(
                    context,
                    global,
                    offsetTable,
                    leadingZeroElement: true);
                context.WriteLine(";");
            }
            else
            {
                context.WriteLine(
                    $"{qualifiedTypeName} {globalName}_storage[{length}] = {{0}};");
            }
            context.WriteLine(
                $"{qualifiedTypeName}* {globalName} = {globalName}_storage + 1;");
            return;
        }
        context.Write($"{qualifiedTypeName} {globalName}");

        // Handle array allocations
        if (global.ArrayLength.HasValue)
        {
            var arraySize = global.ArrayLength.Value.Int32Value;
            context.Write($"[{arraySize}]");
        }

        // Tables carry their contents in every address space
        if (global.TableData is { } table)
        {
            context.Write(" = ");
            GlobalTableEmitter.WriteInitializer(
                context,
                global,
                table,
                leadingZeroElement: false);
        }
        // Thread-local storage starts zeroed, as .NET locals and arrays do;
        // the other address spaces cannot carry an initializer here
        else if (addressSpace == MemoryAddressSpace.Local)
        {
            context.Write(" = {0}");
        }

        context.WriteLine(";");
    }

    /// <summary>
    /// Generates method forward declarations.
    /// </summary>
    private static void GenerateMethodDeclarations(
        GenerationContext context,
        TypeEmitter typeEmitter)
    {
        var expressionEmitter = new ExpressionEmitter(context, typeEmitter);
        var methodEmitter = new MethodEmitter(context, typeEmitter, expressionEmitter);

        methodEmitter.EmitMethodDeclarations();
    }

    /// <summary>
    /// Generates method implementations.
    /// </summary>
    private static void GenerateMethodImplementations(
        GenerationContext context,
        TypeEmitter typeEmitter)
    {
        var expressionEmitter = new ExpressionEmitter(context, typeEmitter);
        var methodEmitter = new MethodEmitter(context, typeEmitter, expressionEmitter);

        methodEmitter.EmitMethodImplementations();
    }

    /// <summary>
    /// Gets the name to use for the entry point function.
    /// </summary>
    private static string GetEntryPointName(Method entryPoint) =>
        GenerationContext.GetMethodName(entryPoint);
}
