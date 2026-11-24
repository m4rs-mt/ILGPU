// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OpenCLSubGroupSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.OpenCL;
using ILGPUC.Backends;
using ILGPUC.Backends.OpenCL;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using Microsoft.CodeAnalysis;
using System;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks of the sub-group handling of the OpenCL targets in the generated OpenCL C
/// source and compiled kernel classes. The Intel and AMD targets fold the warp
/// dimension to 16 and 64 at compile time, the generic target leaves the sub-group
/// size to the driver.
/// </summary>
public sealed class OpenCLSubGroupSourceTests(ITestOutputHelper output)
{
    #region Kernels

    // Kernels defined here (not in Kernels/) to avoid auto-discovery by
    // KernelRegistry
    private static class Kernels
    {
        public static void ShuffleKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Warp.ShuffleDown(index.X, 1) + Warp.ShuffleUp(index.X, 2);
        }

        public static void ReduceKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Warp.Reduce(data[index], (a, b) => a + b);
        }

        public static void RotateKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Warp.Shuffle(index.X, (Warp.LaneIndex + 1) % Warp.Dimension);
        }

        public static void WarpBarrierKernel(Index1D index, int value)
        {
            if (index.X < value)
                Warp.Barrier();
        }

        public static void AddKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = data[index] + 1;
        }
    }

    /// <summary>
    /// The OpenCL targets: the Intel target (16 lanes), the AMD target (64 lanes)
    /// and the generic target (the driver picks).
    /// </summary>
    public enum Target
    {
        Intel,
        Amd,
        Generic,
    }

    private static Backend CreateBackend(Target target) => target switch
    {
        Target.Intel => new OpenCLIntelBackend(2, 0),
        Target.Amd => new OpenCLAmdBackend(2, 0),
        _ => new OpenCLBackend(2, 0),
    };

    /// <summary>
    /// Generates the OpenCL C source and the compiled kernel class of the given
    /// kernel for the given target.
    /// </summary>
    private (string Source, string Wrapper) Generate(string kernelName, Target target)
    {
        var kernel = typeof(Kernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        var properties = new CompilationProperties();
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var module = helper.CompileToModule(kernel, properties, BackendType.OpenCL);
        var optimized = properties.OptimizationLevel.CreateTransformer().Apply(
            properties,
            helper.TypeManager,
            module);

        var backend = CreateBackend(target);
        var compiled = backend.GenerateCode(properties, helper.TypeManager, optimized);
        using var generator = new CompiledKernelGenerator(
            backend.CreateCompiledKernelEmitter(),
            backend.CreateLauncherEmitter(),
            optimized,
            compiled,
            Guid.NewGuid());
        var wrapper = generator.Generate().SourceCode;
        output.WriteLine($"// {target} {kernelName}");
        output.WriteLine(compiled.SourceCode);
        return (compiled.SourceCode, wrapper);
    }

    #endregion

    private const string RequiredSubGroupSizeAttribute =
        "__attribute__((intel_reqd_sub_group_size(16)))";

    /// <summary>
    /// The Intel compilers pick the sub-group size of each kernel (8, 16 or 32
    /// lanes) unless the kernel requires one, but the Intel target compiles the
    /// kernels for sub-groups of 16 lanes: kernels using sub-groups require them.
    /// The attribute is only defined with cl_intel_required_subgroup_size.
    /// </summary>
    [Theory]
    [InlineData(nameof(Kernels.ShuffleKernel))]
    [InlineData(nameof(Kernels.ReduceKernel))]
    [InlineData(nameof(Kernels.RotateKernel))]
    public void IntelSubGroupKernels_RequireTheirSubGroupSize(string kernelName)
    {
        var (source, _) = Generate(kernelName, Target.Intel);
        Assert.Matches(@"\b(intel_)?sub_group_\w+\s*\(", source);
        var newLine = Regex.Escape(Environment.NewLine);
        Assert.Matches(
            $"(?m)^#ifdef cl_intel_required_subgroup_size{newLine}" +
            Regex.Escape(RequiredSubGroupSizeAttribute) + newLine +
            $"#endif{newLine}__kernel void \\w+\\(",
            source);
        Assert.Single(Regex.Matches(source, Regex.Escape(RequiredSubGroupSizeAttribute)));
    }

    /// <summary>
    /// The Intel target folds the warp dimension to 16, which the generic target
    /// leaves to the sub-group size of the device.
    /// </summary>
    [Fact]
    public void IntelTarget_FoldsTheWarpDimension()
    {
        var (intel, _) = Generate(nameof(Kernels.RotateKernel), Target.Intel);
        var (generic, _) = Generate(nameof(Kernels.RotateKernel), Target.Generic);
        Assert.DoesNotContain("get_sub_group_size()", intel, StringComparison.Ordinal);
        Assert.Contains("get_sub_group_size()", generic, StringComparison.Ordinal);
    }

    /// <summary>
    /// Kernels without sub-group functions do not depend on the sub-group size and
    /// keep the choice of the compiler, and the AMD and generic targets do not use
    /// the Intel attribute.
    /// </summary>
    [Theory]
    [InlineData(nameof(Kernels.AddKernel), Target.Intel)]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Amd)]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Generic)]
    public void OtherKernels_DoNotRequireASubGroupSize(string kernelName, Target target)
    {
        var (source, _) = Generate(kernelName, target);
        Assert.DoesNotContain("intel_reqd_sub_group_size", source);
        Assert.DoesNotContain("cl_intel_required_subgroup_size", source);
    }

    /// <summary>
    /// The compiled kernel classes of kernels using sub-groups tell the accelerator
    /// the sub-group size the kernel was compiled for (Intel and AMD targets) or the
    /// smallest one it supports (generic target), which it checks when it loads them.
    /// </summary>
    [Theory]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Intel,
        "public override int RequiredSubGroupSize => 16;")]
    [InlineData(nameof(Kernels.ReduceKernel), Target.Intel,
        "public override int RequiredSubGroupSize => 16;")]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Amd,
        "public override int RequiredSubGroupSize => 64;")]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Generic,
        "public override int MinSubGroupSize => 8;")]
    public void SubGroupKernelClasses_DeclareTheirSubGroupSize(
        string kernelName,
        Target target,
        string declaration)
    {
        var (_, wrapper) = Generate(kernelName, target);
        Assert.Contains("SubGroups = true", wrapper, StringComparison.Ordinal);
        Assert.Contains(declaration, wrapper, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(wrapper, @"\bint (Required|Min)SubGroupSize\b"));
    }

    /// <summary>
    /// The compiled kernel classes build against the runtime, and the accelerator
    /// check of their sub-group size accepts the size they were compiled for and
    /// rejects the sizes a device may run them in otherwise.
    /// </summary>
    [Theory]
    [InlineData(Target.Intel, 16, 8)]
    [InlineData(Target.Intel, 16, 32)]
    [InlineData(Target.Amd, 64, 32)]
    [InlineData(Target.Generic, 8, 4)]
    [InlineData(Target.Generic, 32, 4)]
    public void SubGroupKernelClasses_CheckTheSubGroupSize(
        Target target,
        int supported,
        int rejected)
    {
        // A kernel without views: the classes of view arguments are emitted
        // separately from the compiled kernel class
        var (_, wrapper) = Generate(nameof(Kernels.WarpBarrierKernel), target);
        var compilation = RoslynCompiler.CreateCompilation(
            [wrapper],
            $"SubGroupKernel{target}",
            OutputKind.DynamicallyLinkedLibrary);
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(
            result.Success,
            string.Join(Environment.NewLine, result.Diagnostics));

        var assembly = Assembly.Load(stream.ToArray());
        var kernelType = Assert.Single(
            assembly.GetTypes(),
            type => typeof(CLCompiledKernel).IsAssignableFrom(type));
        var kernel = (CLCompiledKernel)Activator.CreateInstance(kernelType)!;
        Assert.True(kernel.DependsOnSubGroupSize);
        kernel.VerifySubGroupSize(supported);
        Assert.Throws<CLException>(() => kernel.VerifySubGroupSize(rejected));
    }

    /// <summary>
    /// Kernels without sub-group functions load with every sub-group size.
    /// </summary>
    [Theory]
    [InlineData(Target.Intel)]
    [InlineData(Target.Amd)]
    [InlineData(Target.Generic)]
    public void OtherKernelClasses_DoNotDeclareASubGroupSize(Target target)
    {
        var (_, wrapper) = Generate(nameof(Kernels.AddKernel), target);
        Assert.DoesNotContain("SubGroups = true", wrapper, StringComparison.Ordinal);
        Assert.DoesNotContain("SubGroupSize", wrapper, StringComparison.Ordinal);
    }
}
