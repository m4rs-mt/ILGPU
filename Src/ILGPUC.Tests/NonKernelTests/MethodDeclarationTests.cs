// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MethodDeclarationTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.CodeGeneration;
using ILGPUC.IR;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.ModuleValues.Construction;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests the flags of method declarations.
/// </summary>
public sealed class MethodDeclarationTests
{
    [External("external_helper")]
    private static int ExternalHelper(int value) => value + 1;

    private static TypeValue CreateIntType()
    {
        var module = new ModuleBuilder(
            new CompilationProperties(),
            new Generation(),
            Location.Unknown,
            new TypeInformationManager());
        return module.GetPrimitiveType(BasicValueType.Int32);
    }

    /// <summary>
    /// Removing flags clears exactly these flags.
    /// </summary>
    [Fact]
    public void RemoveFlags_ClearsTheGivenFlags()
    {
        var declaration = new MethodDeclaration(
            MethodHandle.Create("Flags"),
            CreateIntType(),
            MethodFlags.Inline | MethodFlags.NoInline);

        var removed = declaration.RemoveFlags(MethodFlags.Inline);

        Assert.Equal(MethodFlags.NoInline, removed.Flags);
        Assert.Equal(declaration.Handle, removed.Handle);
        Assert.Equal(declaration.ReturnType, removed.ReturnType);
    }

    /// <summary>
    /// A declaration whose flags come from its source method does not get the
    /// flag back when it is removed: the flags that remain are exactly the ones
    /// left, not the ones resolved from the source method again.
    /// </summary>
    [Fact]
    public void RemoveFlags_DoesNotResolveTheFlagsOfTheSource()
    {
        var source = typeof(MethodDeclarationTests).GetMethod(
            nameof(ExternalHelper),
            BindingFlags.NonPublic | BindingFlags.Static)!;
        var declaration = new MethodDeclaration(
            MethodHandle.Create("Source"),
            CreateIntType(),
            source);
        Assert.Equal(MethodFlags.External, declaration.Flags);

        var removed = declaration.RemoveFlags(MethodFlags.External);

        Assert.Equal(MethodFlags.None, removed.Flags);
        Assert.Same(source, removed.Source);
    }
}
