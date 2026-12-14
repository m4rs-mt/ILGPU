// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AlgorithmCompileTestBase.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// The base of the compile-only tests of the ILGPU algorithms: a program with calls of
/// an algorithm is built through the build path of ilgpuc builds (instantiation,
/// analysis and kernel compilation) for one backend, without running it, natively when
/// the compiler of the backend is available. The algorithm kernels must compile without
/// warnings on every backend. Each derived class has one method per backend with the
/// <c>Backend</c> trait of that backend.
/// </summary>
public abstract class AlgorithmCompileTestBase
{
    /// <summary>
    /// Builds the given test programs for the given backend and asserts that every
    /// call compiled and that the kernel compilation reported no warnings.
    /// </summary>
    /// <param name="backend">The backend.</param>
    /// <param name="programs">The paths of the test programs.</param>
    protected static async Task AssertCompilesWithoutWarningsAsync(
        BackendType backend,
        params string[] programs)
    {
        // Source generation needs no native compiler; native compilation runs when
        // the compiler of the backend is available
        var sources = programs.Select(File.ReadAllText).ToArray();
        var (build, diagnostics) = await AlgorithmTestSupport.BuildAlgorithmProgramAsync(
            backend,
            sources);
        Assert.NotEmpty(build.Instantiation.Calls);
        Assert.Empty(diagnostics.Select(d => d.ToString()));
    }
}
