// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2021-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CompilationProperties.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;

namespace ILGPUC;

// These types will be consumed by external test frameworks
#pragma warning disable CA1515 // Consider making public types internal

/// <summary>
/// The inlining behavior.
/// </summary>
public enum InliningMode
{
    /// <summary>
    /// Enables aggressive function inlining that inlines all functions by default.
    /// </summary>
    Aggressive = 0,

    /// <summary>
    /// Enables basic inlining heuristics and disables aggressive inlining
    /// behavior to reduce the overall code size.
    /// </summary>
    Conservative,
}

/// <summary>
/// Specifies the debug mode to use.
/// </summary>

public enum DebugSymbolsMode
{
    /// <summary>
    /// No debug symbols in kernels.
    /// </summary>
    None,

    /// <summary>
    /// Maps the generated C# code of CPU kernels to the source lines of the
    /// kernels with #line directives. The other backends emit no debug
    /// information.
    /// </summary>
    Default,
}

/// <summary>
/// Represent an optimization level.
/// </summary>
public enum OptimizationLevel
{
    /// <summary>
    /// Lightweight (required) transformations only.
    /// </summary>
    O0 = 0,

    /// <summary>
    /// Default release mode transformations.
    /// </summary>
    O1,

    /// <summary>
    /// Expensive transformations.
    /// </summary>
    O2,
}

/// <summary>
/// The math precision mode.
/// </summary>
public enum MathMode
{
    /// <summary>
    /// All floating point operations are performed using their intended bitness.
    /// </summary>
    /// <remarks>
    /// This is the default setting. On Metal, kernels in this mode divide half
    /// values by constants with correct rounding instead of multiplying with
    /// the rounded reciprocal of the constant, so that the quotients match
    /// System.Half on the host.
    /// </remarks>
    Default,

    /// <summary>
    /// Use fast math functions that are less precise.
    /// </summary>
    /// <remarks>
    /// On Metal, this mode enables the fast math of the Metal compiler: half and
    /// float divisions are approximated and the fast variants of the math
    /// functions are used. On CUDA, this mode passes <c>--use_fast_math</c> to
    /// nvcc: float divisions and square roots are approximated, the math
    /// functions use their intrinsics (like <c>__sinf</c>) and float denormals
    /// are flushed to zero. On ROCm, this mode passes <c>-ffast-math</c> and
    /// <c>-fgpu-flush-denormals-to-zero</c> to hipcc, so that it flushes float
    /// denormals to zero as well. On OpenCL, this mode passes
    /// <c>-cl-fast-relaxed-math</c> to the offline compiler and to the runtime
    /// compilation of the kernel, which keeps denormals unless
    /// <see cref="CompilationProperties.EnableMathFlushToZero"/> is set.
    /// On Metal, ROCm and OpenCL, the fast math of the native compilers also
    /// assumes that there are no NaNs, infinities or signed zeros: checks like
    /// <c>float.IsNaN</c> may fold to false, and <c>Math.Min</c> and
    /// <c>Math.Max</c> may return the other operand instead of a NaN operand
    /// (like 1 for <c>Math.Max(float.NaN, 1f)</c>). On CUDA,
    /// <c>--use_fast_math</c> keeps NaNs and infinities.
    /// </remarks>
    Fast,

    /// <summary>
    /// Forces the use of 32-bit floats instead of 64-bit floats. This affects
    /// all math operations (like Math.Sqrt(double)) and all 64-bit float
    /// conversions. This settings might improve performance dramatically but
    /// might cause precision loss.
    /// </summary>
    /// <remarks>
    /// This mode also enables the fast math of <see cref="Fast"/>.
    /// </remarks>
    Fast32BitOnly
}

/// <summary>
/// Specifies whether floating-point multiplications and additions may be fused
/// into multiply-adds.
/// </summary>
/// <remarks>
/// A fused multiply-add rounds once instead of twice, so expressions like
/// <c>a * b - c * d</c> may differ from the host in the last bit, and the NaN of
/// an infinite difference may become an infinity. CPU kernels are C# code that
/// the .NET JIT compiles without ever fusing multiplications and additions, so
/// they match the host in both modes.
/// </remarks>
public enum FusedMultiplyAddMode
{
    /// <summary>
    /// The native compilers may fuse multiplications and additions into
    /// multiply-adds on all GPU backends for the best performance.
    /// </summary>
    /// <remarks>
    /// This is the default setting (<c>--fma Fast</c>).
    /// </remarks>
    Fast,

