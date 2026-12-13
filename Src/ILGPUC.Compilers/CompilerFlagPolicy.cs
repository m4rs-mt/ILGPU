// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CompilerFlagPolicy.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace ILGPUC.Compilers;

/// <summary>
/// Decides which extra flags (<see cref="CompileRequest.ExtraFlags"/>) a compile
/// request may pass to the native compiler of its target.
/// </summary>
/// <remarks>
/// Only the flags that ILGPU's backends emit are allowed, with the values these
/// switches take: the target architecture (<c>-gencode=</c>, <c>--offload-arch=</c>),
/// the math modes (<c>--use_fast_math</c>, <c>-ffast-math</c>,
/// <c>-cl-fast-relaxed-math</c>), flushing denormals to zero, multiply-add fusion
/// (<c>--fmad=</c>, <c>-ffp-contract=</c>), wrapping signed integer arithmetic
/// (<c>-fwrapv</c>), the logging of the device output of Metal
/// (<c>-fmetal-enable-logging</c>) and the optimization level. Every other flag is
/// rejected, since the native compilers take flags that write files (<c>-o</c>,
/// <c>-MF</c>, <c>-save-temps</c>), read files (<c>-include</c>, response files
/// <c>@file</c>), load code (<c>-fplugin=</c>, <c>-Xclang -load</c>) or change the input
/// language and target, which a compiler service must not run on behalf of its clients.
/// Flags have no quoting: they are separated by whitespace, and quotes, backslashes,
/// control characters and shell metacharacters are rejected before any flag is checked.
/// </remarks>
public static partial class CompilerFlagPolicy
{
    /// <summary>
    /// An allowed flag: a pattern a whole flag must match and its description in
    /// error messages.
    /// </summary>
    private sealed class Rule(string pattern, string description)
    {
        private readonly Regex _regex = new(
            $"^(?:{pattern})\\z",
            RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);

        public string Description { get; } = description;

        public bool IsMatch(string flag) => _regex.IsMatch(flag);
    }

    /// <summary>
    /// The longest part of a rejected flag that error messages quote.
    /// </summary>
    private const int MaxQuotedFlagLength = 80;

    /// <summary>
    /// The pattern of the processors of hipcc: the numbers of the GFX version with
    /// the hexadecimal digits of its steppings (<c>gfx90a</c>, <c>gfx1100</c>), the
    /// generic targets (<c>gfx10-3-generic</c>) and optional target features
    /// (<c>gfx90a:sramecc+:xnack-</c>).
    /// </summary>
    private const string OffloadArchPattern =
        "gfx[0-9]+[0-9a-f]*(-[0-9]+)*(-generic)?(:[0-9a-z_]+[+-])*";

    private static readonly Rule OptimizationLevel = new("-O[0-3]", "-O0 to -O3");

    /// <summary>
    /// The flags of nvcc: the virtual architecture of the PTX the CUDA backend
    /// embeds (<c>-gencode=arch=compute_80,code=compute_80</c>), the fast math
    /// modes, flushing to zero and fusion.
    /// </summary>
    private static readonly Rule[] CudaRules =
    [
        new(
            "-gencode=arch=compute_[0-9]+[af]?,code=(compute|sm)_[0-9]+[af]?",
            "-gencode=arch=compute_<N>,code=compute_<N> (or code=sm_<N>)"),
        new(
            "(-arch|--gpu-architecture)=(compute|sm)_[0-9]+[af]?",
            "-arch=sm_<N> and --gpu-architecture=sm_<N> (or compute_<N>)"),
        new("--use_fast_math", "--use_fast_math"),
        new("--ftz=(true|false)", "--ftz=true|false"),
        new("--fmad=(true|false)", "--fmad=true|false"),
        OptimizationLevel,
    ];

    /// <summary>
    /// The flags of hipcc: the processor of the code object, with optional target
    /// features (<c>gfx90a:sramecc+:xnack-</c>), the fast math modes, flushing to
    /// zero, fusion and wrapping signed arithmetic. <c>-S</c> only makes hipcc write
    /// assembly instead of a code object to the output file the compiler names.
    /// </summary>
    private static readonly Rule[] HipRules =
    [
        new(
            $"--offload-arch={OffloadArchPattern}",
            "--offload-arch=gfx<ID>[:<feature>+|-]..."),
        new("-f(no-)?fast-math", "-ffast-math, -fno-fast-math"),
        new(
            "-f(no-)?gpu-flush-denormals-to-zero",
            "-fgpu-flush-denormals-to-zero, -fno-gpu-flush-denormals-to-zero"),
        new("-ffp-contract=(on|off|fast)", "-ffp-contract=on|off|fast"),
        new("-f(no-)?wrapv", "-fwrapv, -fno-wrapv"),
        OptimizationLevel,
        new("-S", "-S"),
    ];

