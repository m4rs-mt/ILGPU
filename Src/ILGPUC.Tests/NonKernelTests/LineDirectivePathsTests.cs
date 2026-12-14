// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LineDirectivePathsTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Roslyn.Analysis;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests the source paths that <c>#line</c> directives can name, which the
/// rewritten launch sites and the code of CPU kernels use alike.
/// </summary>
public sealed class LineDirectivePathsTests
{
    [Theory]
    [InlineData("/src/Kernel.cs")]
    [InlineData("C:\\src\\My Kernel.cs")]
    [InlineData("/src/it's.cs")]
    public void OrdinaryPaths_CanBeNamed(string path) =>
        Assert.True(LineDirectivePaths.CanName(path));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/src/a\"b.cs")]
    [InlineData("/src/a\rb.cs")]
    [InlineData("/src/a\nb.cs")]
    [InlineData("/src/a\u0085b.cs")]
    [InlineData("/src/a\u2028b.cs")]
    [InlineData("/src/a\u2029b.cs")]
    public void PathsWithLineBreaksOrQuotes_CannotBeNamed(string? path) =>
        Assert.False(LineDirectivePaths.CanName(path));
}
