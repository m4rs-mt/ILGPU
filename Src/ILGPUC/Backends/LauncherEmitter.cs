// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LauncherEmitter.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends.CPU;
using ILGPUC.IR.ModuleValues;
using System;
using System.Collections.Generic;

namespace ILGPUC.Backends;

/// <summary>
/// Classifies a kernel parameter for marshaling purposes.
/// </summary>
enum ParameterKind
{
    /// <summary>
    /// A primitive type (int, float, etc.) — pass through unchanged.
    /// </summary>
    Primitive,

    /// <summary>
    /// An ArrayView&lt;T&gt; — convert to ViewImplementation&lt;T&gt;.
    /// </summary>
    View,

    /// <summary>
    /// A struct containing one or more view fields (possibly nested).
    /// </summary>
    StructWithViews,

    /// <summary>
    /// A struct with no view fields — pass through unchanged.
    /// </summary>
    StructPlain,

    /// <summary>
    /// A pointer type — pass as IntPtr.
    /// </summary>
    Pointer,
}

/// <summary>
/// Holds analyzed information about a single kernel parameter for marshaling.
/// </summary>
sealed class ParameterInfo
{
    /// <summary>
    /// The parameter index in the original method signature.
    /// </summary>
    public required int Index { get; init; }

    /// <summary>
    /// The generated parameter name (e.g., "param_data").
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// The IR type of the parameter.
    /// </summary>
    public required TypeValue Type { get; init; }

    /// <summary>
    /// The marshaling classification of this parameter.
    /// </summary>
    public required ParameterKind Kind { get; init; }

    /// <summary>
    /// The C# type name used in the Launch method signature
    /// (e.g., "ArrayView&lt;float&gt;", "int").
    /// </summary>
    public required string CSharpTypeName { get; init; }

    /// <summary>
    /// The marshaled type name used in the KernelArgs struct
    /// (e.g., "ViewImplementation&lt;float&gt;", "int").
    /// </summary>
    public required string MarshaledTypeName { get; init; }

    /// <summary>
    /// The post-backend-transform type name used in the KernelEntryPoint
    /// signature (e.g., "CPURuntimeView&lt;int&gt;", "struct_4270").
    /// Set by the CPU backend. Null for non-CPU backends.
    /// </summary>
    public string? EntryPointTypeName { get; init; }

    /// <summary>
    /// The actual type name used in the generated Launch method signature.
    /// Matches the user-facing type (e.g., "TestStruct", "ArrayView1D&lt;uint,
    /// Stride1D.Dense&gt;") when Roslyn-extracted names are available.
    /// </summary>
    public string? LaunchTypeName { get; set; }

    /// <summary>
    /// True if the parameter is launched as an <see cref="System.Int128"/>,
    /// <see cref="System.UInt128"/> or <see cref="decimal"/> value. The IR
    /// represents these values by structures that other structures cannot be
    /// told from, so they are recognized by their launch type.
    /// </summary>
    public bool IsWideValue =>
        LaunchTypeName is "System.Int128" or "System.UInt128" or
            "decimal" or "System.Decimal";

    /// <summary>
    /// User-facing property/field names for struct parameters, in IR field
    /// order. Used by the CPU launcher to generate field-by-field marshaling
    /// from user types to IR struct types. Null for non-struct params.
    /// </summary>
    public string[]? UserFieldAccessors { get; init; }

    /// <summary>
    /// Returns the expression of the basic <c>ArrayView&lt;T&gt;</c> of a view
    /// parameter: the parameter itself if it is launched as an
    /// <c>ArrayView&lt;T&gt;</c>, and its <c>BaseView</c> for the
    /// <c>ArrayView1D</c> family of views.
    /// </summary>
    public string BaseViewExpression =>
        (LaunchTypeName ?? CSharpTypeName).StartsWith(
            "ArrayView<",
            System.StringComparison.Ordinal)
            ? Name
            : $"{Name}.BaseView";
}

