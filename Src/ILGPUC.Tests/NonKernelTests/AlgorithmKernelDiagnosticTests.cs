// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AlgorithmKernelDiagnosticTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR;
using ILGPUC.Roslyn.Analysis;
using ILGPUC.Roslyn.Generation;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using System;
using System.Collections.Generic;
using System.Reflection;
using Xunit;
using RoslynLocation = Microsoft.CodeAnalysis.Location;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// The mapping of errors and warnings of the kernels of an ILGPU algorithm call to the
/// user's code, with synthetic inputs: an unsupported operation that is the target of
/// one of the kernel's delegates is ILGPU1223 at the user's argument, every other error
/// is ILGPU1018 at the call, warnings are reported at the call, and kernels of user
/// launches are reported as before.
/// </summary>
public sealed class AlgorithmKernelDiagnosticTests
{
    private static readonly MethodInfo Operation =
        typeof(AlgorithmKernelDiagnosticTests).GetMethod(
            nameof(Subtract),
            BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly MethodInfo OtherOperation =
        typeof(AlgorithmKernelDiagnosticTests).GetMethod(
            nameof(Add),
            BindingFlags.NonPublic | BindingFlags.Static)!;

    private static int Subtract(int a, int b) => a - b;

    private static int Add(int a, int b) => a + b;

    private static readonly Microsoft.CodeAnalysis.SyntaxTree UserTree =
        CSharpSyntaxTree.ParseText(
            "class P\n{\n    void M() { stream.Reduce(view, 0, (a, b) => a - b); }\n}\n",
            path: "Program.cs");

    /// <summary>
    /// The location of the call, the user's lambda and the generated launch site.
    /// </summary>
    private static readonly RoslynLocation Call =
        RoslynLocation.Create(UserTree, new TextSpan(25, 40));
    private static readonly RoslynLocation Lambda =
        RoslynLocation.Create(UserTree, new TextSpan(51, 13));
    private static readonly RoslynLocation LaunchSite =
        RoslynLocation.Create(
            CSharpSyntaxTree.ParseText(
                "class G { }",
                path: "ILGPUAlgorithm_p_Call0.g.cs"),
            new TextSpan(0, 5));

    /// <summary>
    /// Creates the context of a kernel that binds the operation under the key
    /// "op#0".
    /// </summary>
    private static AlgorithmKernelContext CreateContext() =>
        new(
            "ILGPU.ScanReduce.Reduction.Reduce<int>",
            "ILGPU.ScanReduce.Reduction.Reduce<int>' (call at Program.cs(3,16))",
            Call,
            key => key == "op#0" ? Operation : null,
            ["op#0"],
            new Dictionary<string, IReadOnlyList<AlgorithmArgument>>
            {
                ["op#0"] = [new AlgorithmArgument(Lambda, "apply")],
            });

    private static KernelCompilationException CreateUnsupportedOperation(
        MethodBase? operation) =>
        new(
            KernelDiagnostic.UnsupportedConstructId,
            "The operation of Group.Reduce is not supported.",
            new FileLocation("ReductionKernels.cs", 9, 40, 30, 30))
        {
            UnsupportedOperation = new("Group.Reduce", operation),
        };

    [Fact]
    public void UnsupportedOperation_IsReportedAtTheUserArgument()
    {
        Assert.True(KernelCompilationErrors.TryCreateDiagnostic(
            CreateUnsupportedOperation(Operation),
            LaunchSite,
            out var diagnostic,
            CreateContext()));
        Assert.Equal(KernelDiagnostic.UnsupportedAlgorithmOperationId, diagnostic!.Id);
        Assert.Same(Lambda, diagnostic.Location);
        Assert.Equal(
            "The operation that ILGPU algorithm " +
            "'ILGPU.ScanReduce.Reduction.Reduce<int>' " +
            "takes as 'apply' is not supported. The algorithm combines values with " +
            "Group.Reduce, whose operation must return one operation of its two " +
            "operands: one of +, *, &, | and ^, or Math.Min or Math.Max, as in " +
            "(a, b) => a + b. Custom operations, including operations on structures, " +
            "are not supported.",
            diagnostic.Message);
    }

    public static TheoryData<string, Func<Exception>> OtherErrors => new()
    {
        { "other operation", () => CreateUnsupportedOperation(OtherOperation) },
        { "unknown operation", () => CreateUnsupportedOperation(null) },
        {
            "unsupported type",
            () => new KernelCompilationException(
                KernelDiagnostic.UnsupportedConstructId,
                "Group.Reduce does not support values of type 'int*'.",
                new FileLocation("ReductionKernels.cs", 9, 40, 30, 30))
        },
        {
            "no location",
            () => new KernelCompilationException(
                KernelDiagnostic.UnsupportedConstructId,
                "Something is not supported.",
                Location.Unknown)
        },
    };

    [Theory]
    [MemberData(nameof(OtherErrors))]
    public void OtherErrors_AreReportedAtTheCall(string name, Func<Exception> create)
    {
        var exception = create();
        Assert.True(KernelCompilationErrors.TryCreateDiagnostic(
            exception,
            LaunchSite,
            out var diagnostic,
            CreateContext()), name);
        Assert.Equal(BuildDiagnosticCodes.AlgorithmNotCompilable, diagnostic!.Id);
        Assert.Same(Call, diagnostic.Location);
        Assert.StartsWith(
            "ILGPU algorithm 'ILGPU.ScanReduce.Reduction.Reduce<int>' (call at " +
            "Program.cs(3,16)) cannot be compiled for this call: ILGPU1200: " +
            exception.Message,
            diagnostic.Message,
            StringComparison.Ordinal);
        if (exception is KernelCompilationException { Location: FileLocation })
        {
            Assert.EndsWith(
                "(at ReductionKernels.cs(30,9))",
                diagnostic.Message,
                StringComparison.Ordinal);
        }
        else
        {
            Assert.EndsWith(
                "(at ILGPUAlgorithm_p_Call0.g.cs(1,1))",
                diagnostic.Message,
                StringComparison.Ordinal);
        }
    }

    [Fact]
    public void UserKernels_AreReportedAsBefore()
    {
        var exception = CreateUnsupportedOperation(Operation);
        Assert.True(KernelCompilationErrors.TryCreateDiagnostic(
            exception,
            LaunchSite,
            out var diagnostic));
        Assert.Equal(KernelDiagnostic.UnsupportedConstructId, diagnostic!.Id);
        Assert.Equal(exception.Message, diagnostic.Message);
        var span = diagnostic.Location.GetMappedLineSpan();
        Assert.Equal("ReductionKernels.cs", span.Path);
        Assert.Equal(29, span.StartLinePosition.Line);
    }

    [Fact]
    public void Warnings_AreReportedAtTheCall()
    {
        var warning = new KernelCompilationWarning(
            KernelDiagnostic.OverflowCheckId,
            "Method 'Add' uses checked arithmetic.",
            new FileLocation("ReductionKernels.cs", 5, 10, 12, 12));
        var mapped = KernelCompilationErrors.CreateWarning(
            warning,
            LaunchSite,
            CreateContext());
        Assert.False(mapped.IsError);
        Assert.Equal(KernelDiagnostic.OverflowCheckId, mapped.Code);
        Assert.Same(Call, mapped.Location);
        Assert.Equal(
            "In ILGPU algorithm 'ILGPU.ScanReduce.Reduction.Reduce<int>' (call at " +
            "Program.cs(3,16)): ILGPU1220: Method 'Add' uses checked arithmetic. " +
            "(at ReductionKernels.cs(12,5))",
            mapped.Message);

        var user = KernelCompilationErrors.CreateWarning(warning, LaunchSite);
        Assert.Equal(warning.Message, user.Message);
        Assert.Equal("ReductionKernels.cs", user.Location!.GetMappedLineSpan().Path);
    }
}
