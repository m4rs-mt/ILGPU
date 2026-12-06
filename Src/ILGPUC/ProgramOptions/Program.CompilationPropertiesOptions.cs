// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Program.CompilationPropertiesOptions.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
using System.CommandLine;

namespace ILGPUC;

sealed partial class Program
{
    /// <summary>
    /// Registers compilation properties command-line switches.
    /// </summary>
    internal sealed class CompilationPropertiesOptions
    {
        /// <summary>Debug symbols mode to embed in generated code.</summary>
        readonly Option<DebugSymbolsMode> _debugSymbolsOption = new("--debug-symbols")
        {
            Description = "Debug symbols mode to use: Default maps the C# code of CPU kernels to the source lines of the kernels with #line directives (other backends ignore it), None (the default) emits none",
            DefaultValueFactory = static _ => DebugSymbolsMode.None
        };

        /// <summary>Optimization level applied during kernel compilation.</summary>
        readonly Option<OptimizationLevel> _optLevelOption = new(
            "-opt",
            "--optimization-level")
        {
            Description = "Optimization level to use (default O1)",
            DefaultValueFactory = static _ => OptimizationLevel.O1
        };

        /// <summary>
        /// Keeps or removes assertions in the kernel IR. No backend checks assertions in
        /// kernels yet, so kept assertions are not emitted into the generated kernel.
        /// </summary>
        readonly Option<bool> _assertionsOption = new("-assert", "--assertions")
        {
            Description =
                "Keeps assertions in the kernel IR (not checked in kernels on any " +
                "backend yet; kernels with assertions are reported with warning " +
                "ILGPU1221)",
            DefaultValueFactory = static _ => false
        };

        /// <summary>Enables or disables I/O operations (e.g., printf) in the generated kernel.</summary>
        readonly Option<bool> _ioOperationsOption = new("-io", "--io-operations")
        {
            Description =
                "Enables or disables IO operations (Interop.Write and Interop.WriteLine)",
            DefaultValueFactory = static _ => false
        };

        /// <summary>Controls function-call inlining aggressiveness during optimization.</summary>
        readonly Option<InliningMode> _inliningModeOption = new("--inline")
        {
            Description = "Specifies inlining mode to use",
            DefaultValueFactory = static _ => InliningMode.Aggressive
        };

        /// <summary>Selects the math-precision mode for floating-point operations.</summary>
        readonly Option<MathMode> _mathModeOption = new("--math")
        {
            Description = "Specifies math operations mode to use",
            DefaultValueFactory = static _ => MathMode.Default
        };

        /// <summary>Controls the fusion of multiplications and additions into multiply-adds.</summary>
        readonly Option<FusedMultiplyAddMode> _fusedMultiplyAddOption = new("--fma")
        {
            Description = "Specifies whether multiplications and additions may be fused into multiply-adds (Fast, the default) or not (Off)",
            DefaultValueFactory = static _ => FusedMultiplyAddMode.Fast
        };

        /// <summary>Controls whether signed integer arithmetic that overflows wraps around.</summary>
        readonly Option<SignedOverflowMode> _signedOverflowOption = new("--signed-overflow")
        {
            Description = "Specifies whether the native compilers may assume that signed integer arithmetic never overflows (Fast, the default) or whether it wraps around (Wrap)",
            DefaultValueFactory = static _ => SignedOverflowMode.Fast
        };

        /// <summary>Keeps the thread storage of kernels away from address 0.</summary>
        readonly Option<bool> _metalNullSafeLocalsOption = new("--metal-null-safe-locals")
        {
            Description = "Keeps local arrays and the locals whose address is taken away from address 0 on Cuda, ROCm, OpenCL and Metal, where the first of them can be placed there and compare equal to null (true, the default) or not (false, which saves one element per array but can make such comparisons true; despite the name, this applies to all of these backends)",
            DefaultValueFactory = static _ => true
        };

        /// <summary>
        /// Compiles a variant of grouped kernels with group collectives for groups of
        /// one warp.
        /// </summary>
        readonly Option<bool> _singleWarpVariantsOption = new("--single-warp-variants")
        {
            Description = "Compiles a variant of explicitly grouped CUDA, ROCm and Metal kernels with group reductions, scans or radix sorts for groups of at most one warp, which their launchers run for such groups (true, the default) or not (false)",
            DefaultValueFactory = static _ => true
        };

        /// <summary>
        /// Compiles a variant of OpenCL kernels with work-group collective functions
        /// for devices without them.
        /// </summary>
        readonly Option<bool> _fallbackVariantsOption = new("--fallback-variants")
        {
            Description = "Compiles a fallback variant of OpenCL kernels that use the work-group collective functions, optional in OpenCL C 3.0, which devices without them load instead (true, the default) or not (false)",
            DefaultValueFactory = static _ => true
        };

        /// <summary>The width of launch indices.</summary>
        readonly Option<int> _launchIndicesOption = CreateLaunchIndicesOption();

        /// <summary>
        /// Creates the option for the width of launch indices, 32 or 64.
        /// </summary>
        static Option<int> CreateLaunchIndicesOption()
        {
            var option = new Option<int>("--launch-indices")
            {
                Description = "Width of launch indices: 64 (the default) launches beyond the range of int in chunks, 32 launches once without hidden launch values and rejects larger launches",
                DefaultValueFactory = static _ => 64
            };
            option.AcceptOnlyFromAmong("32", "64");
            return option;
        }