    /// <summary>
    /// The flags of the Metal compiler: its fast math (on by default) and fusion.
    /// </summary>
    private static readonly Rule[] MetalRules =
    [
        new("-f(no-)?fast-math", "-ffast-math, -fno-fast-math"),
        new("-ffp-contract=(on|off|fast)", "-ffp-contract=on|off|fast"),
        new("-fmetal-enable-logging", "-fmetal-enable-logging"),
        OptimizationLevel,
    ];

    /// <summary>
    /// The OpenCL build options of the math modes and flushing to zero.
    /// </summary>
    private static readonly Rule OpenCLMathOptions = new(
        "-cl-(fast-relaxed-math|denorms-are-zero|no-signed-zeros|finite-math-only)",
        "-cl-fast-relaxed-math, -cl-denorms-are-zero, -cl-no-signed-zeros, " +
        "-cl-finite-math-only");

    /// <summary>
    /// The build options of ocloc, whose OpenCL front-end rejects <c>-O</c> levels.
    /// </summary>
    private static readonly Rule[] OpenCLIntelRules = [OpenCLMathOptions];

    /// <summary>
    /// The flags of clang compiling OpenCL C to SPIR-V.
    /// </summary>
    private static readonly Rule[] OpenCLAmdRules =
        [OpenCLMathOptions, OptimizationLevel];

    /// <summary>
    /// Returns true if the given processor, such as <c>gfx1100</c> or
    /// <c>gfx90a:sramecc+</c>, is allowed in the <c>--offload-arch</c> flag of hipcc.
    /// </summary>
    /// <param name="architecture">The ROCm architecture.</param>
    public static bool IsValidOffloadArch(string architecture) =>
        OffloadArchRegex().IsMatch(architecture);

    /// <summary>
    /// Validates the extra flags of a compile request for the given target and
    /// splits them at whitespace into one argument per flag.
    /// </summary>
    /// <param name="target">The target whose native compiler gets the flags.</param>
    /// <param name="flags">The extra flags, separated by whitespace.</param>
    /// <param name="arguments">
    /// The flags, or none if <paramref name="flags"/> is <c>null</c> or whitespace.
    /// </param>
    /// <param name="error">
    /// The reason the flags are rejected, or <c>null</c> if they are allowed.
    /// </param>
    /// <returns>True if every flag is allowed for <paramref name="target"/>.</returns>
    public static bool TryValidate(
        CompilationTarget target,
        string? flags,
        out string[] arguments,
        [NotNullWhen(false)] out string? error)
    {
        arguments = [];
        error = null;
        if (string.IsNullOrWhiteSpace(flags))
            return true;

        // Reject shell metacharacters, quotes, backslashes and control characters
        if (DisallowedCharsRegex().Match(flags) is { Success: true } match)
        {
            error = "Compiler flags contain disallowed characters: " +
                $"U+{(int)match.Value[0]:X4}";
            return false;
        }

        if (GetRules(target) is not { } rules)
        {
            error = $"Unknown compilation target: {target}";
            return false;
        }

        var split = flags.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (var flag in split)
        {
            if (rules.Any(rule => rule.IsMatch(flag)))
                continue;

            var quoted = flag.Length > MaxQuotedFlagLength
                ? string.Concat(flag.AsSpan(0, MaxQuotedFlagLength), "...")
                : flag;
            error = $"Compiler flag '{quoted}' is not allowed for target {target}. " +
                "Allowed flags: " +
                string.Join("; ", rules.Select(rule => rule.Description)) + ".";
            return false;
        }

        arguments = split;
        return true;
    }

    /// <summary>
    /// Validates the extra flags of a compile request for the given target and
    /// splits them at whitespace into one argument per flag.
    /// </summary>
    /// <param name="target">The target whose native compiler gets the flags.</param>
    /// <param name="flags">The extra flags, separated by whitespace.</param>
    /// <returns>
    /// The flags, or none if <paramref name="flags"/> is <c>null</c> or whitespace.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when a flag is not allowed for <paramref name="target"/>.
    /// </exception>
    public static string[] Validate(CompilationTarget target, string? flags) =>
        TryValidate(target, flags, out var arguments, out var error)
            ? arguments
            : throw new ArgumentException(error);

    private static Rule[]? GetRules(CompilationTarget target) => target switch
    {
        CompilationTarget.Cuda => CudaRules,
        CompilationTarget.Hip => HipRules,
        CompilationTarget.Metal => MetalRules,
        CompilationTarget.OpenCLIntel => OpenCLIntelRules,
        CompilationTarget.OpenCLAmd => OpenCLAmdRules,
        _ => null,
    };

    [GeneratedRegex($"^{OffloadArchPattern}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex OffloadArchRegex();

    [GeneratedRegex(@"[;|&`$\(\){}!<>""'\\]|[\p{Cc}-[\t\n\v\f\r]]")]
    private static partial Regex DisallowedCharsRegex();
}