/// <summary>
/// Provides shared helpers from the kernel generator to
/// platform-specific launcher emitters.
/// </summary>
sealed class LauncherEmissionContext
{
    /// <summary>
    /// Writes an indented line of source code to the output.
    /// </summary>
    public required Action<string> WriteLine { get; init; }

    /// <summary>
    /// Opens a new brace scope (<c>{</c>) and increments indentation.
    /// </summary>
    public required Action OpenScope { get; init; }

    /// <summary>
    /// Closes the current brace scope (<c>}</c>) and decrements indentation.
    /// </summary>
    public required Action CloseScope { get; init; }

    /// <summary>
    /// Increments the current indentation level by one.
    /// </summary>
    public required Action IncrementIndent { get; init; }

    /// <summary>
    /// Decrements the current indentation level by one.
    /// </summary>
    public required Action DecrementIndent { get; init; }

    /// <summary>
    /// Emits the complete KernelArgs marshaling block, converting all
    /// parameters (views, structs, primitives) into their marshaled forms.
    /// </summary>
    public required Action<List<ParameterInfo>> EmitArgsMarshalingBlock { get; init; }

    /// <summary>
    /// Recursively emits marshaling code for a struct type, converting view
    /// fields to <c>ViewImplementation</c> instances. The optional fourth
    /// argument carries user-side accessor names for the source struct so
    /// the wrapper can read fields like <c>ArrayView1D.BaseView</c> instead
    /// of the IR-internal <c>Field0</c>/<c>Field1</c>/... names that don't
    /// exist on user-facing types.
    /// </summary>
    public required Action<StructureType, string, string, string[]?>
        EmitStructMarshalingCode
    {
        get; init;
    }

    /// <summary>
    /// Returns the C# element type name for a view type (e.g., "float").
    /// </summary>
    public required Func<ViewType, string> GetElementTypeName { get; init; }

    /// <summary>
    /// Returns the C# primitive type name for an IR type (e.g., "int", "double").
    /// </summary>
    public required Func<TypeValue, string> GetPrimitiveTypeName { get; init; }

    /// <summary>
    /// Returns the marshaled struct name for a structure type (e.g., "Marshaled_42").
    /// </summary>
    public required Func<StructureType, string> GetMarshaledStructName { get; init; }

    /// <summary>
    /// The kernel class name, used by the CPU backend for direct method dispatch.
    /// </summary>
    public string? KernelClassName { get; init; }

    /// <summary>
    /// The expression of the compiled kernel instance that the generated launcher
    /// passes to the accelerator to get the loaded kernel.
    /// </summary>
    public string CompiledKernelInstance { get; init; } = "Instance";

    /// <summary>
    /// The kernel name as a C# string literal, which the generated launcher
    /// reports when the kernel cannot be launched on a stream.
    /// </summary>
    public string KernelNameLiteral { get; init; } = "\"\"";

    /// <summary>
    /// The accelerator type the kernel is compiled for as a fully qualified C#
    /// expression.
    /// </summary>
    public string AcceleratorTypeExpression { get; init; } =
        "ILGPU.Runtime.AcceleratorType.None";

    /// <summary>
    /// The SIMD vectorization width, used by the CPU backend.
    /// </summary>
    public int SimdWidth { get; init; }

    /// <summary>
    /// Buffer pool metadata for pre-allocated vector buffers (CPU backend).
    /// When set, the launcher emits pool allocations before the kernel loop
    /// and passes them as extra parameters.
    /// </summary>
    public BufferPoolMetadata? BufferPool { get; init; }

    /// <summary>
    /// The effective kernel embedding mode for the current generation.
    /// Used by platform-specific emitters to conditionally emit constructor args.
    /// </summary>
    public KernelEmbedMode ActiveEmbedMode { get; init; }

    /// <summary>
    /// The math mode the kernel was compiled with. Used by emitters whose
    /// runtime compiles embedded source and needs the matching math options.
    /// </summary>
    public MathMode MathMode { get; init; }