    /// <summary>
    /// Multiplications and additions are never fused into multiply-adds, so that
    /// every operation rounds like it does on the host.
    /// </summary>
    /// <remarks>
    /// This mode (<c>--fma Off</c>) passes <c>--fmad=false</c> to nvcc on
    /// CUDA and <c>-ffp-contract=off</c> to hipcc on ROCm and to the Metal
    /// compiler. OpenCL and Metal sources start with
    /// <c>#pragma OPENCL FP_CONTRACT OFF</c> and
    /// <c>#pragma STDC FP_CONTRACT OFF</c>, which also apply when the runtime
    /// compiles the embedded source. The fast math modes keep fusion off. On
    /// OpenCL, they pass <c>-cl-no-signed-zeros -cl-finite-math-only</c> instead
    /// of <c>-cl-fast-relaxed-math</c>, which implies <c>-cl-mad-enable</c>.
    /// </remarks>
    Off,
}

/// <summary>
/// Specifies whether signed integer arithmetic that overflows wraps around in
/// kernels.
/// </summary>
/// <remarks>
/// C# defines unchecked integer arithmetic to wrap around, while the C-family
/// languages of the GPU backends leave signed overflow undefined: their native
/// compilers may assume that it never happens and fold, for instance,
/// <c>x + int.MaxValue &lt; x</c> to false. This also applies to unsigned
/// arithmetic, as unsigned values are stored in signed variables. CPU kernels
/// are C# code, which always wraps around.
/// </remarks>
public enum SignedOverflowMode
{
    /// <summary>
    /// The native compilers of the GPU backends may assume that integer
    /// additions, subtractions, multiplications, negations and left shifts never
    /// overflow, so a kernel whose arithmetic overflows may compute different
    /// results than the host.
    /// </summary>
    /// <remarks>
    /// This is the default setting (<c>--signed-overflow Fast</c>).
    /// </remarks>
    Fast,

    /// <summary>
    /// Integer additions, subtractions, multiplications, negations and left
    /// shifts wrap around on all backends, as in unchecked C# code.
    /// </summary>
    /// <remarks>
    /// This mode (<c>--signed-overflow Wrap</c>) passes <c>-fwrapv</c> to hipcc
    /// on ROCm. CUDA, OpenCL and Metal sources compute these operations in the
    /// unsigned type of the same size (or in 32 bits for smaller types) and
    /// convert the result back, which also applies when the runtime compiles the
    /// embedded source. The native compilers then cannot rely on the absence of
    /// overflow, which may slow down index computations.
    /// </remarks>
    Wrap,
}

/// <summary>
/// Internal flags to specify the behavior in the presence of static fields.
/// </summary>
public enum StaticFieldMode
{
    /// <summary>
    /// Loads from readonly static fields are supported.
    /// </summary>
    /// <remarks>
    /// This is the default setting.
    /// </remarks>
    Default,

    /// <summary>
    /// Loads from mutable static fields are rejected by default.
    /// However, their current values can be inlined during JIT
    /// compilation. Adding this flags causes values from mutable
    /// static fields to be inlined instead of rejected.
    /// </summary>
    MutableStaticFields,

    /// <summary>
    /// Stores to static fields are rejected by default.
    /// Adding this flag causes stores to static fields
    /// to be silently ignored instead of rejected.
    /// </summary>
    IgnoreStaticFieldStores
}

/// <summary>
/// Internal flags to specify the behavior in the presence of static arrays. Note
/// that static array fields are also affected by the <see cref="StaticFieldMode"/>
/// settings.
/// </summary>
public enum ArrayMode
{
    /// <summary>
    /// Loads from static array values are rejected by default.
    /// </summary>
    Default,

    /// <summary>
    /// Loads from static arrays are supported: the contents the arrays have at
    /// compile time are emitted once per module as read-only data of the target,
    /// which kernels index directly. Kernels must not store to these tables.
    /// </summary>
    InlineMutableStaticArrays,
}

