// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ClassTypeDiagnosticTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.Roslyn.Generation;
using ILGPUC.Tests.Framework;
using Microsoft.CodeAnalysis.Text;
using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;
using RoslynLocation = Microsoft.CodeAnalysis.Location;

namespace ILGPUC.Tests.NonKernelTests;

static class ClassTypeKernels
{
    public class Box
    {
        public int Value;
    }

    public static void NewObjectKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = new Box().Value; // NewObject

    // Variables of unsupported types are reported at the start of the method,
    // which is its first statement
    public static void ClassLocalKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        Box? box = null; // ClassLocal
        data[index] = box is null ? 1 : 0;
    }

    private static int IsNull<T>(T value) => value is null ? 1 : 0; // Boxing

    public static void BoxingKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = IsNull("text");

    // A box that control flow merges with null has no storage to keep across
    // the iterations of a loop
    public static void MergedBoxInLoopKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        object? kept = null;
        for (int i = 0; i < 3; ++i)
            kept = data[index] != 0 ? i : null; // MergedBoxInLoop
        data[index] = kept is null ? 0 : 1;
    }

    // A single-store local that copies a box of a local that changes in the loop
    // would see the box slot overwritten by the next store to that local
    public static void AliasedBoxInLoopKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        object? x = null;
        int sum = 0;
        for (int i = 0; i < 3; ++i)
        {
            object? y = x; // AliasedBoxInLoop
            x = i + data[index];
            if (y is not null)
                sum += (int)y;
        }
        data[index] = sum;
    }

    // A box that control flow merges with null is rejected in a loop, also when
    // it is only used in the iteration that stores it
    public static void BodyScopedMergedBoxKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int sum = 0;
        for (int i = 0; i < 3; ++i)
        {
            object? value = data[index] != 0 ? i : null; // BodyScopedMergedBox
            if (value is not null)
                sum += (int)value;
        }
        data[index] = sum;
    }

    // An array is no box: object locals only hold boxes and null
    public static void ArrayInObjectLocalKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        object? value = new int[2]; // ArrayInObjectLocal
        data[index] = value is null ? 0 : 1;
    }

    private static int Make(int value)
    {
        var box = new Box { Value = value };
        return box.Value;
    }

    public static void RemovedCallKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int never = 0;
        data[index] = never != 0 ? Make(data[index]) : 1;
    }
}

/// <summary>
/// Kernel code that creates, boxes or declares objects of class types that
/// kernels do not support is rejected with ILGPU1200 at its location, naming
/// the method, instead of an internal compiler error. Helper methods that fail
/// this way are still only reported if a call to them survives optimization.
/// </summary>
public sealed class ClassTypeDiagnosticTests
{
    private static readonly RoslynLocation LaunchSite = RoslynLocation.Create(
        "/src/Launch.cs",
        default,
        new LinePositionSpan(new LinePosition(4, 8), new LinePosition(4, 20)));