    /// <summary>
    /// Whether the kernel was compiled to fuse multiplications and additions. Used
    /// by emitters whose runtime compiles embedded source and needs the matching
    /// math options.
    /// </summary>
    public FusedMultiplyAddMode FusedMultiplyAddMode { get; init; }

    /// <summary>
    /// True if the kernel was compiled to flush denormals to zero. Used by
    /// emitters whose runtime compiles the kernel and needs the matching math
    /// options.
    /// </summary>
    public bool FlushToZero { get; init; }

    /// <summary>
    /// True if the kernel keeps its thread storage away from address 0, which
    /// the Metal runtime checks when it loads the kernel.
    /// </summary>
    public bool NullSafeLocals { get; init; } = true;

    /// <summary>
    /// Number of index dimensions (1 = scalar, 2 = Index2D, 3 = Index3D).
    /// Used by the CPU backend to decompose linear indices into multi-dim
    /// struct fields. Set by CompiledKernelGenerator from the entry point's
    /// first parameter type.
    /// </summary>
    public int IndexDimensions { get; set; } = 1;

    /// <summary>
    /// The post-backend-transform name of the <c>KernelIndex</c> struct type
    /// when the entry point's first parameter is <c>KernelIndex</c>
    /// (grouped launch with GridIndex/GroupIndex access). <see langword="null"/>
    /// otherwise. The CPU launcher uses this to construct a per-thread
    /// <c>KernelIndex</c> struct before calling KernelEntryPoint.
    /// </summary>
    public string? KernelIndexTypeName { get; set; }

    /// <summary>
    /// How the entry point is launched.
    /// </summary>
    public EntryPointLaunch Launch { get; set; }

    /// <summary>
    /// The optional device features the generated device code of the kernel uses.
    /// </summary>
    public KernelFeatures RequiredFeatures { get; init; }

    /// <summary>
    /// The hardware warp operations of the generated device code.
    /// </summary>
    public WarpUsage WarpUsage { get; init; }

    /// <summary>
    /// True if the generated device code calls native group collective
    /// functions.
    /// </summary>
    public bool UsesNativeGroupCollectives { get; init; }

    /// <summary>
    /// The expression of the compiled single-warp variant of the kernel, which the
    /// generated launcher runs for groups of at most
    /// <see cref="SingleWarpGroupSize"/> threads, or <see langword="null"/> if the
    /// kernel has no variant.
    /// </summary>
    public string? SingleWarpVariantInstance { get; init; }

    /// <summary>
    /// The number of threads of a warp, which the kernel and its single-warp
    /// variant assume, or 0 if the kernel has no variant.
    /// </summary>
    public int SingleWarpGroupSize { get; init; }
}

/// <summary>
/// Abstract base for platform-specific kernel launcher emission strategies.
/// </summary>
abstract class LauncherEmitter
{
    /// <summary>
    /// Returns the platform-specific using directives needed in the launcher header.
    /// </summary>
    public abstract string[] RequiredUsings { get; }

    /// <summary>
    /// Whether this backend requires a flat KernelArgs struct for dispatch.
    /// </summary>
    public abstract bool NeedsKernelArgsStruct { get; }

    /// <summary>
    /// Whether implicitly grouped launches pass the launch extent to the
    /// kernel as hidden trailing arguments. Must match
    /// <see cref="LanguageConfiguration.LaunchExtentTypeName"/> of the
    /// backend's language configuration.
    /// </summary>
    public virtual bool PassesLaunchExtents => false;

    /// <summary>
    /// Whether implicitly grouped launches that are not chunked pass the
    /// launch extents as well. Must match
    /// <see cref="LanguageConfiguration.GuardsUnchunkedLaunches"/> of the
    /// backend's language configuration.
    /// </summary>
    public virtual bool GuardsUnchunkedLaunches => true;

    /// <summary>
    /// Emits the platform-specific launch body inside the Launch method.
    /// </summary>
    public abstract void EmitLaunchBody(
        LauncherEmissionContext ctx,
        List<ParameterInfo> parameters);

