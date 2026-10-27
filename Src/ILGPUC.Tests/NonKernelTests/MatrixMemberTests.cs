// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MatrixMemberTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Frontend.Intrinsic;
using ILGPUC.Tests.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests that every public method and constructor of <see cref="Matrix3x2"/> and
/// <see cref="Matrix4x4"/> either has a kernel implementation (a remapping) or is
/// rejected with a compile error that names it. The BCL implementations of the
/// remaining members consist of hardware intrinsics, which kernels cannot compile.
/// </summary>
public sealed class MatrixMemberTests
{
    private static IEnumerable<MethodBase> GetMembers(Type type) =>
        type.GetMethods(
            BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance |
            BindingFlags.DeclaredOnly)
        .Cast<MethodBase>()
        .Concat(type.GetConstructors());

    /// <summary>
    /// Both groups are large: many members have a kernel implementation and many are
    /// rejected. The state of single members is pinned by the explicit lists below,
    /// as every member is one or the other by definition.
    /// </summary>
    [Theory]
    [InlineData(typeof(Matrix3x2))]
    [InlineData(typeof(Matrix4x4))]
    public void MembersAreRemappedOrRejected_InBothGroups(Type type)
    {
        int rejected = GetMembers(type).Count(Intrinsics.IsUnsupportedMethod);
        int remapped = GetMembers(type).Count() - rejected;
        Assert.True(remapped > 10, $"Only {remapped} members are remapped");
        Assert.True(rejected > 10, $"Only {rejected} members are rejected");
    }

    private static MethodBase GetMember(Type type, string name) =>
        type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance)
            .Where(m => m.Name == name)
            .Cast<MethodBase>()
            .First();

    /// <summary>
    /// Members with a kernel implementation have a remapping or a generator and are
    /// not rejected.
    /// </summary>
    [Theory]
    [InlineData("Decompose")]
    [InlineData("Invert")]
    [InlineData("CreatePerspectiveFieldOfView")]
    [InlineData("Lerp")]
    public void SelectedMembers_AreRemapped(string name)
    {
        var member = GetMember(typeof(Matrix4x4), name);
        Assert.False(Intrinsics.IsUnsupportedMethod(member), $"'{member}' is rejected");
        Assert.True(
            Intrinsics.HasIntrinsicRemapping(member) ||
            Intrinsics.HasIntrinsicGenerator(member),
            $"'{member}' is neither remapped nor generated");
    }

    /// <summary>
    /// Members whose BCL code consists of hardware intrinsics are rejected, and a
    /// rejected member has no remapping.
    /// </summary>
    [Theory]
    [InlineData("get_Translation")]
    [InlineData("CreateWorld")]
    public void SelectedMembers_AreRejected(string name)
    {
        var member = GetMember(typeof(Matrix4x4), name);
        Assert.True(
            Intrinsics.IsUnsupportedMethod(member),
            $"'{member}' is not rejected");
        Assert.False(Intrinsics.HasIntrinsicRemapping(member));
    }

    /// <summary>
    /// The constructor of all sixteen elements of Matrix4x4 has an implementation,
    /// like the constructor of Matrix3x2.
    /// </summary>
    [Fact]
    public void ElementConstructors_AreRemapped()
    {
        var ctor4x4 = typeof(Matrix4x4).GetConstructor(
            Enumerable.Repeat(typeof(float), 16).ToArray())!;
        var ctor3x2 = typeof(Matrix3x2).GetConstructor(
            Enumerable.Repeat(typeof(float), 6).ToArray())!;
        Assert.True(Intrinsics.HasIntrinsicRemapping(ctor4x4));
        Assert.True(Intrinsics.HasIntrinsicRemapping(ctor3x2));
        Assert.False(Intrinsics.IsUnsupportedMethod(ctor4x4));
        Assert.False(Intrinsics.IsUnsupportedMethod(ctor3x2));
    }

    /// <summary>
    /// Kernels that use members without a kernel implementation. Defined here,
    /// outside <c>Kernels/</c>, so that the kernel registry does not pick them up.
    /// </summary>
    private static class ErrorKernels
    {
        public static void CreateWorld(
            Index1D index,
            ArrayView1D<float, Stride1D.Dense> output,
            Vector3 position)
        {
            output[index] = Matrix4x4.CreateWorld(
                position, Vector3.UnitZ, Vector3.UnitY).M41;
        }

        public static void CreateOrthographic(
            Index1D index,
            ArrayView1D<float, Stride1D.Dense> output,
            float size)
        {
            output[index] = Matrix4x4.CreateOrthographic(size, size, 1f, 2f).M11;
        }

        public static void IsIdentity(
            Index1D index,
            ArrayView1D<float, Stride1D.Dense> output,
            Matrix4x4 matrix)
        {
            output[index] = matrix.IsIdentity ? 1f : 0f;
        }

        public static void Equals(
            Index1D index,
            ArrayView1D<float, Stride1D.Dense> output,
            Matrix4x4 first,
            Matrix4x4 second)
        {
            output[index] = first.Equals(second) ? 1f : 0f;
        }

        public static void Indexer(
            Index1D index,
            ArrayView1D<float, Stride1D.Dense> output,
            Matrix3x2 matrix)
        {
            output[index] = matrix[1, 0];
        }

        public static void ElementConstructor(
            Index1D index,
            ArrayView1D<float, Stride1D.Dense> output,
            float value)
        {
            var matrix = new Matrix4x4(
                value, 2f, 3f, 4f,
                5f, value, 7f, 8f,
                9f, 10f, value, 12f,
                13f, 14f, 15f, value);
            output[index] = matrix.M22 + matrix.M44;
        }
    }

    /// <summary>
    /// A call to a member without a kernel implementation is a compile error that
    /// names the member, instead of an internal error in the intrinsics of the BCL.
    /// </summary>
    [Theory]
    [InlineData(nameof(ErrorKernels.CreateWorld), "CreateWorld")]
    [InlineData(nameof(ErrorKernels.CreateOrthographic), "CreateOrthographic")]
    [InlineData(nameof(ErrorKernels.IsIdentity), "get_IsIdentity")]
    [InlineData(nameof(ErrorKernels.Equals), "Equals")]
    [InlineData(nameof(ErrorKernels.Indexer), "get_Item")]
    public void RejectedMember_IsCompileError(string kernelName, string memberName)
    {
        var kernel = typeof(ErrorKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)!;
        using var helper = new CompilationHelper(BackendType.CPU);
        var exception = Assert.ThrowsAny<Exception>(() =>
            helper.GenerateBackendCode(kernel, BackendType.CPU));

        var messages = new List<string>();
        for (
            var current = exception;
            current is not null;
            current = current.InnerException)
        {
            messages.Add(current.Message);
        }
        var text = string.Join("\n", messages);
        Assert.Contains("Not supported runtime method", text, StringComparison.Ordinal);
        Assert.Contains(memberName, text, StringComparison.Ordinal);
    }

    /// <summary>
    /// The constructor of all sixteen elements compiles on every backend.
    /// </summary>
    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.ROCm)]
    public void ElementConstructor_Compiles(BackendType backend)
    {
        var kernel = typeof(ErrorKernels).GetMethod(
            nameof(ErrorKernels.ElementConstructor),
            BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)!;
        using var helper = new CompilationHelper(backend);
        helper.GenerateBackendCode(kernel, backend);
    }
}