        /// <summary>Embeds the kernel source next to the native binary.</summary>
        readonly Option<bool> _embedSourceOption = new("--embed-source")
        {
            Description = "Embeds the generated kernel source next to the native binary of --compile (true) or not (false, the default); the Metal runtime compiles it again without optimizations when Apple's GPU compiler fails on a kernel",
            DefaultValueFactory = static _ => false
        };

        /// <summary>Forces floating-point math to flush denormal values to zero.</summary>
        readonly Option<bool> _mathFlushToZeroOption = new("--ftz")
        {
            Description = "Forces math operations to use flush-to-zero for performance",
            DefaultValueFactory = static _ => false
        };

        /// <summary>Governs how static fields in kernel code are handled.</summary>
        readonly Option<StaticFieldMode> _staticFieldModeOption = new("--static-fields")
        {
            Description = "Specifies static field mode to use",
            DefaultValueFactory = static _ => StaticFieldMode.Default
        };

        /// <summary>Governs how managed arrays in kernel code are handled.</summary>
        readonly Option<ArrayMode> _arrayModeOption = new("--arrays")
        {
            Description = "Specifies array mode to use",
            DefaultValueFactory = static _ => ArrayMode.Default
        };

        /// <summary>
        /// Convenience flag that sets all debug-related options
        /// (symbols, assertions, I/O, O0).
        /// </summary>
        readonly Option<bool> _debugOption = new("-d", "--debug")
        {
            Description =
                "Enables all debug-related settings (like assertions and IO; " +
                "assertions are not checked in kernels yet)",
            DefaultValueFactory = static _ => false
        };

        /// <summary>
        /// The instruction budget for evaluating helper predicates at compile time.
        /// </summary>
        readonly Option<int> _constantEvaluationBudgetOption =
            new("--constant-evaluation-budget")
            {
                Description =
                    "Number of IL instructions the frontend may interpret to " +
                    "evaluate one call of a helper predicate at compile time",
                DefaultValueFactory = static _ =>
                    CompilationProperties.DefaultConstantEvaluationBudget,
            };

        /// <summary>
        /// Convenience flag that sets all release-related options
        /// (no symbols, no assertions, O2).
        /// </summary>
        readonly Option<bool> _releaseOption = new("-r", "--release")
        {
            Description = "Enables all release-related settings",
            DefaultValueFactory = static _ => false
        };

        /// <summary>
        /// Registers all options to control compilation properties with the command.
        /// </summary>
        /// <param name="command">The command to attach options to.</param>
        public CompilationPropertiesOptions(Command command)
        {
            command.Add(_debugSymbolsOption);
            command.Add(_optLevelOption);
            command.Add(_assertionsOption);
            command.Add(_ioOperationsOption);

            command.Add(_inliningModeOption);
            command.Add(_mathModeOption);
            command.Add(_fusedMultiplyAddOption);
            command.Add(_signedOverflowOption);
            command.Add(_mathFlushToZeroOption);
            command.Add(_staticFieldModeOption);
            command.Add(_arrayModeOption);
            command.Add(_constantEvaluationBudgetOption);
            command.Add(_metalNullSafeLocalsOption);
            command.Add(_singleWarpVariantsOption);
            command.Add(_fallbackVariantsOption);
            command.Add(_launchIndicesOption);
            command.Add(_embedSourceOption);

            command.Add(_debugOption);
            command.Add(_releaseOption);
        }

        /// <summary>
        /// Gets compilation properties from the given parse result.
        /// </summary>
        /// <param name="result">The parse result as input.</param>
        /// <returns>The determined compilation properties.</returns>
        public CompilationProperties GetProperties(ParseResult result)
        {
            var properties = new CompilationProperties
            {
                DebugSymbolsMode = result.GetValue(_debugSymbolsOption),
                OptimizationLevel = result.GetValue(_optLevelOption),
                EnableAssertions = result.GetValue(_assertionsOption),
                EnableIOOperations = result.GetValue(_ioOperationsOption),

                InliningMode = result.GetValue(_inliningModeOption),
                MathMode = result.GetValue(_mathModeOption),
                FusedMultiplyAddMode = result.GetValue(_fusedMultiplyAddOption),
                SignedOverflowMode = result.GetValue(_signedOverflowOption),
                EnableMathFlushToZero = result.GetValue(_mathFlushToZeroOption),
                StaticFieldMode = result.GetValue(_staticFieldModeOption),
                ArrayMode = result.GetValue(_arrayModeOption),
                ConstantEvaluationBudget =
                    result.GetValue(_constantEvaluationBudgetOption),
                EnableMetalNullSafeLocals =
                    result.GetValue(_metalNullSafeLocalsOption),
                EnableSingleWarpVariants =
                    result.GetValue(_singleWarpVariantsOption),
                EnableFallbackVariants =
                    result.GetValue(_fallbackVariantsOption),
                LaunchIndexBits = result.GetValue(_launchIndicesOption),
                EmbedKernelSource = result.GetValue(_embedSourceOption),
            };

            if (result.GetValue(_debugOption))
            {
                properties = properties with
                {
                    DebugSymbolsMode = DebugSymbolsMode.Default,
                    OptimizationLevel = OptimizationLevel.O0,
                    EnableAssertions = true,
                    EnableIOOperations = true,
                };
            }
            if (result.GetValue(_releaseOption))
            {
                properties = properties with
                {
                    DebugSymbolsMode = DebugSymbolsMode.None,
                    OptimizationLevel = OptimizationLevel.O2,
                    EnableAssertions = false,
                    EnableIOOperations = false,
                };
            }

            return properties;
        }
    }
}