    /// <summary>
    /// Returns the C# expressions for the hidden launch-extent arguments of
    /// implicitly grouped launches, one per index dimension followed by the
    /// division magics of 2D and 3D launches (empty for grouped launches).
    /// </summary>
    protected static string[] GetLaunchExtentExpressions(LauncherEmissionContext ctx)
    {
        if (!ctx.Launch.IsImplicit)
            return [];
        return ctx.Launch.IndexDimensions switch
        {
            3 =>
            [
                "(long)_dimX", "(long)_dimY", "(long)_dimZ",
                "AcceleratorStream.GetLaunchDivisorMagic(_dimX)",
                "AcceleratorStream.GetLaunchDivisorMagic(_dimY)",
            ],
            2 =>
            [
                "(long)_dimX", "(long)_dimY",
                "AcceleratorStream.GetLaunchDivisorMagic(_dimX)",
            ],
            _ => ["userExtent"],
        };
    }

    /// <summary>
    /// The C# expression of the largest number of threads an implicitly
    /// grouped 2D or 3D launch may have. The default keeps the grid of the
    /// launch within <see cref="int.MaxValue"/> groups of
    /// <c>_ilgpuc_groupSize</c> threads.
    /// </summary>
    protected virtual string MaxImplicitThreadCount =>
        "(long)int.MaxValue * _ilgpuc_groupSize";

    /// <summary>
    /// Emits the statement that gets the loaded kernel of the given kernel type
    /// from the stream. A kernel with a single-warp variant gets the variant for
    /// groups of 1 to <see cref="LauncherEmissionContext.SingleWarpGroupSize"/>
    /// threads; automatic (0) and invalid group sizes take the kernel, whose
    /// launch preparation handles them.
    /// </summary>
    /// <param name="ctx">The emission context.</param>
    /// <param name="kernelType">The accelerator-specific kernel type.</param>
    /// <param name="kernel">The variable of the loaded kernel.</param>
    protected static void EmitGetCompiledKernel(
        LauncherEmissionContext ctx,
        string kernelType,
        string kernel)
    {
        var arguments =
            $"{ctx.CompiledKernelInstance}, {ctx.KernelNameLiteral}, " +
            $"{ctx.AcceleratorTypeExpression})";
        if (ctx.SingleWarpVariantInstance is not { } variant)
        {
            ctx.WriteLine(
                $"var {kernel} = stream.GetCompiledKernel<{kernelType}>(" +
                arguments + ";");
            return;
        }

        // The selector is unchecked, as the launcher is compiled into the project
        // of the user and automatic (0) and negative group sizes wrap around to
        // sizes above the warp size, even if the project checks for overflows
        ctx.WriteLine(
            "// Groups of at most one warp run the single-warp variant");
        ctx.WriteLine(
            $"var {kernel} = unchecked((uint)(config.GroupSize - 1)) < " +
            $"{ctx.SingleWarpGroupSize}u");
        ctx.IncrementIndent();
        ctx.WriteLine(
            $"? stream.GetCompiledKernelVariant<{kernelType}>({variant}, " +
            arguments);
        ctx.WriteLine($": stream.GetCompiledKernel<{kernelType}>(" + arguments + ";");
        ctx.DecrementIndent();
    }

    /// <summary>
    /// Emits the statement that resolves the launch configuration of the given
    /// loaded kernel. Implicitly grouped launches use a group size chosen for the
    /// accelerator, which the runtime reduces to the maximum of the kernel.
    /// </summary>
    protected static void EmitPrepareKernelLaunch(
        LauncherEmissionContext ctx,
        string kernel)
    {
        var prepare = ctx.Launch.IsImplicit
            ? "PrepareImplicitKernelLaunch"
            : "PrepareKernelLaunch";
        ctx.WriteLine($"var launchConfig = stream.{prepare}({kernel}, config);");
    }