/// <summary>
/// Defines global context specific properties.
/// </summary>
/// <param name="DebugSymbolsMode">Debug symbols mode to use.</param>
/// <param name="EnableAssertions">
/// True if assertions are enabled. No backend checks assertions in kernels yet, and
/// kernels whose code contains assertions are reported with warning ILGPU1221.
/// </param>
/// <param name="EnableIOOperations">True if IO operations are enabled.</param>
/// <param name="EnableMathFlushToZero">
/// True if denorm floats should be flushed to zero. On CUDA, this passes
/// <c>--ftz=true</c> to nvcc, and on ROCm,
/// <c>-fgpu-flush-denormals-to-zero</c> to hipcc; on both, the fast math modes
/// imply it, so that <see cref="XMath.FlushToZero"/> is true in these modes as
/// well. On OpenCL, this passes <c>-cl-denorms-are-zero</c> to the offline
/// compiler and to the runtime compilation of the kernel. The Metal compiler
/// has no such option: Apple GPUs flush float denormals to zero in every math
/// mode, so that <see cref="XMath.FlushToZero"/> is always true on Metal.
/// </param>
/// <param name="OptimizationLevel">Optimization level to use.</param>
/// <param name="InliningMode">Inlining mode to use.</param>
/// <param name="MathMode">Math mode to use.</param>
/// <param name="FusedMultiplyAddMode">
/// Specifies whether multiplications and additions may be fused into
/// multiply-adds.
/// </param>
/// <param name="SignedOverflowMode">
/// Specifies whether signed integer arithmetic that overflows wraps around.
/// </param>
/// <param name="StaticFieldMode">Static field mode to use.</param>
/// <param name="ArrayMode">Array mode to use.</param>
/// <param name="ConstantEvaluationBudget">
/// The number of IL instructions the frontend may interpret to evaluate one call of
/// a helper predicate (such as <c>IsFloat&lt;T&gt;()</c>) at compile time. Calls
/// that need more are compiled as calls.
/// </param>
/// <param name="EnableMetalNullSafeLocals">
/// True if kernels keep local arrays and the locals they take the address of away
/// from address 0, which some devices give to the first thread-private object of
/// a kernel and which compares equal to null. This applies to the Cuda, ROCm,
/// OpenCL and Metal backends despite the name (<c>--metal-null-safe-locals</c>),
/// which is kept for compatibility, and is the default. Turning it off saves one
/// element per local array, but a comparison of such an array or local with null
/// can then be true on Cuda (where nvcc infers the local address space of a
/// pointer to the first thread-local object), ROCm, OpenCL and Metal devices that
/// place locals at address 0. The Metal runtime warns when such a kernel is
/// loaded on a device known to place locals at address 0; the other backends do
/// not warn.
/// </param>
/// <param name="EnableSingleWarpVariants">
/// True if explicitly grouped CUDA, ROCm and Metal kernels with group
/// reductions, scans or radix sorts also get a variant for groups of at most one
/// warp, which their launchers run for such groups. This is the default setting
/// (<c>--single-warp-variants</c>); turning it off saves the code of the
/// variants.
/// </param>
/// <param name="EnableFallbackVariants">
/// True if OpenCL kernels that use the work-group collective functions, which
/// OpenCL C 3.0 makes optional, also get a fallback variant whose group
/// collectives use sub-group functions and shared memory, which accelerators
/// load instead of the kernel on devices without the work-group functions. This
/// is the default setting (<c>--fallback-variants</c>); turning it off saves the
/// code of the variants, and such devices do not load these kernels.
/// </param>
/// <param name="LaunchIndexBits">
/// The width of launch indices: 64 (the default, <c>--launch-indices 64</c>)
/// launches beyond the range of int by splitting launches into chunks that
/// pass hidden offsets and the grid dimension to the kernel; 32 launches every
/// kernel once without hidden launch values, as lean as possible, and the
/// launchers reject launches beyond <c>AcceleratorStream.MaxThreadsPerLaunch</c>
/// threads.
/// </param>
/// <param name="EmbedKernelSource">
/// True if the generated kernel classes embed the kernel source next to the
/// native binary of <c>--compile</c> (<c>--embed-source</c>), which is off by
/// default. The Metal runtime compiles embedded source again without
/// optimizations when Apple's GPU compiler fails to create the pipeline of a
/// kernel; other runtimes return it from <c>GetSourceAsString</c>. Kernels
/// compiled without <c>--compile</c> always embed their source.
/// </param>
public sealed record class CompilationProperties(
    DebugSymbolsMode DebugSymbolsMode = DebugSymbolsMode.Default,
    bool EnableAssertions = true,
    bool EnableIOOperations = true,
    bool EnableMathFlushToZero = false,
    OptimizationLevel OptimizationLevel = OptimizationLevel.O1,
    InliningMode InliningMode = InliningMode.Aggressive,
    MathMode MathMode = MathMode.Default,
    FusedMultiplyAddMode FusedMultiplyAddMode = FusedMultiplyAddMode.Fast,
    SignedOverflowMode SignedOverflowMode = SignedOverflowMode.Fast,
    StaticFieldMode StaticFieldMode = StaticFieldMode.Default,
    ArrayMode ArrayMode = ArrayMode.Default,
    int ConstantEvaluationBudget = CompilationProperties.DefaultConstantEvaluationBudget,
    bool EnableMetalNullSafeLocals = true,
    bool EnableSingleWarpVariants = true,
    bool EnableFallbackVariants = true,
    int LaunchIndexBits = 64,
    bool EmbedKernelSource = false)
{
    /// <summary>
    /// The default of <see cref="ConstantEvaluationBudget"/>.
    /// </summary>
    public const int DefaultConstantEvaluationBudget = 100_000;

    /// <summary>
    /// Represents the target platform to use.
    /// </summary>
    public TargetPlatform TargetPlatform { get; } = TargetPlatform.Platform64Bit;
}

#pragma warning restore CA1515
