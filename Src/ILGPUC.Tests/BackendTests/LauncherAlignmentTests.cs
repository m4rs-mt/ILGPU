// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LauncherAlignmentTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Hardware-free launch-contract tests: on every GPU backend, the parameter list of
/// the generated kernel signature must align slot for slot with the arguments the
/// generated launcher supplies, for implicitly grouped launches (index computed from
/// thread built-ins, launch extents as hidden trailing parameters) and explicitly
/// grouped launches with and without a <c>KernelIndex</c>. Alignment means the
/// names, the slots and the sizes of the types of the arguments: CUDA and ROCm
/// compare the sizes of all leaf fields of every argument of the flat argument
/// structure, OpenCL and Metal check the expression of every slot against the
/// parameter in that slot (buffers to pointers, each buffer followed by its
/// offset, lengths and extents to <c>long</c>, scalars to the parameter of the same
/// name and, on Metal, sizes). Structures of the user program are checked by kind
/// only, as the launcher does not declare their layout.
/// </summary>
/// <remarks>
/// The CPU backend is not covered: its launcher calls the generated entry point
/// directly, so the C# compiler already rejects any mismatch.
/// </remarks>
public sealed class LauncherAlignmentTests(ITestOutputHelper output)
{
    /// <summary>
    /// The expression of the launcher that passes a division magic of a 2D or 3D
    /// launch to the kernel.
    /// </summary>
    private const string MagicExpressionPattern =
        @"^AcceleratorStream\.GetLaunchDivisorMagic\(_dim[XYZ]\)$";

    /// <summary>
    /// Kernels launched with an explicit <c>KernelConfig</c>. Declared outside the
    /// <c>ILGPUC.Tests.Kernels</c> namespace so that <see cref="KernelRegistry"/>
    /// does not discover them as implicitly grouped kernels.
    /// </summary>
    private static class GroupedLaunchKernels
    {
        /// <summary>
        /// Parameter 0 is a user parameter (a view); the thread index is derived
        /// from the grid and group intrinsics.
        /// </summary>
        public static void GroupedStoreKernel(
            ArrayView1D<int, Stride1D.Dense> data,
            int value)
        {
            long idx = Grid.GlobalThreadIndex;
            if (idx < data.Length)
                data[idx] = value;
        }

        /// <summary>
        /// Parameter 0 is a <c>KernelIndex</c> that the kernel computes from the
        /// grid and group intrinsics.
        /// </summary>
        public static void GroupedKernelIndexKernel(
            KernelIndex index,
            ArrayView1D<int, Stride1D.Dense> data,
            int value)
        {
            data[index.GridIndex * ILGPU.Group.Dimension + index.GroupIndex] = value;
        }
    }

    /// <summary>
    /// A structure with padding between and after its fields.
    /// </summary>
    public struct MixedArgument
    {
        public byte Tag;
        public long Value;
        public Half Weight;
    }

    /// <summary>
    /// Kernels whose parameters of different sizes and alignments are laid out by
    /// <c>CompiledKernelGenerator.ComputeKernelArgsSize</c> and by the generated
    /// <c>KernelArgs</c> structure.
    /// </summary>
    private static class ArgsSizeKernels
    {
        /// <summary>
        /// Scalars, views, a structure and a Half, launched with a trailing extent.
        /// </summary>
        public static void ImplicitMixedKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data,
            byte small,
            Half half,
            long wide,
            MixedArgument mixed,
            ArrayView1D<Half, Stride1D.Dense> halves,
            short last)
        {
            data[index] = small + (int)wide + mixed.Tag + last + (int)half
                + (int)halves[index];
        }

