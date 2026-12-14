// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AlgorithmCallSamples.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ILGPUC.Tests.Framework;

/// <summary>
/// Closed, hand-written calls of the <c>[CompiledAtCallSite]</c> methods of one
/// algorithm family. Every family adds an implementation, which
/// <see cref="AlgorithmCallSamples"/> discovers by reflection.
/// </summary>
public interface IAlgorithmCallSamples
{
    /// <summary>
    /// Extra declarations (user structs, IRadixSortOperation implementations, static
    /// operation methods) placed next to the program class.
    /// </summary>
    string Declarations { get; }

    /// <summary>
    /// Samples; each body is a statement list that may use the predefined locals of
    /// the harness (see <see cref="AlgorithmCallSample"/>).
    /// </summary>
    IEnumerable<AlgorithmCallSample> Samples { get; }
}

/// <summary>
/// One sample call of an algorithm.
/// </summary>
/// <param name="Name">Unique sample name for test output.</param>
/// <param name="Body">
/// Statements; predefined locals: stream (AcceleratorStream), builder
/// (AllocationBuilder), intView, floatView, longView, uintView, byteView, structView
/// (ArrayView of the harness struct UserStruct), intGeneralView, floatGeneralView
/// (ArrayView1D&lt;_, Stride1D.General&gt;).
/// </param>
public sealed record AlgorithmCallSample(string Name, string Body);

/// <summary>
/// Builds one non-generic consumer program from the samples of all algorithm
/// families. Samples use only operations that the collectives of the algorithms
/// accept.
/// </summary>
public static class AlgorithmCallSamples
{
    /// <summary>
    /// The using directives of the program.
    /// </summary>
    public const string Usings = """
        using System;
        using ILGPU;
        using ILGPU.Runtime;
        using ILGPU.Initialization;
        using ILGPU.Random;
        using ILGPU.ScanReduce;
        using ILGPU.RadixSort;
        using ILGPU.Permutation;
        """;

    /// <summary>
    /// Returns the sample families of this test assembly, by name.
    /// </summary>
    public static IReadOnlyList<IAlgorithmCallSamples> Families { get; } =
    [
        .. typeof(AlgorithmCallSamples).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } &&
                typeof(IAlgorithmCallSamples).IsAssignableFrom(t))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .Select(t => (IAlgorithmCallSamples)Activator.CreateInstance(t)!),
    ];

    /// <summary>
    /// Returns the source of a program with the samples of the given families, in
    /// a method of an internal class with the predefined locals as parameters.
    /// </summary>
    /// <param name="families">The sample families.</param>
    /// <param name="prefix">Extra source text placed before the using directives.</param>
    /// <returns>The program source.</returns>
    public static string BuildProgram(
        IEnumerable<IAlgorithmCallSamples> families,
        string prefix = "")
    {
        var text = new StringBuilder();
        text.AppendLine(prefix);
        text.AppendLine(Usings);
        text.AppendLine();
        text.AppendLine("public struct UserStruct { public int A; public float B; }");
        var list = families.ToList();
        foreach (var family in list)
            text.AppendLine(family.Declarations);
        text.AppendLine("""
            internal static class AlgorithmCallSampleProgram
            {
                internal static void Run(
                    AcceleratorStream stream,
                    AllocationBuilder builder,
                    ArrayView<int> intView,
                    ArrayView<float> floatView,
                    ArrayView<long> longView,
                    ArrayView<uint> uintView,
                    ArrayView<byte> byteView,
                    ArrayView<UserStruct> structView,
                    ArrayView1D<int, Stride1D.General> intGeneralView,
                    ArrayView1D<float, Stride1D.General> floatGeneralView)
                {
            """);
        foreach (var sample in list.SelectMany(f => f.Samples))
        {
            text.Append("        // ").AppendLine(sample.Name);
            text.AppendLine("        {");
            foreach (var line in sample.Body.Split('\n'))
                text.Append("            ").AppendLine(line.TrimEnd());
            text.AppendLine("        }");
        }
        text.AppendLine("    }");
        text.AppendLine("}");
        return text.ToString();
    }
}
