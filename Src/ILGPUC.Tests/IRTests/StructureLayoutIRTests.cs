// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StructureLayoutIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Resources;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Frontend;
using ILGPUC.IR;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.ModuleValues.Construction;
using ILGPUC.IR.Transformations;
using ILGPUC.Roslyn.Generation;
using ILGPUC.Tests.Framework;
using ILGPUC.Util;
using Microsoft.CodeAnalysis.Text;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Xunit;
using RoslynLocation = Microsoft.CodeAnalysis.Location;

namespace ILGPUC.Tests.IRTests;

// The fields of these structures are only accessed in kernels or by their
// offsets, so the C# compiler cannot see their assignments.
#pragma warning disable CS0649
[StructLayout(LayoutKind.Sequential, Pack = 1)]
struct LayoutPack1
{
    public sbyte A;
    public int B;
    public long C;
}

[StructLayout(LayoutKind.Sequential, Pack = 2)]
struct LayoutPack2
{
    public byte A;
    public int B;
    public long C;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
struct LayoutPack4
{
    public short A;
    public long B;
    public byte C;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
struct LayoutPack8Wide
{
    public byte A;
    public Int128 B;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
struct LayoutPack8WideUnsigned
{
    public byte A;
    public UInt128 B;
}

struct LayoutWithWide
{
    public byte Tag;
    public Int128 Signed;
    public short S;
    public UInt128 Unsigned;
    public int T;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
struct LayoutPackedTail
{
    public int A;
    public byte B;
}

[StructLayout(LayoutKind.Sequential, Size = 10)]
struct LayoutOddSize
{
    public int A;
    public short B;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
struct LayoutPackedInts
{
    public int A;
    public int B;
}

struct LayoutWithPackedInts
{
    public byte Tag;
    public LayoutPackedInts Inner;
}

[StructLayout(LayoutKind.Sequential, Size = 24)]
struct LayoutSized
{
    public int A;
    public short B;
}

struct LayoutWithSized
{
    public byte Tag;
    public LayoutSized Inner;
    public short S;
}

[StructLayout(LayoutKind.Explicit)]
struct LayoutExplicit
{
    [FieldOffset(0)] public int A;
    [FieldOffset(4)] public int B;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
struct LayoutPack4Tuple
{
    public int A;
    public (int, (int, int)) T;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
struct LayoutPack1Tuple
{
    public int A;
    public (int, (int, int)) T;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
struct LayoutPack8Tuple
{
    public int A;
    public (int, (int, int)) T;
    public int B;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
struct LayoutPack4ShortTuple
{
    public byte A;
    public (short, short) T;
    public short B;
}
#pragma warning restore CS0649

/// <summary>
/// Kernels for <see cref="StructureLayoutIRTests"/>. Declared outside the
/// <c>ILGPUC.Tests.Kernels</c> namespace so that <see cref="KernelRegistry"/> does
/// not add them to the shared backend corpus.
/// </summary>
static class StructureLayoutKernels
{
    public static void SizedParameterKernel(
        Index1D i,
        ArrayView1D<long, Stride1D.Dense> d,
        LayoutWithSized value) =>
        d[i] = value.Tag + value.Inner.A + value.Inner.B + value.S;

    public static void WideParameterKernel(
        Index1D i,
        ArrayView1D<LayoutWithWide, Stride1D.Dense> d,
        LayoutWithWide value) =>
        d[i] = value;

    public static void Pack1Kernel(
        Index1D i,
        ArrayView1D<LayoutPack1, Stride1D.Dense> d) =>
        d[i].B += 1; // Pack1Kernel

    public static void Pack2Kernel(
        Index1D i,
        ArrayView1D<LayoutPack2, Stride1D.Dense> d) =>
        d[i].B += 1; // Pack2Kernel

    public static void Pack4Kernel(
        Index1D i,
        ArrayView1D<LayoutPack4, Stride1D.Dense> d) =>
        d[i].B += 1; // Pack4Kernel

    public static void Pack8WideKernel(
        Index1D i,
        ArrayView1D<LayoutPack8Wide, Stride1D.Dense> d) =>
        d[i].A += 1; // Pack8WideKernel

    public static void Pack8WideUnsignedKernel(
        Index1D i,
        ArrayView1D<LayoutPack8WideUnsigned, Stride1D.Dense> d) =>
        d[i].A += 1; // Pack8WideUnsignedKernel

