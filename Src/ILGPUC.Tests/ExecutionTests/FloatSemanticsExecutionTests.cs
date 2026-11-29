// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FloatSemanticsExecutionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.ExecutionTests;

/// <summary>
/// IEEE semantics under the default math mode: NaN and infinity checks must
/// not be folded away by the native compiler. The fast math modes opt into
/// the native compilers' fast math.
/// </summary>
public abstract class FloatSemanticsExecutionTests : ExecutionTestBase
{
    protected FloatSemanticsExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task NaNInfinityChecks_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/NaNInfinityChecks.cs",
            ["Kernels.NaNInfinityChecksKernel"],
            ["0", "5", "2", "2"]);
    }

    /// <summary>
    /// Unordered comparisons (bge.un, blt.un) are true for NaN operands, and
    /// moving a constant to the right-hand side keeps the comparison ordered.
    /// </summary>
    [SkippableFact]
    public async Task NaNComparisons_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/NaNComparisons.cs",
            ["Kernels.NaNComparisonsKernel"],
            ["26", "8", "57", "22"]);
    }

    /// <summary>
    /// The % operator on floats is emitted as fmod.
    /// </summary>
    [SkippableFact]
    public async Task FloatRemainder_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/FloatRemainder.cs",
            ["Kernels.FloatRemainderKernel"],
            ["1.5", "-1.5", "2", "1.25"]);
    }

    /// <summary>
    /// The minimum int and long values are emitted as well-typed literals.
    /// </summary>
    [SkippableFact]
    public async Task SignBitMask_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/SignBitMask.cs",
            ["Kernels.SignBitMaskKernel"],
            ["1", "-1", "-1", "1"]);
    }

    /// <summary>
    /// MathF.Truncate and MathF.Round compile to device code on every backend.
    /// </summary>
    [SkippableFact]
    public async Task TruncateRound_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/TruncateRound.cs",
            ["Kernels.TruncateRoundKernel"],
            ["2", "3", "3", "-2", "-3", "-3", "2", "2", "3", "-3", "-4", "-4"]);
    }

    /// <summary>
    /// MathF.ReciprocalEstimate and MathF.ReciprocalSqrtEstimate, which .NET
    /// implements as calls to themselves that the JIT replaces, and the float
    /// methods that forward to them compile to device code on every backend.
    /// </summary>
    [SkippableFact]
    public async Task ReciprocalEstimates_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/ReciprocalEstimates.cs",
            ["Kernels.ReciprocalEstimatesKernel"],
            [
                "0.2500 0.5000 0.2500 0.5000 0.7500",
                "0.0625 0.2500 0.0625 0.2500 0.7500",
                "4.0000 2.0000 4.0000 2.0000 0.7500",
                "0.5000 0.7071 0.5000 0.7071 0.7500",
                "-0.1250 nan -0.1250 nan 0.7500",
                "inf inf inf inf 0.7500",
                "0.0000 0.0000 0.0000 0.0000 0.7500",
            ]);
    }

    /// <summary>
    /// float.MultiplyAddEstimate, which .NET implements as a call to itself
    /// that the JIT replaces, and float.Lerp, which calls it, compile to device
    /// code on every backend.
    /// </summary>
    [SkippableFact]
    public async Task MultiplyAddEstimate_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/MultiplyAddEstimate.cs",
            ["Kernels.MultiplyAddEstimateKernel"],
            ["10 6 10", "-1 -4 2.5", "-2.75 -0.625 -4.25", "5.5 3 3.5"]);
    }

    /// <summary>
    /// double.MultiplyAddEstimate and double.Lerp, with the same inputs as
    /// <see cref="MultiplyAddEstimate_ProducesCorrectOutput"/>.
    /// </summary>
    [SkippableFact]
    public async Task MultiplyAddEstimateDouble_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float64);
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/MultiplyAddEstimateDouble.cs",
            ["Kernels.MultiplyAddEstimateDoubleKernel"],
            ["10 6 10", "-1 -4 2.5", "-2.75 -0.625 -4.25", "5.5 3 3.5"]);
    }

    /// <summary>
    /// float.Clamp and INumber&lt;float&gt;.Clamp, whose .NET bodies throw if
    /// min &gt; max, compile to device code on every backend with bounds that are
    /// not constants. NaN and infinities give the .NET results; min &gt; max
    /// gives min (NaN for a NaN value), where .NET throws.
    /// </summary>
    [SkippableFact]
    public async Task FloatClamp_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/FloatClamp.cs",
            ["Kernels.FloatClampKernel"],
            [
                "3 3", "1 1", "2 2", "nan nan", "nan nan", "nan nan", "3 3", "1 1",
                "2 2", "-inf -inf", "3 3", "3 3", "nan nan", "mismatches 0",
            ]);
    }

    /// <summary>
    /// float.ClampNative, whose .NET body throws if min &gt; max, compiles to device
    /// code on every backend with bounds that are not constants. .NET leaves NaN and
    /// signed zeros to the platform; kernels give the results of float.Clamp, and
    /// min &gt; max gives min.
    /// </summary>
    [SkippableFact]
    public async Task FloatClampNative_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/FloatClampNative.cs",
            ["Kernels.FloatClampNativeKernel"],
            [
                "3 3", "1 1", "2 2", "nan nan", "nan nan", "nan nan", "3 3", "1 1",
                "2 2", "-inf -inf", "3 3", "3 3", "mismatches 0",
            ]);
    }

    /// <summary>
    /// double.ClampNative, with the inputs of the double.Clamp tests, including
    /// their signed zeros.
    /// </summary>
    [SkippableFact]
    public async Task FloatClampNativeDouble_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float64);
        Skip.If(
            Backend == BackendType.OpenCL,
            "OpenCL ordering of signed zeros is not verified on a device");
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/FloatClampNativeDouble.cs",
            ["Kernels.DoubleClampNativeKernel"],
            [
                "3 3", "1 1", "2 2", "nan nan", "nan nan", "nan nan", "0 0", "0 0",
                "-0 -0", "-0 -0", "-0 -0", "0 0", "3 3", "1 1", "2 2", "-inf -inf",
                "3 3", "3 3", "0 0", "mismatches 0",
            ]);
    }

    /// <summary>
    /// float.Clamp and INumber&lt;float&gt;.Clamp order -0 before +0, as .NET does.
    /// </summary>
    [SkippableFact]
    public async Task FloatClampSignedZeros_ProducesCorrectOutput()
    {
        Skip.If(
            Backend == BackendType.OpenCL,
            "OpenCL ordering of signed zeros is not verified on a device");
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/FloatClampSignedZeros.cs",
            ["Kernels.FloatClampSignedZerosKernel"],
            ["0 0", "0 0", "-0 -0", "-0 -0", "-0 -0", "0 0", "0 0", "mismatches 0"]);
    }

    /// <summary>
    /// double.Clamp and INumber&lt;double&gt;.Clamp, with the inputs of
    /// <see cref="FloatClamp_ProducesCorrectOutput"/>.
    /// </summary>
    [SkippableFact]
    public async Task FloatClampDouble_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float64);
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/FloatClampDouble.cs",
            ["Kernels.DoubleClampKernel"],
            [
                "3 3", "1 1", "2 2", "nan nan", "nan nan", "nan nan", "3 3", "1 1",
                "2 2", "-inf -inf", "3 3", "3 3", "nan nan", "mismatches 0",
            ]);
    }

    /// <summary>
    /// double.Clamp and INumber&lt;double&gt;.Clamp of signed zeros, with the
    /// inputs of <see cref="FloatClampSignedZeros_ProducesCorrectOutput"/>.
    /// </summary>
    [SkippableFact]
    public async Task FloatClampDoubleSignedZeros_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float64);
        Skip.If(
            Backend == BackendType.OpenCL,
            "OpenCL ordering of signed zeros is not verified on a device");
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/FloatClampDoubleSignedZeros.cs",
            ["Kernels.DoubleClampSignedZerosKernel"],
            ["0 0", "0 0", "-0 -0", "-0 -0", "-0 -0", "0 0", "0 0", "mismatches 0"]);
    }

    /// <summary>
    /// Math.Clamp(float, float, float) compares the value with the bounds as in
    /// .NET: a NaN bound is ignored and signed zeros are returned unchanged, unlike
    /// float.Clamp. min &gt; max gives min.
    /// </summary>
    [SkippableFact]
    public async Task MathClamp_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/MathClamp.cs",
            ["Kernels.MathClampKernel"],
            MathClampOutput);
    }

    /// <summary>
    /// Math.Clamp(double, double, double), with the inputs of
    /// <see cref="MathClamp_ProducesCorrectOutput"/>.
    /// </summary>
    [SkippableFact]
    public async Task MathClampDouble_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float64);
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/MathClampDouble.cs",
            ["Kernels.MathClampDoubleKernel"],
            MathClampOutput);
    }

    private static readonly string[] MathClampOutput =
    [
        "3", "1", "2", "nan", "2", "2", "3", "1", "nan", "-0", "0", "0", "-0", "0",
        "-0", "3", "1", "2", "3", "3", "3", "mismatches 0",
    ];

    /// <summary>
    /// Float min, max and clamp propagate NaN operands.
    /// </summary>
    [SkippableFact]
    public async Task NaNMinMax_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/NaNMinMax.cs",
            ["Kernels.NaNMinMaxKernel"],
            ["0", "0", "0", "0", "0", "1", "1", "1", "1", "1"]);
    }

    /// <summary>
    /// Float min and max order -0 below +0 like .NET, whichever operand holds
    /// which zero.
    /// </summary>
    [SkippableFact]
    public async Task SignedZeroMinMax_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/SignedZeroMinMax.cs",
            ["Kernels.SignedZeroMinMaxKernel"],
            ["mismatches 0"]);
    }

    /// <summary>
    /// Float warp reductions and scans with min and max order -0 below +0 like
    /// .NET, in the inclusive and exclusive scans and for every position of the
    /// zeros.
    /// </summary>
    [SkippableFact]
    public async Task SignedZeroWarpMinMax_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/SignedZeroWarpMinMax.cs",
            ["Kernels.AllReduceMaxKernel", "Kernels.AllReduceMinKernel",
             "Kernels.InclusiveScanMaxKernel", "Kernels.InclusiveScanMinKernel",
             "Kernels.ExclusiveScanMaxKernel", "Kernels.ExclusiveScanMinKernel"],
            ["mismatches 0"]);
    }

    /// <summary>
    /// Half warp reductions and scans with min and max order -0 below +0 like
    /// .NET, in the inclusive and exclusive scans and for every position of the
    /// zeros.
    /// </summary>
    [SkippableFact]
    public async Task SignedZeroWarpMinMaxHalf_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float16);
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/SignedZeroWarpMinMaxHalf.cs",
            ["Kernels.AllReduceMaxKernel", "Kernels.AllReduceMinKernel",
             "Kernels.InclusiveScanMaxKernel", "Kernels.InclusiveScanMinKernel",
             "Kernels.ExclusiveScanMaxKernel", "Kernels.ExclusiveScanMinKernel"],
            ["mismatches 0"]);
    }

    /// <summary>
    /// Double min and max order -0 below +0 like .NET.
    /// </summary>
    [SkippableFact]
    public async Task SignedZeroMinMaxDouble_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float64);
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/SignedZeroMinMaxDouble.cs",
            ["Kernels.SignedZeroMinMaxDoubleKernel"],
            ["mismatches 0"]);
    }

    /// <summary>
    /// Half min and max order -0 below +0 like .NET.
    /// </summary>
    [SkippableFact]
    public async Task SignedZeroMinMaxHalf_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float16);
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/SignedZeroMinMaxHalf.cs",
            ["Kernels.SignedZeroMinMaxHalfKernel"],
            ["mismatches 0"]);
    }

    /// <summary>
    /// Nested float min and max calls keep propagating NaN operands.
    /// </summary>
    [SkippableFact]
    public async Task NestedMinMax_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/NestedMinMax.cs",
            ["Kernels.NestedMinMaxKernel"],
            ["2", "NaN"]);
    }

    /// <summary>
    /// MathF.Pow and MathF.CopySign follow .NET on negative bases, signed
    /// zeros, infinities and NaNs, for per-lane, uniform and mixed operands.
    /// </summary>
    [SkippableFact]
    public async Task PowCopySign_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/PowCopySign.cs",
            ["Kernels.PowCopySignKernel"],
            [
                "1024 40000000 1024 C0000000 4",
                "-8 40000000 -8 C0000000 4",
                "4 40000000 4 C0000000 4",
                "nan 40000000 nan C0000000 4",
                "nan 41000000 nan C1000000 64",
                "-inf 80000000 -0.5 80000000 0",
                "inf 80000000 0.25 80000000 0",
                "-inf 7F800000 -8 FF800000 inf",
                "-0 FF800000 -0.125 FF800000 inf",
                "1 3F800000 inf BF800000 1",
                "1 7FC00000 1 FFC00000 nan",
                "1 C0400000 1 C0400000 9",
                "1 40400000 1 C0400000 9",
                "0 C0400000 0 C0400000 9",
                "0 FF800000 -0.5 FF800000 inf",
                "nan C0000000 nan C0000000 4",
                "nan 40A00000 nan C0A00000 25",
                "nan 7FC00000 -2 FFC00000 nan",
                "1 3F800000 nan BF800000 1",
                "1 BF800000 0 BF800000 1",
                "-0.125 C0000000",
            ]);
    }

    /// <summary>
    /// Math.Pow and Math.CopySign on doubles, with the same inputs as
    /// <see cref="PowCopySign_ProducesCorrectOutput"/>.
    /// </summary>
    [SkippableFact]
    public async Task PowCopySignDouble_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float64);
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/PowCopySignDouble.cs",
            ["Kernels.PowCopySignDoubleKernel"],
            [
                "1024 4000000000000000 1024 C000000000000000 4",
                "-8 4000000000000000 -8 C000000000000000 4",
                "4 4000000000000000 4 C000000000000000 4",
                "nan 4000000000000000 nan C000000000000000 4",
                "nan 4020000000000000 nan C020000000000000 64",
                "-inf 8000000000000000 -0.5 8000000000000000 0",
                "inf 8000000000000000 0.25 8000000000000000 0",
                "-inf 7FF0000000000000 -8 FFF0000000000000 inf",
                "-0 FFF0000000000000 -0.125 FFF0000000000000 inf",
                "1 3FF0000000000000 inf BFF0000000000000 1",
                "1 7FF8000000000000 1 FFF8000000000000 nan",
                "1 C008000000000000 1 C008000000000000 9",
                "1 4008000000000000 1 C008000000000000 9",
                "0 C008000000000000 0 C008000000000000 9",
                "0 FFF0000000000000 -0.5 FFF0000000000000 inf",
                "nan C000000000000000 nan C000000000000000 4",
                "nan 4014000000000000 nan C014000000000000 25",
                "nan 7FF8000000000000 -2 FFF8000000000000 nan",
                "1 3FF0000000000000 nan BFF0000000000000 1",
                "1 BFF0000000000000 0 BFF0000000000000 1",
                "-0.125 C000000000000000",
            ]);
    }

    /// <summary>
    /// The fast math mode still compiles and computes ordinary values.
    /// </summary>
    [SkippableFact]
    public async Task FastMath_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatConstant/PreciseFloatConstant.cs",
            ["Kernels.PreciseFloatConstantKernel"],
            ["1.2345678", "1.2345678", "1.2345678", "1.2345678"],
            new CompilationProperties(MathMode: MathMode.Fast));
    }

    /// <summary>
    /// Denormal inputs, products and sums are zero exactly if the kernel
    /// flushes denormals to zero, and XMath.FlushToZero is true if flushing to
    /// zero is enabled, a fast math mode of an accelerator whose fast math
    /// flushes denormals is requested, or on Metal. The CPU accelerator keeps
    /// denormals in all modes; Apple GPUs flush float denormals in all modes,
    /// as the Metal compiler has no option to keep them.
    /// </summary>
    [SkippableTheory]
    [InlineData(MathMode.Default, false)]
    [InlineData(MathMode.Default, true)]
    [InlineData(MathMode.Fast, false)]
    [InlineData(MathMode.Fast32BitOnly, true)]
    public async Task Denormals_FollowFlushToZero(MathMode mathMode, bool flushToZero)
    {
        Skip.If(
            Backend == BackendType.OpenCL,
            "Whether OpenCL devices flush denormals is not pinned yet");

        bool fast = mathMode != MathMode.Default;
        bool flushes = Backend switch
        {
            BackendType.CPU => false,
            BackendType.Metal => true,
            BackendType.Cuda or BackendType.ROCm => fast || flushToZero,
            _ => flushToZero,
        };
        bool reported = flushToZero ||
            Backend == BackendType.Metal ||
            (fast && Backend is BackendType.Cuda or BackendType.ROCm);
        var state = flushes ? "flushed" : "kept";
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/Denormals.cs",
            ["Kernels.DenormalsKernel"],
            [state, state, state, reported ? "1" : "0"],
            new CompilationProperties(
                MathMode: mathMode,
                EnableMathFlushToZero: flushToZero));
    }

    /// <summary>
    /// The 32-bit-only fast math mode compiles double arithmetic as float: the
    /// sum of 2^24, 1 and 1 loses both ones, while a double sum keeps them.
    /// </summary>
    [SkippableFact]
    public async Task Fast32BitOnly_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/Fast32BitOnly.cs",
            ["Kernels.Fast32BitOnlyKernel"],
            ["16777216", "16777216", "16777216", "16777216"],
            new CompilationProperties(MathMode: MathMode.Fast32BitOnly));
    }

    /// <summary>
    /// Without the 32-bit-only mode the same kernel sums in double and keeps both
    /// ones, which shows that the test of the mode distinguishes the arithmetic.
    /// </summary>
    [SkippableFact]
    public async Task Fast32BitOnly_DoubleSumKeepsOnes_WithoutTheMode()
    {
        RequireCapability(Backend, BackendCapability.Float64);
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/Fast32BitOnly.cs",
            ["Kernels.Fast32BitOnlyKernel"],
            ["16777218", "16777218", "16777218", "16777218"]);
    }

    /// <summary>
    /// Library methods that call a remapped method compile to the remapping:
    /// MathF.Sign, float.Sign and INumber&lt;float&gt;.Sign (which call Math.Sign),
    /// float.IsOddInteger (which calls float.IsInteger), float.Truncate and
    /// float.Round (which call MathF.Truncate and MathF.Round) match .NET.
    /// </summary>
    [SkippableFact]
    public async Task ForwardedSign_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/ForwardedSign.cs",
            ["Kernels.ForwardedSignKernel"],
            [
                "-1 -1 -1 -1 0 C0000000 C0000000",
                "0 0 0 0 0 80000000 80000000",
                "0 0 0 0 0 00000000 00000000",
                "1 1 1 1 1 40400000 40400000",
                "1 1 1 1 0 40800000 40800000",
                "-1 -1 -1 -1 1 C0400000 C0400000",
                "1 1 1 1 0 40000000 40000000",
                "-1 -1 -1 -1 0 FF800000 FF800000",
                "1 1 1 1 0 7F800000 7F800000",
                "1 1 1 1 0 00000000 00000000",
                "-1 -1 -1 -1 0 BF800000 C0000000",
                "1 1 1 1 1 4B7FFFFF 4B7FFFFF",
                "mismatches 0",
            ]);
    }

    /// <summary>
    /// double.Sign, INumber&lt;double&gt;.Sign, double.IsOddInteger,
    /// double.Truncate and double.Round, with the inputs of
    /// <see cref="ForwardedSign_ProducesCorrectOutput"/>, match .NET.
    /// </summary>
    [SkippableFact]
    public async Task ForwardedSignDouble_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float64);
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/ForwardedSignDouble.cs",
            ["Kernels.ForwardedSignDoubleKernel"],
            [
                "-1 -1 -1 0 C000000000000000 C000000000000000",
                "0 0 0 0 8000000000000000 8000000000000000",
                "0 0 0 0 0000000000000000 0000000000000000",
                "1 1 1 1 4008000000000000 4008000000000000",
                "1 1 1 0 4010000000000000 4010000000000000",
                "-1 -1 -1 1 C008000000000000 C008000000000000",
                "1 1 1 0 4000000000000000 4000000000000000",
                "-1 -1 -1 0 FFF0000000000000 FFF0000000000000",
                "1 1 1 0 7FF0000000000000 7FF0000000000000",
                "1 1 1 0 0000000000000000 0000000000000000",
                "-1 -1 -1 0 8000000000000000 8000000000000000",
                "1 1 1 1 433FFFFFFFFFFFFF 433FFFFFFFFFFFFF",
                "mismatches 0",
            ]);
    }

    /// <summary>
    /// MathF.Round rounds halfway cases in [1, 2) to even, MathF.Cbrt keeps the
    /// sign of negative inputs, XMath.Exp2 folds to 2^x, the remainders are
    /// computed on every backend, multiply-add works on per-lane values and
    /// float.IsInteger and float.IsOddInteger are exact.
    /// </summary>
    [SkippableFact]
    public async Task RoundingAndRoots_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/RoundingAndRoots.cs",
            ["Kernels.RoundingAndRootsKernel"],
            [
                "2000", "-2000", "1500", "9500", "250", "250", "750", "0", "0",
                "-2000", "2000", "-1500", "6500", "-250", "-250", "3750", "0", "0",
                "0", "0", "500", "8500", "500", "500", "-250", "0", "0",
                "2000", "-2000", "2500", "10500", "0", "0", "3750", "0", "0",
                "-2000", "2000", "-2000", "6000", "-750", "500", "6000", "1000", "0",
                "3000", "-3000", "3000", "11000", "500", "500", "6000", "1000", "1000",
                "1000", "-1000", "1250", "9250", "0", "0", "313", "0", "0",
                "-1000", "1000", "-750", "7250", "-750", "500", "1313", "0", "0"
            ]);
    }

    /// <summary>
    /// MathF.FusedMultiplyAdd rounds once on per-lane, uniform and mixed
    /// operands, XMath.IsOddInteger and XMath.Exp2 work on lane values, and
    /// MathF.Atan2 and XMath.Log work on per-lane and uniform operands.
    /// </summary>
    [SkippableFact]
    public async Task FusedMultiplyAdd_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/FusedMultiplyAdd.cs",
            ["Kernels.FusedMultiplyAddKernel"],
            [
                "1", "9", "-16383", "1", "125", "-359",
                "-983", "245", "3000", "3000", "6000",
                "9", "9", "9", "0", "4000", "124", "785", "124", "2000", "4000", "3000",
                "25", "9", "16409", "1", "32000", "62",
                "1190", "25", "4000", "6340", "3786",
                "49", "9", "32817", "0", "5657", "25", "896", "20", "2000", "6644", "1806"
            ]);
    }

    /// <summary>
    /// The double variants of <see cref="RoundingAndRoots_ProducesCorrectOutput"/>
    /// with per-lane, uniform and mixed fused multiply-adds.
    /// </summary>
    [SkippableFact]
    public async Task RoundingAndRootsDouble_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float64);
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/RoundingAndRootsDouble.cs",
            ["Kernels.RoundingAndRootsDoubleKernel"],
            [
                "2000", "-2000", "1500", "9500", "250", "250",
                "750", "0", "0", "1", "9", "-536870911",
                "-2000", "2000", "-1500", "6500", "-250", "-250",
                "3750", "0", "0", "9", "9", "9",
                "0", "0", "500", "8500", "500", "500",
                "-250", "0", "0", "25", "9", "536870937",
                "2000", "-2000", "2500", "10500", "0", "0",
                "3750", "0", "0", "49", "9", "1073741873",
                "-2000", "2000", "-2000", "6000", "-750", "500",
                "6000", "1000", "0", "81", "9", "1610612817",
                "3000", "-3000", "3000", "11000", "500", "500",
                "6000", "1000", "1000", "121", "9", "2147483769",
                "1000", "-1000", "1250", "9250", "0", "0",
                "313", "0", "0", "169", "9", "2684354729",
                "-1000", "1000", "-750", "7250", "-750", "500",
                "1313", "0", "0", "225", "9", "3221225697"
            ]);
    }

    /// <summary>
    /// MathF.Truncate and MathF.Round with every midpoint rounding mode match
    /// .NET bit for bit, and MathF.Cbrt and MathF.SinCos match it within the
    /// accuracy of the device's math library.
    /// </summary>
    [SkippableFact]
    public async Task NativeRounding_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/NativeRounding.cs",
            ["Kernels.RoundingKernel", "Kernels.CbrtSinCosKernel"],
            [
                "rounding: mismatches 0",
                "cbrt special: mismatches 0",
                "sincos special: mismatches 0",
                "cbrt: mismatches 0",
                "sincos: mismatches 0",
            ]);
    }

    /// <summary>
    /// Math.Truncate, Math.Round, Math.Cbrt and Math.SinCos on doubles, with
    /// the same checks as for floats.
    /// </summary>
    [SkippableFact]
    public async Task NativeRoundingDouble_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float64);
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/NativeRoundingDouble.cs",
            ["Kernels.RoundingKernel", "Kernels.CbrtSinCosKernel"],
            [
                "rounding: mismatches 0",
                "cbrt special: mismatches 0",
                "sincos special: mismatches 0",
                "cbrt: mismatches 0",
                "sincos: mismatches 0",
            ]);
    }

    /// <summary>
    /// Half.Truncate, Half.Round, Half.Cbrt and Half.SinCos on all half values.
    /// </summary>
    [SkippableFact]
    public async Task NativeRoundingHalf_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float16);
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/NativeRoundingHalf.cs",
            ["Kernels.HalfKernel"],
            ["rounding: mismatches 0", "cbrt: mismatches 0", "sincos: mismatches 0"]);
    }

    /// <summary>
    /// MathF.Round with digits matches .NET bit for bit for every midpoint
    /// rounding mode, including the sign of zero results.
    /// </summary>
    [SkippableFact]
    public async Task RoundDigits_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/RoundDigits.cs",
            ["Kernels.RoundDigitsKernel"],
            ["round digits: mismatches 0"]);
    }

    /// <summary>
    /// Math.Round with digits on doubles, with the same checks as for floats.
    /// </summary>
    [SkippableFact]
    public async Task RoundDigitsDouble_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float64);
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/RoundDigitsDouble.cs",
            ["Kernels.RoundDigitsKernel"],
            ["round digits: mismatches 0"]);
    }

    /// <summary>
    /// MathF.Round with digits rounds values up to 1e8 as in .NET, where scaling by
    /// the power of ten and back changes values in [1e7, 1e8).
    /// </summary>
    [SkippableFact]
    public async Task RoundDigitsLimit_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/RoundDigitsLimit.cs",
            ["Kernels.RoundDigitsKernel"],
            ["round digits limit: mismatches 0"]);
    }

    /// <summary>
    /// Math.Round with digits on doubles rounds values up to 1e16 as in .NET.
    /// </summary>
    [SkippableFact]
    public async Task RoundDigitsLimitDouble_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float64);
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/RoundDigitsLimitDouble.cs",
            ["Kernels.RoundDigitsKernel"],
            ["round digits limit: mismatches 0"]);
    }

    /// <summary>
    /// Float operations with constant zeros keep their IEEE 754 results (signed
    /// zeros, NaNs for infinities), nested constants are not reassociated, and
    /// constant IEEE remainders round the quotient to even.
    /// </summary>
    [SkippableFact]
    public async Task FloatIdentities_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/FloatIdentities.cs",
            ["Kernels.FloatIdentitiesKernel"],
            [
                "0", "0", "-2147483648", "-2147483648", "0", "0", "0", "-2147483648",
                "-2147483648", "0", "-1", "0", "-2147483648", "-1082130432", "0", "0",
                "0", "0", "0", "0", "-2147483648", "0", "0", "0", "-1", "0", "0",
                "-1082130432", "1069547520", "1069547520", "1069547520", "1069547520",
                "1069547520", "-1077936128", "-1077936128", "0", "0", "0", "1065353216",
                "0", "1055286887", "1056964608", "-1073741824", "-1073741824",
                "-1073741824", "-1073741824", "-1073741824", "1073741824", "1073741824",
                "-2147483648", "-2147483648", "0", "1065353216", "0", "-1088841318",
                "-1069547520", "-1", "-1", "-1", "-1", "-1", "-1", "-1", "-1", "-1",
                "-1", "-1", "-1", "-1", "-1", "2139095040", "2139095040", "2139095040",
                "2139095040", "2139095040", "-8388608", "-8388608", "-1", "-1", "-1",
                "-1", "2139095040", "2139095040", "2139095040", "-8388608", "-8388608",
                "-8388608", "-8388608", "-8388608", "2139095040", "2139095040", "-1",
                "-1", "-1", "-1", "-8388608", "-8388608", "-8388608", "1077936128",
                "1077936128", "1077936128", "1077936128", "1077936128", "-1069547520",
                "-1069547520", "0", "0", "0", "1065353216", "0", "1063675495",
                "1073741824"
            ]);
    }

    /// <summary>
    /// XMath.Log with a base matches .NET on pairs of special values, including
    /// the bases 1, 0, -0 and +infinity, for which .NET returns NaN, and so
    /// does MathF.Log with a base, whose .NET implementation is compiled.
    /// </summary>
    [SkippableFact]
    public async Task LogDegenerateBase_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/LogDegenerateBase.cs",
            ["Kernels.LogDegenerateBaseKernel"],
            [
                "lane: mismatches 0",
                "uniform base: mismatches 0",
                "uniform: mismatches 0",
                "MathF lane: mismatches 0",
            ]);
    }

    /// <summary>
    /// XMath.Log and Math.Log with a base on doubles, with the same inputs as
    /// <see cref="LogDegenerateBase_ProducesCorrectOutput"/>.
    /// </summary>
    [SkippableFact]
    public async Task LogDegenerateBaseDouble_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float64);
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/LogDegenerateBaseDouble.cs",
            ["Kernels.LogDegenerateBaseDoubleKernel"],
            [
                "lane: mismatches 0",
                "uniform base: mismatches 0",
                "uniform: mismatches 0",
                "Math lane: mismatches 0",
            ]);
    }

    /// <summary>
    /// Half.Log and XMath.Log with a base on halves, with the same inputs as
    /// <see cref="LogDegenerateBase_ProducesCorrectOutput"/>.
    /// </summary>
    [SkippableFact]
    public async Task LogDegenerateBaseHalf_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float16);
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/LogDegenerateBaseHalf.cs",
            ["Kernels.LogDegenerateBaseHalfKernel"],
            [
                "lane: mismatches 0",
                "uniform base: mismatches 0",
                "uniform: mismatches 0",
                "XMath lane: mismatches 0",
            ]);
    }

    /// <summary>
    /// MathF.IEEERemainder matches .NET bit for bit on large quotients, on
    /// quotients close to halfway between two integers, on halfway quotients
    /// and on special values.
    /// </summary>
    [SkippableFact]
    public async Task IEEERemainder_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/IEEERemainder.cs",
            ["Kernels.IEEERemainderKernel"],
            [
                "large quotients: mismatches 0",
                "near halfway: mismatches 0",
                "halfway: mismatches 0",
                "special values: mismatches 0",
            ]);
    }

    /// <summary>
    /// Rcp and Rsqrt of float and Half operands, per lane and uniform.
    /// </summary>
    [SkippableFact]
    public async Task ReciprocalIntrinsics_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/ReciprocalIntrinsics.cs",
            ["Kernels.ReciprocalIntrinsicsKernel"],
            [
                "100", "100", "100", "100",
                "50", "71", "50", "71",
                "33", "58", "33", "58",
                "25", "50", "25", "50",
                "25", "50", "25", "50"
            ]);
    }

    /// <summary>
    /// Rcp and Rsqrt of double operands, per lane and uniform.
    /// </summary>
    [SkippableFact]
    public async Task ReciprocalIntrinsicsDouble_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float64);
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/ReciprocalIntrinsicsDouble.cs",
            ["Kernels.ReciprocalIntrinsicsDoubleKernel"],
            [
                "100", "100",
                "50", "71",
                "33", "58",
                "25", "50",
                "25", "50"
            ]);
    }

    /// <summary>
    /// MathF.FusedMultiplyAdd with constant factors, also with three constants,
    /// rounds once: the IR does not fold the product alone.
    /// </summary>
    [SkippableFact]
    public async Task FusedMultiplyAddConstants_RoundsOnce()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/FusedMultiplyAddConstants.cs",
            ["Kernels.FusedMultiplyAddConstantsKernel"],
            ["-1308622848", "-1308622848"]);
    }

    /// <summary>
    /// Conversions of single precision values to nint and nuint truncate like the
    /// host.
    /// </summary>
    [SkippableFact]
    public async Task FloatNativeIntConversions_MatchTheHost()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/HalfPrecision/FloatNativeIntConversions.cs",
            ["Kernels.FloatNativeIntKernel"],
            ["1 1", "-1 1", "100 100", "65535 65535"]);
    }

    /// <summary>
    /// MathF.Atan2 and MathF.Log with a base on per-lane values, and XMath.Atan2
    /// and XMath.Log with a base on uniform arguments, match .NET in all four
    /// quadrants, on the axes, on signed zeros and on special inputs.
    /// </summary>
    [SkippableFact]
    public async Task BinaryMathFunctions_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FloatSemantics/BinaryMathFunctions.cs",
            ["Kernels.BinaryMathFunctionsKernel"],
            [
                "atan2: mismatches 0",
                "atan2 special values: mismatches 0",
                "log: mismatches 0",
                "log special values: mismatches 0",
            ]);
    }
}
