// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelParameterLayoutTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.IR.ModuleValues;
using ILGPUC.Tests.Framework;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks the size and alignment that the backends count for the views of a kernel
/// in the parameter limits.
/// </summary>
public sealed class KernelParameterLayoutTests
{
    /// <summary>
    /// A kernel outside the kernel registry that takes a view.
    /// </summary>
    internal static class LayoutKernels
    {
        public static void ViewKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = 1;
    }

    /// <summary>
    /// A view takes 16 bytes with an alignment of 8 in the parameter buffer on
    /// every backend: the layout of the view type of the IR.
    /// </summary>
    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    public void ViewParameter_Takes16BytesAligned8(BackendType backendType)
    {
        var kernel = typeof(LayoutKernels).GetMethod(
            nameof(LayoutKernels.ViewKernel),
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper(backendType);
        var module = helper.CompileToModule(kernel, new CompilationProperties());
        // The view parameter is a field of the structure of the kernel parameters
        ViewType? view = null;
        foreach (var parameter in module.EntryPoint.Parameters)
        {
            if (parameter.Type is not StructureType structure)
                continue;
            foreach (var field in structure.Fields)
                view ??= field as ViewType;
        }
        Assert.NotNull(view);

        var backend = CompilationHelper.CreateBackend(backendType);
        Assert.Equal(
            (16, 8),
            backend.LanguageConfiguration.GetKernelParameterLayout(view));
        Assert.Equal((16, 8), (view.Size, view.Alignment));
    }
}