    /// <summary>
    /// Returns the C# expressions for the hidden launch arguments, in the
    /// order of <see cref="EntryPointLaunch.GetHiddenParameterNames"/>: the
    /// extents and division magics of implicitly grouped launches, the thread
    /// offset of linear launch chunks, and the group offset of chunks and the
    /// grid dimension of chunked launches. Valid within the launches begun by
    /// <see cref="BeginLaunches"/>.
    /// </summary>
    protected string[] GetHiddenArgumentExpressions(LauncherEmissionContext ctx)
    {
        var expressions = new List<string>();
        if (ctx.Launch.PassesExtents(GuardsUnchunkedLaunches))
            expressions.AddRange(GetLaunchExtentExpressions(ctx));
        if (ctx.Launch.IsChunked && ctx.Launch.IsLinear)
            expressions.Add("_ilgpuc_base");
        if (ctx.Launch.IsChunked)
        {
            expressions.Add("_ilgpuc_groupOffset");
            expressions.Add("_ilgpuc_gridDim");
        }
        return [.. expressions];
    }

    /// <summary>
    /// Begins the launches of the kernel, which <see cref="EndLaunches"/>
    /// ends. Chunked launches (see <see cref="EntryPointLaunch.IsChunked"/>)
    /// loop over chunks of whole groups of at most
    /// <c>AcceleratorStream.MaxThreadsPerLaunch</c> threads, so that the
    /// geometry of every launch fits the int and uint limits of the launch
    /// APIs. All chunks use the group size <c>_ilgpuc_blockSize</c>, which
    /// is lowered to fit the limit; <c>_ilgpuc_count</c> holds the number of
    /// threads (groups for grouped launches) of the current chunk,
    /// <c>_ilgpuc_base</c> its first thread (group), <c>_ilgpuc_groupOffset</c>
    /// its first group and <c>_ilgpuc_gridDim</c> the number of groups of the
    /// whole launch. All other launches run once: those of kernels with
    /// 32-bit launch indices verify that they fit
    /// <c>AcceleratorStream.MaxThreadsPerLaunch</c> threads and hold their
    /// threads (groups) in <c>_ilgpuc_count</c>.
    /// </summary>
    /// <param name="ctx">The emission context.</param>
    /// <param name="kernel">The variable of the loaded kernel.</param>
    /// <param name="singleBlockWhenFits">
    /// True to launch an implicitly grouped launch that fits in one group as a
    /// single group of exactly its threads. Backends whose kernels read the
    /// launched group size as <c>Group.Dimension</c> (Metal) pass false and always
    /// use the automatic group size.
    /// </param>
    protected static void BeginLaunches(
        LauncherEmissionContext ctx,
        string kernel,
        bool singleBlockWhenFits = true)
    {
        ctx.WriteLine(
            "int _ilgpuc_groupSize = launchConfig.GroupSize > 0 " +
            "? launchConfig.GroupSize : 1;");
        if (!ctx.Launch.IsLinear && !ctx.Launch.IsGrouped)
            return;

        ctx.WriteLine("long _ilgpuc_maxThreads = stream.MaxThreadsPerLaunch;");
        if (ctx.Launch.IsGrouped)
        {
            ctx.WriteLine("int _ilgpuc_blockSize = _ilgpuc_groupSize;");
            ctx.WriteLine("long _ilgpuc_total = launchConfig.GridSize;");
        }
        else
        {
            ctx.WriteLine(
                "long _ilgpuc_total = userExtent > 0 ? userExtent " +
                ": (long)launchConfig.GridSize * _ilgpuc_groupSize;");
            if (singleBlockWhenFits)
            {
                // A single group of exactly the threads when they fit
                ctx.WriteLine(
                    $"int _ilgpuc_maxBlock = {kernel}.MaxNumThreadsPerGroup ?? " +
                    "_ilgpuc_groupSize;");
                ctx.WriteLine(
                    "int _ilgpuc_blockSize = _ilgpuc_total <= _ilgpuc_maxBlock " +
                    "? (int)System.Math.Max(_ilgpuc_total, 1L) : _ilgpuc_groupSize;");
            }
            else
            {
                ctx.WriteLine("int _ilgpuc_blockSize = _ilgpuc_groupSize;");
            }
        }

        // Launches with 32-bit indices run once and reject larger launches
        if (ctx.Launch.Uses32BitIndices)
        {
            ctx.WriteLine(
                "stream.VerifyThreadsPerLaunch(" +
                (ctx.Launch.IsGrouped
                    ? "_ilgpuc_total * _ilgpuc_blockSize"
                    : "_ilgpuc_total") +
                $", {ctx.KernelNameLiteral});");
            ctx.WriteLine("long _ilgpuc_count = _ilgpuc_total;");
            return;
        }

        if (ctx.Launch.IsGrouped)
        {
            ctx.WriteLine("long _ilgpuc_gridDim = _ilgpuc_total;");
            ctx.WriteLine(
                "long _ilgpuc_chunk = System.Math.Max(" +
                "_ilgpuc_maxThreads / _ilgpuc_blockSize, 1L);");
        }
        else
        {
            ctx.WriteLine("if (_ilgpuc_blockSize > _ilgpuc_maxThreads)");
            ctx.WriteLine("    _ilgpuc_blockSize = (int)_ilgpuc_maxThreads;");
            ctx.WriteLine(
                "long _ilgpuc_gridDim = " +
                "(_ilgpuc_total + _ilgpuc_blockSize - 1) / _ilgpuc_blockSize;");
            ctx.WriteLine(
                "long _ilgpuc_chunk = _ilgpuc_maxThreads - " +
                "_ilgpuc_maxThreads % _ilgpuc_blockSize;");
        }
        ctx.WriteLine(
            "for (long _ilgpuc_base = 0; _ilgpuc_base < _ilgpuc_total; " +
            "_ilgpuc_base += _ilgpuc_chunk)");
        ctx.OpenScope();
        ctx.WriteLine(
            "long _ilgpuc_count = System.Math.Min(" +
            "_ilgpuc_chunk, _ilgpuc_total - _ilgpuc_base);");
        ctx.WriteLine(ctx.Launch.IsGrouped
            ? "long _ilgpuc_groupOffset = _ilgpuc_base;"
            : "long _ilgpuc_groupOffset = _ilgpuc_base / _ilgpuc_blockSize;");
    }