    private static MethodInfo GetKernel(string kernelName) =>
        typeof(ClassTypeKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;

    /// <summary>
    /// Compiles the given kernel, which must be rejected with ILGPU1200 at the
    /// line of this file marked with the given comment, with a message that
    /// contains the given text.
    /// </summary>
    private static void AssertRejected(
        string kernelName,
        string marker,
        string message,
        BackendType backend = BackendType.CPU,
        [CallerFilePath] string sourcePath = "")
    {
        using var helper = new CompilationHelper(backend);
        var exception = Assert.Throws<KernelCompilationException>(
            () => helper.GenerateBackendCode(GetKernel(kernelName), backend));
        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Contains(message, exception.Message, StringComparison.Ordinal);

        var location = Assert.IsAssignableFrom<FileLocation>(exception.Location);
        Assert.Equal(
            Path.GetFileName(sourcePath),
            Path.GetFileName(location.FileName));
        var lines = File.ReadAllLines(sourcePath);
        int line = Array.FindIndex(
            lines,
            l => l.EndsWith("// " + marker, StringComparison.Ordinal)) + 1;
        Assert.True(line > 0, $"Marker '{marker}' not found");
        Assert.Equal(line, location.StartLine);

        // ilgpuc builds report it at that location as well
        Assert.True(KernelCompilationErrors.TryCreateDiagnostic(
            exception,
            LaunchSite,
            out var diagnostic));
        var text = diagnostic!.ToString();
        Assert.Contains(
            $"{Path.GetFileName(sourcePath)}({line},",
            text,
            StringComparison.Ordinal);
        Assert.Contains("error ILGPU1200: ", text, StringComparison.Ordinal);
    }

    [Fact]
    public void NewObject_Reports1200() =>
        AssertRejected(
            nameof(ClassTypeKernels.NewObjectKernel),
            "NewObject",
            "Method 'NewObjectKernel' uses an unsupported construct: Class type " +
            "'ILGPUC.Tests.NonKernelTests.ClassTypeKernels+Box' is not supported");

    [Fact]
    public void ClassLocal_Reports1200() =>
        AssertRejected(
            nameof(ClassTypeKernels.ClassLocalKernel),
            "ClassLocal",
            "Method 'ClassLocalKernel' uses an unsupported construct: Class type " +
            "'ILGPUC.Tests.NonKernelTests.ClassTypeKernels+Box' is not supported");

    /// <summary>
    /// A helper that boxes a string is reported in the helper, where the boxing
    /// happens.
    /// </summary>
    [Fact]
    public void BoxingInHelper_Reports1200() =>
        AssertRejected(
            nameof(ClassTypeKernels.BoxingKernel),
            "Boxing",
            "Method 'IsNull' uses an unsupported construct: Boxing a value of type " +
            "'String' is not supported in kernels.");

    /// <summary>
    /// A merged box reference that is stored in a local variable inside a loop is
    /// reported, since the box could not be kept across the iterations.
    /// </summary>
    [Fact]
    public void MergedBoxInLoop_Reports1200() =>
        AssertRejected(
            nameof(ClassTypeKernels.MergedBoxInLoopKernel),
            "MergedBoxInLoop",
            "Method 'MergedBoxInLoopKernel' uses an unsupported construct: A boxed " +
            "value that is stored in a local variable inside a loop");

    /// <summary>
    /// A box that a single-store local copies from a local that changes in a loop
    /// is reported, since the next store to that local would overwrite it.
    /// </summary>
    [Fact]
    public void AliasedBoxInLoop_Reports1200() =>
        AssertRejected(
            nameof(ClassTypeKernels.AliasedBoxInLoopKernel),
            "AliasedBoxInLoop",
            "Method 'AliasedBoxInLoopKernel' uses an unsupported construct: A boxed " +
            "value that is stored in a local variable inside a loop");

    public static TheoryData<BackendType> Backends()
    {
        var data = new TheoryData<BackendType>();
        foreach (var backend in Enum.GetValues<BackendType>())
            data.Add(backend);
        return data;
    }

    /// <summary>
    /// A merged box reference that is stored in a local variable inside a loop is
    /// reported on every backend, also if the iteration that stores it is the only
    /// one that reads it.
    /// </summary>
    [Theory]
    [MemberData(nameof(Backends))]
    public void BodyScopedMergedBoxInLoop_Reports1200(BackendType backend) =>
        AssertRejected(
            nameof(ClassTypeKernels.BodyScopedMergedBoxKernel),
            "BodyScopedMergedBox",
            "Method 'BodyScopedMergedBoxKernel' uses an unsupported construct: A " +
            "boxed value that is stored in a local variable inside a loop",
            backend);

    /// <summary>
    /// An array stored in an object local is reported on every backend, as it is
    /// no box.
    /// </summary>
    [Theory]
    [MemberData(nameof(Backends))]
    public void ArrayInObjectLocal_Reports1200(BackendType backend) =>
        AssertRejected(
            nameof(ClassTypeKernels.ArrayInObjectLocalKernel),
            "ArrayInObjectLocal",
            "Method 'ArrayInObjectLocalKernel' uses an unsupported construct: ",
            backend);

    /// <summary>
    /// A helper that creates an object is not reported if optimization removes
    /// every call to it.
    /// </summary>
    [Fact]
    public void RemovedCallToFailedHelper_Compiles()
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        var result = helper.GenerateBackendCode(
            GetKernel(nameof(ClassTypeKernels.RemovedCallKernel)),
            BackendType.CPU);
        Assert.False(string.IsNullOrEmpty(result.SourceCode));
    }
}