    public static void PackedTailKernel(
        Index1D i,
        ArrayView1D<LayoutPackedTail, Stride1D.Dense> d) =>
        d[i].A += 1; // PackedTailKernel

    public static void OddSizeKernel(
        Index1D i,
        ArrayView1D<LayoutOddSize, Stride1D.Dense> d) =>
        d[i].A += 1; // OddSizeKernel

    public static void NestedPackKernel(
        Index1D i,
        ArrayView1D<LayoutWithPackedInts, Stride1D.Dense> d) =>
        d[i].Inner.B += 1; // NestedPackKernel

    public static void ByValueKernel(
        Index1D i,
        ArrayView1D<int, Stride1D.Dense> d,
        LayoutPack2 value) =>
        d[i] = value.B; // ByValueKernel

    public static void ExplicitKernel(
        Index1D i,
        ArrayView1D<LayoutExplicit, Stride1D.Dense> d) =>
        d[i].B += 1; // ExplicitKernel

    public static void Pack4TupleKernel(
        Index1D i,
        ArrayView1D<LayoutPack4Tuple, Stride1D.Dense> d) =>
        d[i].A += 1; // Pack4TupleKernel

    public static void Pack1TupleKernel(
        Index1D i,
        ArrayView1D<LayoutPack1Tuple, Stride1D.Dense> d) =>
        d[i].A += 1; // Pack1TupleKernel

    public static void AlignTo16Kernel(
        Index1D i,
        ArrayView1D<int, Stride1D.Dense> target,
        ArrayView1D<int, Stride1D.Dense> source)
    {
        var (_, main) = target.AlignTo16();
        main[i] = source[i];
    }

    public static void AlignToKernel(
        Index1D i,
        ArrayView<int> target,
        ArrayView<int> source)
    {
        var (prefix, main) = target.AlignTo(32);
        main[i] = source[i] + (int)prefix.Length;
    }

    public static void PackedTupleParameterKernel(
        Index1D i,
        ArrayView1D<long, Stride1D.Dense> d,
        LayoutPack8Tuple wide,
        LayoutPack4ShortTuple narrow) =>
        d[i] = wide.T.Item2.Item1 + wide.B + narrow.T.Item2 + narrow.B;
}

/// <summary>
/// Verifies that structure types keep the layout they have on the host, and that
/// structure types whose packing or explicit size moves fields away from their
/// natural alignments, or gives them a size that is not a multiple of their
/// alignment, are rejected with ILGPU1200 at the location of the kernel on every
/// backend instead of being laid out differently than on the host.
/// </summary>
public sealed class StructureLayoutIRTests
{
    private static readonly RoslynLocation LaunchSite = RoslynLocation.Create(
        "/src/Launch.cs",
        default,
        new LinePositionSpan(new LinePosition(4, 8), new LinePosition(4, 20)));