    /// <summary>
    /// Ends the launches begun by <see cref="BeginLaunches"/>.
    /// </summary>
    protected static void EndLaunches(LauncherEmissionContext ctx)
    {
        if (ctx.Launch.IsChunked)
            ctx.CloseScope();
    }

    /// <summary>
    /// Emits a small block of C# that derives explicit 3-D grid and block
    /// dimensions (<c>_ilgpuc_gX/Y/Z</c> / <c>_ilgpuc_bX/Y/Z</c>) of one launch
    /// begun by <see cref="BeginLaunches"/>. Linear and grouped launches run
    /// the groups of size <c>_ilgpuc_blockSize</c> of the current chunk, whose
    /// <c>_ilgpuc_count</c> threads linear launches also declare as
    /// <c>_ilgpuc_extent</c>; the kernel skips the threads beyond the extent.
    /// Int 2D/3D launches run a 1D grid over all threads of the user extent
    /// (<c>_dimX * _dimY * _dimZ</c>, which the kernel turns back into its
    /// index): a single block of exactly the extent when it fits, otherwise
    /// blocks of the auto group size (<c>_ilgpuc_groupSize</c>) with the grid
    /// rounded up to whole groups. Such launches with more than
    /// <see cref="MaxImplicitThreadCount"/> threads throw an
    /// <see cref="ArgumentOutOfRangeException"/>, and so do grids with more than
    /// <see cref="int.MaxValue"/> groups instead of launching fewer groups.
    /// </summary>
    /// <param name="ctx">The emission context.</param>
    /// <param name="kernel">The variable of the loaded kernel.</param>
    protected void EmitLaunchDimensions(
        LauncherEmissionContext ctx,
        string kernel)
    {
        ctx.WriteLine("int _ilgpuc_bX, _ilgpuc_bY, _ilgpuc_bZ;");
        ctx.WriteLine("int _ilgpuc_gX, _ilgpuc_gY, _ilgpuc_gZ;");
        if (ctx.Launch.IsLinear || ctx.Launch.IsGrouped)
        {
            ctx.WriteLine("_ilgpuc_bX = _ilgpuc_blockSize;");
            if (ctx.Launch.IsGrouped)
            {
                ctx.WriteLine("_ilgpuc_gX = (int)_ilgpuc_count;");
            }
            else
            {
                ctx.WriteLine("long _ilgpuc_extent = _ilgpuc_count;");
                ctx.WriteLine(
                    "_ilgpuc_gX = (int)((_ilgpuc_count + _ilgpuc_bX - 1) / _ilgpuc_bX);");
            }
            ctx.WriteLine("_ilgpuc_bY = _ilgpuc_bZ = _ilgpuc_gY = _ilgpuc_gZ = 1;");
            return;
        }
        if (ctx.Launch.IsGrouped)
        {
            ctx.WriteLine("_ilgpuc_bX = _ilgpuc_groupSize;");
            ctx.WriteLine(
                "_ilgpuc_gX = AcceleratorStream.GetLaunchGridSize(" +
                "launchConfig.GridSize);");
            ctx.WriteLine("_ilgpuc_bY = _ilgpuc_bZ = _ilgpuc_gY = _ilgpuc_gZ = 1;");
            return;
        }

        if (ctx.Launch.IndexDimensions >= 2)
        {
            EmitImplicitThreadCount(ctx, MaxImplicitThreadCount);
        }
        else
        {
            ctx.WriteLine(
                "long _ilgpuc_extent = userExtent > 0 ? userExtent " +
                ": (long)launchConfig.GridSize * _ilgpuc_groupSize;");
        }

        // A single block of exactly the extent when it fits, otherwise
        // auto-sized blocks rounded up to cover the extent.
        ctx.WriteLine(
            $"int _ilgpuc_maxBlock = {kernel}.MaxNumThreadsPerGroup ?? " +
            "_ilgpuc_groupSize;");
        ctx.WriteLine(
            "_ilgpuc_bX = _ilgpuc_extent <= _ilgpuc_maxBlock " +
            "? (int)_ilgpuc_extent " +
            ": _ilgpuc_groupSize;");
        ctx.WriteLine("if (_ilgpuc_bX < 1) _ilgpuc_bX = 1;");
        ctx.WriteLine(
            "_ilgpuc_gX = AcceleratorStream.GetLaunchGridSize(" +
            "(_ilgpuc_extent + _ilgpuc_bX - 1) / _ilgpuc_bX);");
        ctx.WriteLine("if (_ilgpuc_gX < 1) _ilgpuc_gX = 1;");
        ctx.WriteLine("_ilgpuc_bY = _ilgpuc_bZ = _ilgpuc_gY = _ilgpuc_gZ = 1;");
    }

    /// <summary>
    /// Emits the declaration of <c>_ilgpuc_extent</c>, the number of threads
    /// of an implicitly grouped 2D or 3D launch, which runs as a 1D grid of
    /// that many threads. Launches with more than
    /// <paramref name="maxThreadCount"/> threads throw an
    /// <see cref="ArgumentOutOfRangeException"/>.
    /// </summary>
    /// <param name="ctx">The emission context.</param>
    /// <param name="maxThreadCount">
    /// The C# expression of the largest number of threads.
    /// </param>
    protected static void EmitImplicitThreadCount(
        LauncherEmissionContext ctx,
        string maxThreadCount)
    {
        // The dimensions of int launches are long values within int
        var dimZ = ctx.Launch.IndexDimensions >= 3 ? "(int)_dimZ" : "1";
        ctx.WriteLine(
            "long _ilgpuc_extent = AcceleratorStream.GetLaunchThreadCount(" +
            $"new Index3D((int)_dimX, (int)_dimY, {dimZ}), {maxThreadCount});");
    }
}
