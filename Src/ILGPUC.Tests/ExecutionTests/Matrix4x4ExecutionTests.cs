// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Matrix4x4ExecutionTests.cs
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
/// End-to-end tests for <see cref="System.Numerics.Matrix4x4.Decompose"/>
/// and <see cref="ILGPU.Numerics.Matrix4x4Extensions.TryDecomposeIterative"/>.
/// </summary>
public abstract class Matrix4x4ExecutionTests : ExecutionTestBase
{
    protected Matrix4x4ExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task Matrix4x4Decompose_AlignedTRS_ProducesCorrectOutput()
    {
        await VerifyProgramOutputWithToleranceAsync(
            "TestPrograms/Matrix4x4/Matrix4x4Decompose.cs",
            ["Kernels.DecomposeKernel"],
            [
                "2.00", "3.00", "4.00",
                "0.00", "0.00", "0.00", "1.00",
                "10.00", "20.00", "30.00",
            ]);
    }

    [SkippableFact]
    public async Task Matrix4x4DecomposeIterative_AlignedTRS_ProducesCorrectOutput()
    {
        await VerifyProgramOutputWithToleranceAsync(
            "TestPrograms/Matrix4x4/Matrix4x4DecomposeIterative.cs",
            ["Kernels.DecomposeIterativeKernel"],
            [
                "2.00", "3.00", "4.00",
                "0.00", "0.00", "0.00", "1.00",
                "10.00", "20.00", "30.00",
            ]);
    }

    /// <summary>
    /// Decompose, Invert, CreatePerspectiveFieldOfView and Plane.Transform of the
    /// device return the results of the BCL, including the returned flag, the
    /// identity rotation of non-rotation bases, the NaN result of singular matrices
    /// and the projection of an infinite far plane.
    /// </summary>
    [SkippableFact]
    public async Task Matrix4x4HostParity_MatchesBcl()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Matrix4x4/Matrix4x4HostParity.cs",
            [
                "Kernels.DecomposeKernel",
                "Kernels.InvertKernel",
                "Kernels.PerspectiveKernel",
                "Kernels.PlaneTransformKernel",
            ],
            ["OK Decompose", "OK Invert", "OK Perspective", "OK PlaneTransform"]);
    }

    /// <summary>
    /// TryDecomposeIterative decomposes rotations in every Shepperd branch,
    /// reflections, sheared and drifted matrices, singular and NaN matrices and matrices
    /// whose iteration budget is exhausted like on the host.
    /// </summary>
    [SkippableFact]
    public async Task Matrix4x4DecomposeIterative_Cases_MatchHost()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Matrix4x4/Matrix4x4DecomposeIterativeCases.cs",
            ["Kernels.DecomposeIterativeKernel"],
            ["OK Parity", "OK Reconstruction", "OK Rotation", "OK Singular", "OK NaN"]);
    }

    /// <summary>
    /// Structures that are carried through loops or assigned partially on different
    /// flow paths and loops with several exits compute the results of the host. These
    /// are the shapes that the library avoided before its workarounds were removed;
    /// the test pins that the compiler handles them, so that a regression is found.
    /// </summary>
    [SkippableFact]
    public async Task StructLoopShapes_MatchHost()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Matrix4x4/StructLoopShapes.cs",
            ["Kernels.StructLoopShapesKernel"],
            [
                "OK LoopCarriedStruct",
                "OK LoopCarriedMatrix",
                "OK PartialStructOnFlowPaths",
                "OK MultiExitLoop",
                "OK PartialStructInLoop",
                "OK PolarIteration",
            ]);
    }

    /// <summary>
    /// The remaining Matrix4x4, Quaternion, Matrix3x2 and Plane entry points that
    /// kernels use return the values of the BCL on the host, including the inversion
    /// of regular, singular and tiny Matrix3x2 values.
    /// </summary>
    [SkippableFact]
    public async Task RemapHostParity_MatchesBcl()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Matrix4x4/RemapHostParity.cs",
            [
                "Kernels.Matrix4x4Kernel",
                "Kernels.QuaternionKernel",
                "Kernels.Matrix3x2Kernel",
                "Kernels.PlaneKernel",
            ],
            ["OK Matrix4x4", "OK Quaternion", "OK Matrix3x2", "OK Plane"]);
    }

    /// <summary>
    /// Matrix4x4.Lerp and Matrix3x2.Lerp are exact at t = 0 and t = 1 for operands of
    /// very different magnitudes, and Matrix3x2.CreateRotation snaps to the exact
    /// values at multiples of a quarter turn, bit by bit like the BCL on the host.
    /// </summary>
    [SkippableFact]
    public async Task MatrixExactHostParity_MatchesBclBitwise()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Matrix4x4/MatrixExactHostParity.cs",
            ["Kernels.LerpKernel", "Kernels.RotationKernel"],
            ["OK Lerp", "OK Rotation"]);
    }
}