    /// <summary>
    /// Compiles the given kernel, which must be rejected with ILGPU1200 at the
    /// line of this file marked with the name of the kernel, and returns the
    /// message of the diagnostic.
    /// </summary>
    private static string Compile(
        string kernelName,
        BackendType backend,
        [CallerFilePath] string sourcePath = "")
    {
        var kernel = typeof(StructureLayoutKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper(backend);
        var exception = Assert.ThrowsAny<Exception>(
            () => helper.GenerateBackendCode(kernel, backend));
        Assert.True(KernelCompilationErrors.TryCreateDiagnostic(
            exception,
            LaunchSite,
            out var diagnostic));
        Assert.Equal("ILGPU1200", diagnostic!.Id);

        var span = diagnostic.Location.GetLineSpan();
        Assert.Equal(Path.GetFileName(sourcePath), Path.GetFileName(span.Path));
        var lines = File.ReadAllLines(sourcePath);
        int line = Array.FindIndex(
            lines,
            l => l.EndsWith("// " + kernelName, StringComparison.Ordinal)) + 1;
        Assert.True(line > 0, $"Marker '{kernelName}' not found");
        Assert.Equal(line, span.StartLinePosition.Line + 1);
        return diagnostic.Message;
    }

    /// <summary>
    /// A parameter of a structure that contains an explicitly sized structure
    /// keeps the offsets of its fields through optimization: the fields behind
    /// the nested structure stay behind its explicit size.
    /// </summary>
    [Theory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public void SizedNestedStructureParameter_KeepsLayout(OptimizationLevel level)
    {
        var kernel = typeof(StructureLayoutKernels).GetMethod(
            nameof(StructureLayoutKernels.SizedParameterKernel))!;
        var properties = new CompilationProperties { OptimizationLevel = level };
        using var helper = new CompilationHelper();
        var module = level.CreateTransformer().Apply(
            properties,
            helper.TypeManager,
            helper.CompileToModule(kernel, properties));

        Parameter? value = null;
        foreach (var parameter in module.EntryPoint.Parameters)
        {
            if (parameter.Name == "value")
                value = parameter;
        }
        var type = Assert.IsType<StructureType>(value?.Type);
        Assert.Equal(Unsafe.SizeOf<LayoutWithSized>(), type.Size);
        Assert.Equal(
            (int)Marshal.OffsetOf<LayoutWithSized>(nameof(LayoutWithSized.S)),
            type.GetOffset(new(type.NumFields - 1)));
    }

    /// <summary>
    /// A parameter of a structure that contains Int128 and UInt128 fields keeps
    /// the 16-byte alignment and the offsets of its fields through
    /// optimization, which rewrites and slices its type: the wide values and the
    /// fields behind them stay where the host puts them.
    /// </summary>
    [Theory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public void WideValueParameter_KeepsLayout(OptimizationLevel level)
    {
        var kernel = typeof(StructureLayoutKernels).GetMethod(
            nameof(StructureLayoutKernels.WideParameterKernel))!;
        var properties = new CompilationProperties { OptimizationLevel = level };
        using var helper = new CompilationHelper();
        var module = level.CreateTransformer().Apply(
            properties,
            helper.TypeManager,
            helper.CompileToModule(kernel, properties));

        Parameter? value = null;
        foreach (var parameter in module.EntryPoint.Parameters)
        {
            if (parameter.Name == "value")
                value = parameter;
        }
        var type = Assert.IsType<StructureType>(value?.Type);
        Assert.Equal(Unsafe.SizeOf<LayoutWithWide>(), type.Size);
        Assert.Equal(16, type.Alignment);
        Assert.Equal(
            (int)Marshal.OffsetOf<LayoutWithWide>(nameof(LayoutWithWide.T)),
            type.GetOffset(new(type.NumFields - 1)));
        Assert.Equal(
            (int)Marshal.OffsetOf<LayoutWithWide>(nameof(LayoutWithWide.Signed)),
            type.GetOffset(new(1)));
    }

    /// <summary>
    /// Parameters of packed structures holding tuples keep the layout of the host
    /// if the packing does not lower the alignments of their tuples, such as a
    /// packing of 8 for the tuple (int, (int, int)), which the runtime aligns to
    /// 8 bytes, and a packing of 4 for the tuple (short, short).
    /// </summary>
    [Theory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public void PackedTupleStructureParameter_KeepsLayout(OptimizationLevel level)
    {
        var kernel = typeof(StructureLayoutKernels).GetMethod(
            nameof(StructureLayoutKernels.PackedTupleParameterKernel))!;
        var properties = new CompilationProperties { OptimizationLevel = level };
        using var helper = new CompilationHelper();
        var module = level.CreateTransformer().Apply(
            properties,
            helper.TypeManager,
            helper.CompileToModule(kernel, properties));

        var types = new Dictionary<string, StructureType>();
        foreach (var parameter in module.EntryPoint.Parameters)
        {
            if (parameter.Type is StructureType structureType)
                types[parameter.Name ?? string.Empty] = structureType;
        }

        // The flattened fields of the tuple are T.Item1, T.Item2.Item1 and
        // T.Item2.Item2, followed by B
        var wide = new LayoutPack8Tuple();
        var wideType = types["wide"];
        Assert.Equal(Unsafe.SizeOf<LayoutPack8Tuple>(), wideType.Size);
        Assert.Equal(
            ByteOffset(ref wide, ref wide.T.Item2.Item1),
            wideType.GetOffset(new(wideType.RemapFieldIndex(2))));
        Assert.Equal(
            ByteOffset(ref wide, ref wide.B),
            wideType.GetOffset(new(wideType.RemapFieldIndex(4))));

        var narrow = new LayoutPack4ShortTuple();
        var narrowType = types["narrow"];
        Assert.Equal(Unsafe.SizeOf<LayoutPack4ShortTuple>(), narrowType.Size);
        Assert.Equal(
            ByteOffset(ref narrow, ref narrow.T.Item1),
            narrowType.GetOffset(new(narrowType.RemapFieldIndex(1))));
        Assert.Equal(
            ByteOffset(ref narrow, ref narrow.B),
            narrowType.GetOffset(new(narrowType.RemapFieldIndex(3))));
    }

    /// <summary>
    /// AlignTo16 and AlignTo return tuples of views, which hold references on
    /// the host: kernels lay them out like their fields instead of at the offsets
    /// of the host, which failed to compile the helpers that return them. Only
    /// the frontend and the optimizations are checked here; the execution tests
    /// of AlignTo run aligned views on the backends.
    /// </summary>
    [Theory]
    [InlineData(nameof(StructureLayoutKernels.AlignTo16Kernel), OptimizationLevel.O0)]
    [InlineData(nameof(StructureLayoutKernels.AlignTo16Kernel), OptimizationLevel.O1)]
    [InlineData(nameof(StructureLayoutKernels.AlignTo16Kernel), OptimizationLevel.O2)]
    [InlineData(nameof(StructureLayoutKernels.AlignToKernel), OptimizationLevel.O0)]
    [InlineData(nameof(StructureLayoutKernels.AlignToKernel), OptimizationLevel.O1)]
    [InlineData(nameof(StructureLayoutKernels.AlignToKernel), OptimizationLevel.O2)]
    public void ViewTuples_AreCompiled(string kernelName, OptimizationLevel level)
    {
        var kernel = typeof(StructureLayoutKernels).GetMethod(kernelName)!;
        var properties = new CompilationProperties { OptimizationLevel = level };
        using var helper = new CompilationHelper();
        var module = helper.CompileToModule(
            kernel,
            properties,
            null,
            null,
            out var failedMethods);
        Assert.Empty(failedMethods);
        FailedMethodVerifier.Verify(
            level.CreateTransformer().Apply(properties, helper.TypeManager, module),
            failedMethods);
    }

    /// <summary>
    /// Returns the offset of the given field of the given value in bytes.
    /// </summary>
    private static int ByteOffset<T, TField>(ref T value, ref TField field) =>
        (int)Unsafe.ByteOffset(
            ref Unsafe.As<T, byte>(ref value),
            ref Unsafe.As<TField, byte>(ref field));

    /// <summary>
    /// Packing that moves fields, packing that shortens the size, explicit sizes
    /// that are no multiple of the alignment and packed structures nested at
    /// offsets their natural alignment would not give them are rejected, also
    /// for by-value parameters, and packing that moves tuples away from the
    /// alignments the runtime gives them, such as a packing of 4 or 1 for the
    /// tuple (int, (int, int)), which the runtime aligns to 8 bytes.
    /// </summary>
    [Theory]
    [InlineData(nameof(StructureLayoutKernels.Pack1Kernel), typeof(LayoutPack1))]
    [InlineData(nameof(StructureLayoutKernels.Pack2Kernel), typeof(LayoutPack2))]
    [InlineData(nameof(StructureLayoutKernels.Pack4Kernel), typeof(LayoutPack4))]
    [InlineData(
        nameof(StructureLayoutKernels.Pack8WideKernel),
        typeof(LayoutPack8Wide))]
    [InlineData(
        nameof(StructureLayoutKernels.Pack8WideUnsignedKernel),
        typeof(LayoutPack8WideUnsigned))]
    [InlineData(
        nameof(StructureLayoutKernels.PackedTailKernel),
        typeof(LayoutPackedTail))]
    [InlineData(nameof(StructureLayoutKernels.OddSizeKernel), typeof(LayoutOddSize))]
    [InlineData(
        nameof(StructureLayoutKernels.NestedPackKernel),
        typeof(LayoutWithPackedInts))]
    [InlineData(nameof(StructureLayoutKernels.ByValueKernel), typeof(LayoutPack2))]
    [InlineData(
        nameof(StructureLayoutKernels.Pack4TupleKernel),
        typeof(LayoutPack4Tuple))]
    [InlineData(
        nameof(StructureLayoutKernels.Pack1TupleKernel),
        typeof(LayoutPack1Tuple))]
    public void NonNaturalLayout_IsRejected(string kernelName, Type type)
    {
        foreach (var backend in new[]
        {
            BackendType.CPU,
            BackendType.Cuda,
            BackendType.Metal,
            BackendType.OpenCL,
            BackendType.ROCm,
        })
        {
            var message = Compile(kernelName, backend);
            Assert.Contains($"'{type.FullName}'", message);
            Assert.Contains("Pack and Size", message);
        }
    }

    /// <summary>
    /// Explicit layouts are rejected.
    /// </summary>
    [Fact]
    public void ExplicitLayout_IsRejected()
    {
        var message = Compile(
            nameof(StructureLayoutKernels.ExplicitKernel),
            BackendType.CPU);
        Assert.Contains(
            $"'{typeof(LayoutExplicit).FullName}' has an unsupported structure layout",
            message);
    }

    /// <summary>
    /// Creates a module builder for structure types.
    /// </summary>
    private static ModuleBuilder CreateModuleBuilder() =>
        new(
            new CompilationProperties(),
            new Generation(),
            Location.Unknown,
            new TypeInformationManager());

    /// <summary>
    /// Value tuples holding fields whose kernel types are aligned differently than
    /// their runtime types, below as Vector128 or the same as Int128, are laid
    /// out at the size and alignment of the runtime, as are value tuples holding
    /// Nullable&lt;T&gt; values, whose layout the runtime does not measure for
    /// type arguments constrained to unmanaged types.
    /// </summary>
    [Theory]
    [InlineData(typeof((byte, Int128)))]
    [InlineData(typeof((byte, (Int128, byte))))]
    [InlineData(typeof((byte, Vector128<float>)))]
    [InlineData(typeof((byte, (byte, byte, byte))))]
    [InlineData(typeof((bool, char, byte)))]
    [InlineData(typeof((byte, Guid, Half)))]
    [InlineData(typeof((byte, byte, byte, byte, byte, byte, byte, byte, long)))]
    [InlineData(typeof((byte, int?)))]
    [InlineData(typeof((int?, long)))]
    [InlineData(typeof((short, long?, byte)))]
    [InlineData(typeof((byte, (int, long)?)))]
    [InlineData(typeof((byte, byte, byte, byte, byte, byte, byte, Int128?)))]
    public void TupleTypes_HaveRuntimeLayout(Type type)
    {
        var irType = CreateModuleBuilder().CreateType(type);
        Assert.Equal(type.SizeOf(), irType.Size);
        Assert.Equal(ValueTuples.GetAlignment(type), irType.Alignment);
    }

    /// <summary>
    /// Fields that the alignments of their kernel types would place behind the
    /// offsets at which the runtime places them, and structures that these
    /// alignments would extend beyond the size of the runtime, are detected
    /// instead of being laid out at other offsets than the runtime uses.
    /// </summary>
    [Fact]
    public void FieldsBehindRuntimeOffsets_AreDetected()
    {
        var module = CreateModuleBuilder();
        var int8 = module.GetPrimitiveType(BasicValueType.Int8);
        var int32 = module.GetPrimitiveType(BasicValueType.Int32);
        var int64 = module.GetPrimitiveType(BasicValueType.Int64);
        var nested = module.CreateStructureType(2);
        nested.Add(int32);
        nested.Add(int64);
        var nestedType = nested.Seal();

        var builder = module.CreateStructureType(4);
        builder.Add(int8);
        Assert.False(builder.TryAdd(int32, 2));
        Assert.True(builder.TryAdd(int32, 4));
        Assert.False(builder.TryAdd(nestedType, 12));
        Assert.True(builder.TryAdd(nestedType, 16));
        Assert.False(builder.TryPad(36, 4));

        var padded = module.CreateStructureType(2);
        padded.Add(int8);
        padded.Add(int32);
        Assert.False(padded.TryPad(6, 1));
        Assert.True(padded.TryPad(16, 8));
        Assert.Equal(16, padded.Size);
    }

    /// <summary>
    /// The messages that reject the fields and structures above, which no
    /// supported type raises, format the type, the field and the offset, or the
    /// type and the size, that ModuleBuilder passes to them.
    /// </summary>
    [Fact]
    public void RuntimeLayoutRejections_FormatTheirArguments()
    {
        var type = typeof((byte, long));
        string fieldMessage = string.Format(
            ErrorMessages.NotSupportedRuntimeFieldOffset,
            type,
            "Item2",
            8);
        Assert.Contains($"'{type}'", fieldMessage);
        Assert.Contains("field 'Item2' behind the offset 8 ", fieldMessage);
        string sizeMessage = string.Format(
            ErrorMessages.NotSupportedRuntimeStructureSize,
            type,
            16);
        Assert.Contains($"'{type}'", sizeMessage);
        Assert.Contains("runtime size of 16 bytes", sizeMessage);
    }
}