        /// <summary>
        /// The same parameters of an explicitly grouped launch. The launch appends
        /// the hidden long values of its chunks, so the structure of the launcher
        /// ends in an 8-byte field, whereas the parameters of the kernel itself end
        /// in a short field that is narrower than the alignment of the structure.
        /// </summary>
        public static void GroupedMixedKernel(
            ArrayView1D<int, Stride1D.Dense> data,
            byte small,
            Half half,
            long wide,
            MixedArgument mixed,
            ArrayView1D<Half, Stride1D.Dense> halves,
            short last)
        {
            long idx = Grid.GlobalThreadIndex;
            data[idx] = small + (int)wide + mixed.Tag + last + (int)half
                + (int)halves[idx];
        }
    }

    /// <summary>
    /// Kernels launched over long extents. Declared outside the
    /// <c>ILGPUC.Tests.Kernels</c> namespace so that <see cref="KernelRegistry"/>
    /// does not discover them.
    /// </summary>
    private static class LongLaunchKernels
    {
        public static void Long1DKernel(
            LongIndex1D index,
            ArrayView1D<long, Stride1D.Dense> data)
        {
            data[index] = index;
        }

        public static void Long2DKernel(
            LongIndex2D index,
            ArrayView1D<long, Stride1D.Dense> data,
            long width)
        {
            data[index.Y * width + index.X] = index.Y;
        }

        public static void Long3DKernel(
            LongIndex3D index,
            ArrayView1D<long, Stride1D.Dense> data,
            long width,
            long height)
        {
            data[(index.Z * height + index.Y) * width + index.X] = index.Z;
        }
    }

    /// <summary>
    /// The long kernels by their number of index dimensions.
    /// </summary>
    private static readonly string[] LongKernelNames =
    [
        nameof(LongLaunchKernels.Long1DKernel),
        nameof(LongLaunchKernels.Long2DKernel),
        nameof(LongLaunchKernels.Long3DKernel),
    ];

    /// <summary>
    /// The loop of the generated launchers over the chunks of a launch.
    /// </summary>
    private const string ChunkLoop = "for (long _ilgpuc_base = 0;";

    /// <summary>
    /// Implicitly grouped kernels covering the marshaling matrix: 1D to 3D indices,
    /// a view with trailing scalars, a sub-view, a structure parameter and views of
    /// pointers.
    /// </summary>
    private static readonly Dictionary<string, (Type Class, int Dimensions)>
        ImplicitKernelTable = new()
        {
            [nameof(KernelEntryPointKernels.Index1DKernel)] =
                (typeof(KernelEntryPointKernels), 1),
            [nameof(KernelEntryPointKernels.Index2DKernel)] =
                (typeof(KernelEntryPointKernels), 2),
            [nameof(KernelEntryPointKernels.Index3DKernel)] =
                (typeof(KernelEntryPointKernels), 3),
            [nameof(ArrayViewKernels.SubViewKernel)] =
                (typeof(ArrayViewKernels), 1),
            [nameof(StructureKernels.StructFieldAccessKernel)] =
                (typeof(StructureKernels), 1),
            [nameof(AddressSpaceKernels.PointerViewKernel)] =
                (typeof(AddressSpaceKernels), 1),
        };

    /// <summary>
    /// The GPU backends.
    /// </summary>
    private static readonly BackendType[] GpuBackends =
    [
        BackendType.Cuda,
        BackendType.ROCm,
        BackendType.OpenCL,
        BackendType.Metal,
    ];

    /// <summary>
    /// All GPU backends combined with all implicitly grouped kernels.
    /// </summary>
    public static TheoryData<BackendType, string> ImplicitKernels()
    {
        var data = new TheoryData<BackendType, string>();
        foreach (var backend in GpuBackends)
        {
            foreach (var kernel in ImplicitKernelTable.Keys)
                data.Add(backend, kernel);
        }
        return data;
    }

    /// <summary>
    /// All GPU backends combined with the dimensions of the long kernels.
    /// </summary>
    public static TheoryData<BackendType, int> LongKernels()
    {
        var data = new TheoryData<BackendType, int>();
        foreach (var backend in GpuBackends)
        {
            for (int dimensions = 1; dimensions <= 3; ++dimensions)
                data.Add(backend, dimensions);
        }
        return data;
    }

    /// <summary>
    /// All GPU backends.
    /// </summary>
    public static TheoryData<BackendType> Backends()
    {
        var data = new TheoryData<BackendType>();
        foreach (var backend in GpuBackends)
            data.Add(backend);
        return data;
    }

    /// <summary>
    /// Implicitly grouped launches compute the index inside the kernel and pass the
    /// launch extents and the division magics of 2D and 3D launches as hidden
    /// trailing parameters, which Metal packs into one buffer. 1D launches run in
    /// chunks and pass the offsets of each chunk and the grid dimension after the
    /// extents; int 2D and 3D launches run once as a 1D grid over all their threads,
    /// which Metal dispatches exactly.
    /// </summary>
    [Theory]
    [MemberData(nameof(ImplicitKernels))]
    public void ImplicitLaunch_SignatureMatchesLauncher(
        BackendType backend,
        string kernelName)
    {
        var (kernelClass, dimensions) = ImplicitKernelTable[kernelName];
        var (signature, wrapper) = GenerateAndAlign(
            backend,
            GetKernel(kernelClass, kernelName),
            EntryPointLaunch.Implicit(dimensions));

        AssertNoIndexParameter(signature);
        bool chunked = dimensions == 1;
        AssertHiddenParameters(
            backend, signature, dimensions, linear: chunked, chunked: chunked);
        Assert.Equal(
            dimensions == 1,
            wrapper.Contains(ChunkLoop, StringComparison.Ordinal));
    }

    /// <summary>
    /// Long launches run as 1D launches in chunks: the kernel rebuilds the long 2D
    /// and 3D index from the offset of the chunk and the extents, which the
    /// launcher passes as hidden trailing parameters.
    /// </summary>
    [Theory]
    [MemberData(nameof(LongKernels))]
    public void LongLaunch_SignatureMatchesLauncher(BackendType backend, int dimensions)
    {
        var (signature, wrapper) = GenerateAndAlign(
            backend,
            GetKernel(typeof(LongLaunchKernels), LongKernelNames[dimensions - 1]),
            EntryPointLaunch.Implicit(dimensions, isLong: true));

        AssertNoIndexParameter(signature);
        AssertHiddenParameters(
            backend, signature, dimensions, linear: true, chunked: true);
        Assert.Contains(ChunkLoop, wrapper, StringComparison.Ordinal);
    }

    /// <summary>
    /// Explicitly grouped kernels without an index parameter: parameter 0 is a user
    /// parameter that must survive in the signature, and no extents are passed. The
    /// launch runs in chunks, whose group offset and grid dimension give the kernel
    /// its grid index and dimension.
    /// </summary>
    [Theory]
    [MemberData(nameof(Backends))]
    public void GroupedLaunch_KeepsUserParameterZero(BackendType backend)
    {
        var (signature, wrapper) = GenerateAndAlign(
            backend,
            GetKernel(
                typeof(GroupedLaunchKernels),
                nameof(GroupedLaunchKernels.GroupedStoreKernel)),
            EntryPointLaunch.Grouped(hasKernelIndex: false));

        AssertGroupedUserParameters(backend, signature, viewIndex: 0);
        AssertHiddenParameters(
            backend, signature, dimensions: 0, linear: false, chunked: true);
        Assert.Contains(ChunkLoop, wrapper, StringComparison.Ordinal);
    }

    /// <summary>
    /// Explicitly grouped kernels taking a <c>KernelIndex</c>: the index is computed
    /// from thread built-ins and the offset of the chunk of groups, and the
    /// remaining user parameters align with the launcher.
    /// </summary>
    [Theory]
    [MemberData(nameof(Backends))]
    public void GroupedKernelIndexLaunch_SignatureMatchesLauncher(BackendType backend)
    {
        var (signature, wrapper) = GenerateAndAlign(
            backend,
            GetKernel(
                typeof(GroupedLaunchKernels),
                nameof(GroupedLaunchKernels.GroupedKernelIndexKernel)),
            EntryPointLaunch.Grouped(hasKernelIndex: true));

        AssertNoIndexParameter(signature);
        AssertGroupedUserParameters(backend, signature, viewIndex: 1);
        AssertHiddenParameters(
            backend, signature, dimensions: 0, linear: false, chunked: true);
        Assert.Contains(ChunkLoop, wrapper, StringComparison.Ordinal);
    }

    /// <summary>
    /// The <c>KernelArgsSize</c> constant of the launcher is the size of the
    /// generated <c>KernelArgs</c> structure without the padding after its last
    /// field, measured on the structure itself instead of replayed by hand: it is
    /// the end of the last field, computed from the field offsets, and not the
    /// size of the structure, which is rounded up to its alignment. The hidden
    /// long values that the launches append end the structures of the launchers
    /// in an 8-byte field, so that the end of the last field equals the size of
    /// the structure. The test therefore measures the structure of the parameters
    /// of the kernel alone as well, which ends in a field narrower than its
    /// alignment, where the end of the last field and the size differ, and
    /// compares the declared size with the layout that continues after it.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda, nameof(ArgsSizeKernels.ImplicitMixedKernel), true)]
    [InlineData(BackendType.Cuda, nameof(ArgsSizeKernels.GroupedMixedKernel), false)]
    [InlineData(BackendType.ROCm, nameof(ArgsSizeKernels.ImplicitMixedKernel), true)]
    [InlineData(BackendType.ROCm, nameof(ArgsSizeKernels.GroupedMixedKernel), false)]
    public void KernelArgsSize_MatchesTheKernelArgsStructure(
        BackendType backend,
        string kernelName,
        bool implicitLaunch)
    {
        using var helper = new CompilationHelper();
        var (_, wrapper) = helper.GenerateLauncher(
            GetKernel(typeof(ArgsSizeKernels), kernelName),
            backend,
            implicitLaunch
                ? new EntryPointLaunch(1, IsGrouped: false)
                : EntryPointLaunch.Grouped(hasKernelIndex: false));

        var match = Regex.Match(wrapper, @"KernelArgsSize = (\d+);");
        Assert.True(match.Success, "KernelArgsSize not found in the launcher.");
        int declaredSize = int.Parse(match.Groups[1].Value);

        // Every field has an alignment of at most 8 and the views and the long
        // make the structure 8-aligned: its size is the declared size rounded up,
        // and the declared size is exactly the end of the last field
        var (structureSize, structureEnd) = MeasureKernelArgs(wrapper);
        Assert.Equal((declaredSize + 7) & ~7, structureSize);
        Assert.Equal(structureEnd, declaredSize);

        // Without the hidden long values the structure ends in the narrow last
        // parameter of the kernel: it has trailing padding that the declared
        // size must not contain, but the padding before the hidden values it does
        var hidden = Regex.Matches(wrapper, @"public long _ilgpuc_\w+;").Count;
        var (parameterSize, parameterEnd) = MeasureKernelArgs(
            Regex.Replace(wrapper, @"\s*public long _ilgpuc_\w+;", string.Empty));
        Assert.True(hidden > 0, "The launcher passes no hidden launch values.");
        Assert.NotEqual(parameterSize, parameterEnd);
        Assert.Equal(parameterSize, (parameterEnd + 7) & ~7);
        Assert.Equal(parameterSize + 8 * hidden, declaredSize);
    }

    /// <summary>
    /// Launches with 32-bit launch indices pass no hidden values, so that the
    /// structure of the launcher ends in the short last parameter of the kernel:
    /// the declared <c>KernelArgsSize</c> is the end of that field, which is
    /// smaller than the size of the structure that is rounded up to its alignment.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    public void KernelArgsSize_WithoutHiddenValues_ExcludesTheTrailingPadding(
        BackendType backend)
    {
        using var helper = new CompilationHelper();
        var (_, wrapper) = helper.GenerateLauncher(
            GetKernel(
                typeof(ArgsSizeKernels),
                nameof(ArgsSizeKernels.GroupedMixedKernel)),
            backend,
            EntryPointLaunch.Grouped(hasKernelIndex: false),
            new CompilationProperties(LaunchIndexBits: 32));

        Assert.DoesNotContain("public long _ilgpuc_", wrapper);
        var match = Regex.Match(wrapper, @"KernelArgsSize = (\d+);");
        Assert.True(match.Success, "KernelArgsSize not found in the launcher.");
        int declaredSize = int.Parse(match.Groups[1].Value);

        var (structureSize, structureEnd) = MeasureKernelArgs(wrapper);
        Assert.Equal(structureEnd, declaredSize);
        Assert.NotEqual(declaredSize, structureSize);
        Assert.Equal((declaredSize + 7) & ~7, structureSize);
    }

    private static int SizeOf(Type type) =>
        (int)typeof(Unsafe)
            .GetMethod(nameof(Unsafe.SizeOf))!
            .MakeGenericMethod(type)
            .Invoke(null, null)!;

    /// <summary>
    /// Compiles the marshaling structures of the launcher wrapper and returns the
    /// size of its <c>KernelArgs</c> structure and the end of its last field, from
    /// the field offsets. The plain structure parameter of the test kernels is
    /// declared by the tests, not by the wrapper.
    /// </summary>
    private static (int Size, int End) MeasureKernelArgs(string wrapper)
    {
        var structures = Regex.Matches(
            wrapper,
            @"\[StructLayout\(LayoutKind\.Sequential\)\]\s+" +
            @"private unsafe struct \w+\s+\{[^}]*\}");
        var source = """
            using System;
            using System.Runtime.InteropServices;
            using ILGPU;
            using ILGPU.Runtime;

            public static unsafe class Probe
            {
            """ + string.Join('\n', structures.Select(m => m.Value)) + "\n}";
        source = Regex.Replace(
            source,
            @"\bStruct_\d+\b",
            typeof(MixedArgument).FullName!.Replace('+', '.'));

        var compilation = RoslynCompiler.CreateCompilation(
            [source],
            "KernelArgsSizeProbe",
            Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary,
            [Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(
                typeof(LauncherAlignmentTests).Assembly.Location)]);
        using var stream = new System.IO.MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(
            result.Success,
            string.Join('\n', result.Diagnostics.Select(d => d.ToString())));
        stream.Position = 0;

        var context = new AssemblyLoadContext("KernelArgsSizeProbe", true);
        try
        {
            var kernelArgs = context.LoadFromStream(stream)
                .GetType("Probe")!
                .GetNestedType("KernelArgs", BindingFlags.NonPublic)!;
            return (
                SizeOf(kernelArgs),
                kernelArgs
                    .GetFields(BindingFlags.Public | BindingFlags.Instance)
                    .Max(field => (int)Marshal.OffsetOf(kernelArgs, field.Name)
                        + SizeOf(field.FieldType)));
        }
        finally
        {
            context.Unload();
        }
    }

    /// <summary>
    /// Launches with 32-bit launch indices pass no offsets or grid dimension and
    /// run once: only implicitly grouped launches pass their extents, except for
    /// the 1D launches of Metal, which dispatches their exact threads.
    /// </summary>
    [Theory]
    [MemberData(nameof(Backends))]
    public void ThirtyTwoBitLaunch_SignatureMatchesLauncher(BackendType backend)
    {
        var properties = new CompilationProperties(LaunchIndexBits: 32);
        foreach (var (kernel, launch, dimensions) in new[]
        {
            (
                GetKernel(
                    typeof(KernelEntryPointKernels),
                    nameof(KernelEntryPointKernels.Index1DKernel)),
                EntryPointLaunch.Implicit(1),
                backend == BackendType.Metal ? 0 : 1),
            (
                GetKernel(
                    typeof(LongLaunchKernels),
                    nameof(LongLaunchKernels.Long2DKernel)),
                EntryPointLaunch.Implicit(2, isLong: true),
                2),
            (
                GetKernel(
                    typeof(GroupedLaunchKernels),
                    nameof(GroupedLaunchKernels.GroupedStoreKernel)),
                EntryPointLaunch.Grouped(hasKernelIndex: false),
                0),
            (
                GetKernel(
                    typeof(GroupedLaunchKernels),
                    nameof(GroupedLaunchKernels.GroupedKernelIndexKernel)),
                EntryPointLaunch.Grouped(hasKernelIndex: true),
                0),
        })
        {
            var (signature, wrapper) = GenerateAndAlign(
                backend,
                kernel,
                launch,
                properties);
            AssertHiddenParameters(
                backend,
                signature,
                dimensions,
                linear: false,
                chunked: false);
            Assert.DoesNotContain(ChunkLoop, wrapper, StringComparison.Ordinal);
            Assert.Contains("VerifyThreadsPerLaunch(", wrapper, StringComparison.Ordinal);
        }
    }

    #region Alignment

    /// <summary>
    /// Generates the kernel and its launcher, asserts that both agree on all
    /// argument slots and returns the parameter declarations of the signature that
    /// receive launch arguments, and the launcher.
    /// </summary>
    private (List<string> Signature, string Wrapper) GenerateAndAlign(
        BackendType backend,
        MethodInfo kernel,
        EntryPointLaunch launch,
        CompilationProperties? properties = null)
    {
        using var helper = new CompilationHelper();
        var (compiled, wrapper) = helper.GenerateLauncher(
            kernel,
            backend,
            launch,
            properties);
        var source = compiled.SourceCode;
        var entryPoint = compiled.EntryPointName;

        output.WriteLine($"// Entry point: {entryPoint}");
        output.WriteLine("// ----- Kernel source -----");
        output.WriteLine(source);
        output.WriteLine("// ----- Launcher wrapper -----");
        output.WriteLine(wrapper);

        var signature = backend switch
        {
            BackendType.Cuda or BackendType.ROCm => AssertFlatStructAlignment(
                ExtractSignature(source, "__global__", entryPoint),
                source,
                wrapper),
            BackendType.OpenCL => AssertPerArgumentAlignment(
                ExtractSignature(source, "__kernel", entryPoint),
                wrapper,
                @"CLAPI\.CurrentAPI\.SetKernelArgument\(" +
                @"\s*clKernel\.KernelPtr,\s*(?<slot>\d+),\s*(?<expr>[^;]+?)\)\);",
                AssertOpenCLArgument),
            BackendType.Metal => AssertPerArgumentAlignment(
                // Only [[buffer(n)]] parameters are launch arguments; the
                // thread-position built-ins follow them.
                [.. ExtractSignature(source, "kernel", entryPoint)
                    .Where(p => p.Contains("[[buffer(", StringComparison.Ordinal))],
                wrapper,
                @"MetalAPI\.Set(?:Bytes|Buffer)\(encoder,\s*" +
                @"(?<expr>[^;]*?),\s*(?<size>sizeof\([^)]*\)|_mtlOff_\d+|\d+),\s*" +
                @"(?<slot>\d+)\);",
                AssertMetalArgument),
            _ => throw new ArgumentOutOfRangeException(nameof(backend)),
        };
        Assert.NotEmpty(signature);
        return (signature, wrapper);
    }

    /// <summary>
    /// CUDA and ROCm marshal all arguments into one flat <c>KernelArgs</c> struct
    /// that the driver reads positionally, so the signature must declare exactly its
    /// fields in the same order, by name and by the sizes of all their leaf fields.
    /// </summary>
    private static List<string> AssertFlatStructAlignment(
        List<string> signature,
        string source,
        string wrapper)
    {
        var fields = ExtractKernelArgsFields(wrapper);
        Assert.Equal(fields.Count, signature.Count);

        // Both sides derive user parameter names from the IR parameter name: the
        // wrapper as "param_{name}", the kernel as "param_{index}_{name}". Hidden
        // launch parameters have the same name on both sides.
        for (int i = 0; i < fields.Count; ++i)
        {
            var (fieldType, field) = fields[i];
            var name = ExtractParamName(signature[i]);
            if (field.StartsWith("param_", StringComparison.Ordinal))
                Assert.EndsWith("_" + field["param_".Length..], name);
            else
                Assert.Equal(field, name);

            // The driver copies the argument bytes, so the leaf fields must have
            // the same sizes on both sides.
            var nativeType = ExtractParamType(signature[i]);
            var expected = FlattenCSharpSizes(fieldType, wrapper);
            if (expected is null)
            {
                // A structure of the user program: its layout is not part of the
                // launcher, so only the kind of the parameter can be checked.
                Assert.StartsWith("struct_", nativeType, StringComparison.Ordinal);
                continue;
            }
            var actual = FlattenNativeSizes(nativeType, source);
            Assert.True(
                expected.SequenceEqual(actual),
                $"Argument '{field}' marshals leaf field sizes " +
                $"[{string.Join(", ", expected)}] but the kernel parameter " +
                $"'{signature[i]}' declares [{string.Join(", ", actual)}].");
        }
        return signature;
    }

    /// <summary>
    /// OpenCL and Metal set arguments one at a time with explicit slot indices,
    /// which must be exactly 0..N-1 for the N launch parameters of the signature,
    /// and each argument expression must fit the parameter in its slot.
    /// </summary>
    private static List<string> AssertPerArgumentAlignment(
        List<string> signature,
        string wrapper,
        string setArgumentPattern,
        Action<List<string>, List<(int Slot, Match Match)>, int> assertArgument)
    {
        var arguments = Regex.Matches(wrapper, setArgumentPattern)
            .Select(m => (Slot: int.Parse(m.Groups["slot"].Value), Match: m))
            .OrderBy(a => a.Slot)
            .ToList();
        Assert.Equal(
            Enumerable.Range(0, signature.Count),
            arguments.Select(a => a.Slot));
        for (int i = 0; i < arguments.Count; ++i)
            assertArgument(signature, arguments, i);
        return signature;
    }

    /// <summary>
    /// Checks that an OpenCL argument expression fits its kernel parameter: the
    /// buffer of a view goes to a pointer, followed by the offset of that very
    /// buffer, lengths and extents go to <c>long</c>s and scalars go to the
    /// parameter of the same name.
    /// </summary>
    private static void AssertOpenCLArgument(
        List<string> signature,
        List<(int Slot, Match Match)> arguments,
        int slot)
    {
        var expression = arguments[slot].Match.Groups["expr"].Value.Trim();
        var type = ExtractParamType(signature[slot]);
        var name = ExtractParamName(signature[slot]);
        var context = $"slot {slot}: '{expression}' -> '{signature[slot]}'";

        string ExpressionAt(int index) =>
            arguments[index].Match.Groups["expr"].Value.Trim();

        var buffer = Regex.Match(expression, @"^_clMem_(\d+)$");
        var offset = Regex.Match(expression, @"^_clOffset_(\d+)$");
        if (buffer.Success)
        {
            Assert.True(type.Contains('*'), context);
            Assert.Equal(slot, int.Parse(buffer.Groups[1].Value));
            Assert.True(slot + 1 < arguments.Count, context);
            Assert.Equal($"_clOffset_{slot}", ExpressionAt(slot + 1));
        }
        else if (offset.Success)
        {
            Assert.Equal("long", type);
            // A pointer to a pointer-sized element is named "..._buffer"; the
            // offset is named after the pointer without that suffix.
            var pointerName = ExtractParamName(signature[slot - 1]);
            if (pointerName.EndsWith("_buffer", StringComparison.Ordinal))
                pointerName = pointerName[..^"_buffer".Length];
            Assert.Equal(pointerName + "_offset", name);
            Assert.Equal($"_clMem_{offset.Groups[1].Value}", ExpressionAt(slot - 1));
        }
        else if (Regex.IsMatch(expression, @"^(userExtent|\(long\)_dim[XYZ])$"))
        {
            Assert.Equal("long", type);
            Assert.StartsWith("_ilgpuc_extent", name, StringComparison.Ordinal);
            if (expression != "userExtent")
            {
                // Dimension k of the launch is passed as extent k
                Assert.Equal(
                    "XYZ"[int.Parse(name["_ilgpuc_extent".Length..])],
                    expression[^1]);
            }
        }
        else if (expression.EndsWith(".Length", StringComparison.Ordinal))
        {
            Assert.Equal("long", type);
        }
        else if (Regex.IsMatch(expression, @"^param_\w+$"))
        {
            Assert.False(type.Contains('*'), context);
            Assert.EndsWith("_" + expression["param_".Length..], name);
        }
        else if (Regex.IsMatch(expression, MagicExpressionPattern))
        {
            // The division magics of 2D and 3D launches follow the extents
            Assert.Equal("long", type);
            Assert.StartsWith("_ilgpuc_extent", name, StringComparison.Ordinal);
        }
        else if (Regex.IsMatch(expression, @"^param_\w+\.Field\d+$"))
        {
            Assert.False(type.Contains('*'), context);
        }
        else if (name.StartsWith("_ilgpuc_", StringComparison.Ordinal))
        {
            // The hidden launch arguments (offsets, group offset, grid dimension,
            // division magics): AssertHiddenParameters checks their names and order
            Assert.Equal("long", type);
        }
        else
        {
            Assert.Fail($"Unexpected OpenCL argument expression, {context}");
        }
    }

    /// <summary>
    /// Checks that a Metal argument fits its kernel parameter: buffers go to
    /// pointers, bytes go to by-reference parameters of the same size and scalars
    /// go to the parameter of the same name.
    /// </summary>
    private static void AssertMetalArgument(
        List<string> signature,
        List<(int Slot, Match Match)> arguments,
        int slot)
    {
        var match = arguments[slot].Match;
        var expression = match.Groups["expr"].Value.Trim();
        var size = match.Groups["size"].Value;
        var type = ExtractParamType(signature[slot]);
        var name = ExtractParamName(signature[slot]);
        var context = $"slot {slot}: '{match.Value}' -> '{signature[slot]}'";

        if (match.Value.StartsWith("MetalAPI.SetBuffer", StringComparison.Ordinal))
        {
            Assert.True(type.Contains('*'), context);
            Assert.Matches(@"^_mtlBuf_\d+$", expression);
            Assert.Equal(
                expression["_mtlBuf_".Length..],
                size["_mtlOff_".Length..]);
            return;
        }

        Assert.True(type.StartsWith("constant", StringComparison.Ordinal), context);
        if (expression == LanguageConfiguration.PackedLaunchParameterName)
        {
            // The hidden launch values, packed into one buffer of longs
            Assert.Equal(expression, name);
            Assert.Matches(@"^\d+$", size);
            return;
        }
        Assert.True(type.EndsWith('&'), context);
        var sizeType = size["sizeof(".Length..^1];
        if (sizeType.StartsWith("Struct_", StringComparison.Ordinal))
        {
            Assert.Contains("struct_", type, StringComparison.Ordinal);
        }
        else
        {
            var native = NativeScalarSize(
                type.Replace("constant", string.Empty).Replace("&", string.Empty));
            Assert.Equal(CSharpScalarSize(sizeType), native);
        }

        if (Regex.IsMatch(expression, @"^param_\w+$"))
        {
            Assert.EndsWith("_" + expression["param_".Length..], name);
        }
        else if (Regex.IsMatch(expression, @"^\(long\)_dim[XYZ]$") ||
            Regex.IsMatch(expression, MagicExpressionPattern))
        {
            // The launch extents and the division magics of 2D and 3D launches
            Assert.StartsWith("_ilgpuc_extent", name, StringComparison.Ordinal);
        }
        else
        {
            Assert.Matches(@"^(param_\w+\.Field\d+|viewImpl_\d+\.Length)$", expression);
        }
    }

    /// <summary>
    /// Checks the user parameters of an explicitly grouped kernel exactly: the
    /// view at the given original parameter index keeps its place and the scalar
    /// after it survives, not counting the hidden parameters of the launch. CUDA and
    /// ROCm keep the view as one structure; OpenCL and Metal flatten it into
    /// <c>p{index}_f{n}</c> fields (OpenCL with an additional buffer offset) after
    /// the scalar.
    /// </summary>
    private static void AssertGroupedUserParameters(
        BackendType backend,
        List<string> signature,
        int viewIndex)
    {
        var names = signature
            .Select(ExtractParamName)
            .Where(name => !name.StartsWith("_ilgpuc_", StringComparison.Ordinal))
            .ToList();
        List<string> expected = backend switch
        {
            BackendType.Cuda or BackendType.ROCm =>
            [
                $"param_{viewIndex}_data",
                $"param_{viewIndex + 1}_value",
            ],
            BackendType.OpenCL =>
            [
                $"param_{viewIndex}_value",
                $"param_{viewIndex + 1}_p{viewIndex}_f0",
                $"param_{viewIndex + 1}_p{viewIndex}_f0_offset",
                $"param_{viewIndex + 2}_p{viewIndex}_f1",
                $"param_{viewIndex + 3}_p{viewIndex}_f2",
                $"param_{viewIndex + 4}_p{viewIndex}_f3",
            ],
            BackendType.Metal =>
            [
                $"param_{viewIndex}_value",
                $"param_{viewIndex + 1}_p{viewIndex}_f0",
                $"param_{viewIndex + 2}_p{viewIndex}_f1",
                $"param_{viewIndex + 3}_p{viewIndex}_f2",
                $"param_{viewIndex + 4}_p{viewIndex}_f3",
            ],
            _ => throw new ArgumentOutOfRangeException(nameof(backend)),
        };
        Assert.Equal(expected, names);
    }

    /// <summary>
    /// The thread index is never a kernel parameter: the kernel body computes it
    /// from thread built-ins instead.
    /// </summary>
    private static void AssertNoIndexParameter(List<string> signature) =>
        Assert.DoesNotContain(
            signature,
            p => ExtractParamName(p).EndsWith("_index", StringComparison.Ordinal));

    /// <summary>
    /// The hidden parameters trail the user parameters: one launch extent per
    /// dimension of implicitly grouped launches followed by the division magics of
    /// 2D and 3D launches, the thread offset of linear launches, then the group
    /// offset and the grid dimension of chunked launches. Metal packs them into
    /// one buffer.
    /// </summary>
    private static void AssertHiddenParameters(
        BackendType backend,
        List<string> signature,
        int dimensions,
        bool linear,
        bool chunked)
    {
        int numExtents = dimensions == 0
            ? 0
            : new EntryPointLaunch(dimensions, IsGrouped: false).NumLaunchArguments;
        var expected = Enumerable.Range(0, numExtents)
            .Select(EntryPointLaunch.GetExtentParameterName)
            .ToList();
        if (linear)
            expected.Add(EntryPointLaunch.OffsetParameterName);
        if (chunked)
        {
            expected.Add(EntryPointLaunch.GroupOffsetParameterName);
            expected.Add(EntryPointLaunch.GridDimensionParameterName);
        }
        if (backend == BackendType.Metal && expected.Count > 0)
            expected = [LanguageConfiguration.PackedLaunchParameterName];
        var hidden = signature
            .Select(ExtractParamName)
            .Where(name => name.StartsWith("_ilgpuc_", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(expected, hidden);
        Assert.Equal(
            expected,
            signature.TakeLast(expected.Count).Select(ExtractParamName));
    }

    #endregion

    #region Source Parsing

    /// <summary>
    /// Returns the parameter declarations of the kernel entry point signature.
    /// </summary>
    private static List<string> ExtractSignature(
        string source,
        string kernelAttribute,
        string entryPoint)
    {
        var marker = $"{kernelAttribute} void {entryPoint}(";
        int start = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Kernel signature '{marker}' not found.");
        return ExtractParenthesizedList(source, start + marker.Length - 1);
    }

    /// <summary>
    /// Returns the field types and names of the generated <c>KernelArgs</c> struct
    /// in declaration order.
    /// </summary>
    private static List<(string Type, string Name)> ExtractKernelArgsFields(
        string wrapper) =>
        ExtractCSharpStructFields(wrapper, "KernelArgs");

    /// <summary>
    /// Returns the public fields of a generated C# struct in declaration order.
    /// </summary>
    private static List<(string Type, string Name)> ExtractCSharpStructFields(
        string wrapper,
        string structName)
    {
        var match = Regex.Match(wrapper, $@"struct {structName}\b");
        Assert.True(match.Success, $"Struct '{structName}' not found in the launcher.");
        int start = match.Index;
        int open = wrapper.IndexOf('{', start);
        int close = wrapper.IndexOf('}', open);
        return
        [
            .. Regex.Matches(wrapper[(open + 1)..close], @"public\s+(\S+)\s+(\w+);")
                .Select(m => (m.Groups[1].Value, m.Groups[2].Value))
        ];
    }

    /// <summary>
    /// Returns the sizes of all leaf fields of a marshaled C# argument type, or
    /// null for a structure of the user program, whose layout the launcher does not
    /// declare.
    /// </summary>
    private static List<int>? FlattenCSharpSizes(string type, string wrapper)
    {
        if (type.StartsWith("Struct_", StringComparison.Ordinal))
            return null;
        if (type.StartsWith("ViewImplementation<", StringComparison.Ordinal))
            return [8, 8];
        if (type.StartsWith("Marshaled_", StringComparison.Ordinal))
        {
            return
            [
                .. ExtractCSharpStructFields(wrapper, type)
                    .SelectMany(f => FlattenCSharpSizes(f.Type, wrapper)!)
            ];
        }
        return [CSharpScalarSize(type)];
    }

    /// <summary>
    /// Returns the sizes of all leaf fields of a native kernel parameter type.
    /// </summary>
    private static List<int> FlattenNativeSizes(string type, string source)
    {
        if (!type.StartsWith("struct_", StringComparison.Ordinal))
            return [NativeScalarSize(type)];

        var match = Regex.Match(source, $@"struct {type}\s*\{{");
        Assert.True(match.Success, $"Struct '{type}' not found in the kernel source.");
        int start = match.Index;
        int open = source.IndexOf('{', start);
        int close = source.IndexOf('}', open);
        return
        [
            .. source[(open + 1)..close]
                .Split(';', StringSplitOptions.RemoveEmptyEntries |
                    StringSplitOptions.TrimEntries)
                .Select(field => field[..field.LastIndexOf(' ')])
                .SelectMany(fieldType => FlattenNativeSizes(fieldType, source))
        ];
    }

    /// <summary>
    /// Returns the size of a primitive C# type.
    /// </summary>
    private static int CSharpScalarSize(string type) => type switch
    {
        "byte" or "sbyte" or "bool" => 1,
        "short" or "ushort" or "Half" => 2,
        "int" or "uint" or "float" => 4,
        "long" or "ulong" or "double" => 8,
        _ => throw new NotSupportedException($"Unknown C# argument type '{type}'."),
    };

    /// <summary>
    /// Returns the size of a primitive or pointer type of the generated native
    /// source, ignoring address space qualifiers.
    /// </summary>
    private static int NativeScalarSize(string type)
    {
        type = type.Trim();
        if (type.Contains('*'))
            return 8;
        foreach (var qualifier in new[] { "global ", "device ", "const ", "constant " })
            type = type.Replace(qualifier, string.Empty);
        return type.Trim() switch
        {
            "char" or "signed char" or "unsigned char" or "uchar" or "bool" => 1,
            "short" or "unsigned short" or "ushort" or "half" or "__half" => 2,
            "int" or "unsigned int" or "uint" or "float" => 4,
            "long" or "long long" or "unsigned long long" or "ulong" or "double" => 8,
            var other => throw new NotSupportedException(
                $"Unknown native argument type '{other}'."),
        };
    }

    /// <summary>
    /// Returns the top-level comma-separated entries of the balanced parenthesized
    /// list that opens at the given index.
    /// </summary>
    private static List<string> ExtractParenthesizedList(string source, int openIndex)
    {
        Assert.Equal('(', source[openIndex]);
        var entries = new List<string>();
        int depth = 0;
        int entryStart = openIndex + 1;
        for (int i = openIndex; i < source.Length; ++i)
        {
            switch (source[i])
            {
                case '(':
                    ++depth;
                    break;
                case ')':
                    if (--depth == 0)
                    {
                        AddEntry(source[entryStart..i], entries);
                        return entries;
                    }
                    break;
                case ',' when depth == 1:
                    AddEntry(source[entryStart..i], entries);
                    entryStart = i + 1;
                    break;
            }
        }
        Assert.Fail("Unbalanced parentheses in generated source.");
        return entries;
    }

    /// <summary>
    /// Adds a trimmed, non-empty entry to the list.
    /// </summary>
    private static void AddEntry(string entry, List<string> entries)
    {
        entry = entry.Trim();
        if (entry.Length > 0)
            entries.Add(entry);
    }

    /// <summary>
    /// Returns the declared type of a C-style parameter declaration, ignoring
    /// trailing Metal attributes such as <c>[[buffer(0)]]</c> and the name, and
    /// keeping the by-reference marker of Metal.
    /// </summary>
    private static string ExtractParamType(string declaration)
    {
        int attributeStart = declaration.IndexOf("[[", StringComparison.Ordinal);
        if (attributeStart >= 0)
            declaration = declaration[..attributeStart];
        declaration = declaration.TrimEnd();
        var name = ExtractParamName(declaration);
        var type = declaration[..^name.Length].Trim();
        // Metal passes scalars by constant reference: keep the marker on the type
        return type;
    }

    /// <summary>
    /// Returns the declared name of a C-style parameter declaration, ignoring
    /// trailing Metal attributes such as <c>[[buffer(0)]]</c>.
    /// </summary>
    private static string ExtractParamName(string declaration)
    {
        int attributeStart = declaration.IndexOf("[[", StringComparison.Ordinal);
        if (attributeStart >= 0)
            declaration = declaration[..attributeStart];
        var match = Regex.Match(declaration.TrimEnd(), @"(\w+)$");
        Assert.True(match.Success, $"No parameter name in '{declaration}'.");
        return match.Groups[1].Value;
    }

    #endregion

    /// <summary>
    /// Resolves a kernel method by name.
    /// </summary>
    private static MethodInfo GetKernel(Type kernelClass, string name) =>
        kernelClass.GetMethod(
            name,
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new ArgumentException(
            $"Method '{name}' not found on type '{kernelClass.Name}'");
}
