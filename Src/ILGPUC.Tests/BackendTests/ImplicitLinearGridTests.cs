// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ImplicitLinearGridTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Hardware-free tests of the launch geometry of the GPU backends: implicitly
/// grouped 2D and 3D launches run as a 1D grid over all threads of the extent,
/// and the kernel rebuilds its index from the linear thread id. Explicitly
/// grouped launches keep their grid.
/// </summary>
public sealed class ImplicitLinearGridTests(ITestOutputHelper output)
{
    /// <summary>
    /// The definition of the warp mask function that every CUDA source has.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex WarpMaskFunction = new(
        @"static __device__ __forceinline__ unsigned int ilgpu_warp_mask\(\)\s*\{[^}]*\}",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// Kernels launched with an explicit <c>KernelConfig</c>. Declared outside the
    /// <c>ILGPUC.Tests.Kernels</c> namespace so that <see cref="KernelRegistry"/>
    /// does not discover them as implicitly grouped kernels.
    /// </summary>
    private static class GroupedKernels
    {
        public static void GroupedKernelIndexKernel(
            KernelIndex index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index.GridIndex * Group.Dimension + index.GroupIndex] =
                Group.Index;
        }

        public static void GroupedStoreKernel(ArrayView1D<int, Stride1D.Dense> data)
        {
            long idx = Grid.GlobalThreadIndex;
            if (idx < data.Length)
                data[idx] = Group.Index;
        }
    }

    /// <summary>
    /// Implicitly grouped kernels of every index type, some of which use group
    /// functions. Declared outside the <c>ILGPUC.Tests.Kernels</c> namespace so
    /// that <see cref="KernelRegistry"/> does not enroll them.
    /// </summary>
    private static class ImplicitKernels
    {
        public static void Linear1DKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Group.AllReduce(1, 0, (a, b) => a + b);
        }

        public static void Linear2DKernel(
            Index2D index,
            ArrayView1D<int, Stride1D.Dense> data,
            int width)
        {
            data[index.Y * width + index.X] =
                Group.AllReduce(1, 0, (a, b) => a + b) +
                Group.Broadcast(Group.Index, 0) + Warp.LaneIndex;
        }

        public static void Linear3DKernel(
            Index3D index,
            ArrayView1D<int, Stride1D.Dense> data,
            int width,
            int height)
        {
            var shared = Group.GetSharedMemory<int>(1024);
            shared[Group.Index] = index.X;
            Group.Barrier();
            data[(index.Z * height + index.Y) * width + index.X] =
                shared[Group.Dimension - 1 - Group.Index] + (int)Grid.Index;
        }

        public static void LongLinear2DKernel(
            LongIndex2D index,
            ArrayView1D<long, Stride1D.Dense> data,
            long width)
        {
            data[index.Y * width + index.X] = index.X + index.Y;
        }

        public static void LongLinear3DKernel(
            LongIndex3D index,
            ArrayView1D<long, Stride1D.Dense> data,
            long width,
            long height)
        {
            data[(index.Z * height + index.Y) * width + index.X] =
                index.X + index.Y + index.Z;
        }
    }

    /// <summary>
    /// The GPU backends.
    /// </summary>
    public static TheoryData<BackendType> Backends() =>
        new(BackendType.Cuda, BackendType.ROCm, BackendType.OpenCL, BackendType.Metal);

    /// <summary>
    /// The GPU backends combined with the implicitly grouped 2D and 3D kernels.
    /// </summary>
    public static TheoryData<BackendType, string> MultiDimensionalKernels()
    {
        var data = new TheoryData<BackendType, string>();
        foreach (var backend in Backends())
        {
            foreach (var kernel in MultiDimensionalKernelNames)
                data.Add((BackendType)backend[0], kernel);
        }
        return data;
    }

    /// <summary>
    /// The backends with a native compiler combined with all implicitly grouped
    /// kernels.
    /// </summary>
    public static TheoryData<BackendType, string> NativeKernels()
    {
        var data = new TheoryData<BackendType, string>();
        foreach (var backend in Backends())
        {
            data.Add((BackendType)backend[0], nameof(ImplicitKernels.Linear1DKernel));
            foreach (var kernel in MultiDimensionalKernelNames)
                data.Add((BackendType)backend[0], kernel);
        }
        return data;
    }

    private static readonly string[] MultiDimensionalKernelNames =
    [
        nameof(ImplicitKernels.Linear2DKernel),
        nameof(ImplicitKernels.Linear3DKernel),
        nameof(ImplicitKernels.LongLinear2DKernel),
        nameof(ImplicitKernels.LongLinear3DKernel),
    ];

    /// <summary>
    /// Implicitly grouped 2D and 3D launches run a 1D grid of exactly the threads
    /// of the extent (Metal, up to 2^32 - 1 threads), or of whole groups covering
    /// them: a single group of
    /// all threads if it fits, otherwise groups of the auto group size. The
    /// launcher rejects extents with more threads than the 1D grid can hold.
    /// </summary>
    [Theory]
    [MemberData(nameof(MultiDimensionalKernels))]
    public void MultiDimensionalLaunch_RunsLinearGrid(
        BackendType backend,
        string kernelName)
    {
        int dimensions = kernelName.Contains("3D", StringComparison.Ordinal) ? 3 : 2;
        var (_, wrapper) = Generate(
            backend,
            GetKernel(typeof(ImplicitKernels), kernelName),
            EntryPointLaunch.Implicit(dimensions));

        // The dimensions of int launches are long values within int
        var dimZ = dimensions == 3 ? "(int)_dimZ" : "1";
        var maxThreads = backend switch
        {
            BackendType.Metal => "uint.MaxValue",
            BackendType.ROCm =>
                "System.Math.Min(uint.MaxValue / _ilgpuc_groupSize * " +
                "_ilgpuc_groupSize, (long)int.MaxValue * _ilgpuc_groupSize)",
            _ => "(long)int.MaxValue * _ilgpuc_groupSize",
        };
        Assert.Contains(
            "long _ilgpuc_extent = AcceleratorStream.GetLaunchThreadCount(" +
            $"new Index3D((int)_dimX, (int)_dimY, {dimZ}), {maxThreads});",
            wrapper,
            StringComparison.Ordinal);
        Assert.DoesNotContain("userExtent > 0", wrapper, StringComparison.Ordinal);

        var extents = Enumerable.Range(0, dimensions)
            .Select(i => new[] { "_dimX", "_dimY", "_dimZ" }[i])
            .ToArray();
        if (backend == BackendType.Metal)
        {
            Assert.Contains(
                "MetalAPI.DispatchThreads(encoder,",
                wrapper,
                StringComparison.Ordinal);
            Assert.Contains(
                "_ilgpuc_extent, launchConfig.GroupSize);",
                wrapper,
                StringComparison.Ordinal);
            // The thread count is checked before any command is encoded
            Assert.True(
                wrapper.IndexOf("GetLaunchThreadCount", StringComparison.Ordinal) <
                wrapper.IndexOf("CreateCommandBuffer", StringComparison.Ordinal));
            foreach (var extent in extents.Concat(
                Enumerable.Range(0, dimensions - 1).Select(i =>
                    $@"AcceleratorStream\.GetLaunchDivisorMagic\({extents[i]}\)")))
            {
                // Packed into the one buffer of the hidden launch values
                var value = extent.StartsWith('_') ? $@"\(long\){extent}" : extent;
                Assert.Matches($@"_ilgpuc_launch\[\d+\] = {value};", wrapper);
            }
            Assert.Matches(
                $@"MetalAPI\.SetBytes\(encoder, _ilgpuc_launch, " +
                $@"{(2 * dimensions - 1) * sizeof(long)}, \d+\);",
                wrapper);
            return;
        }

        foreach (var line in new[]
        {
            "_ilgpuc_bX = _ilgpuc_extent <= _ilgpuc_maxBlock " +
                "? (int)_ilgpuc_extent : _ilgpuc_groupSize;",
            "_ilgpuc_gX = AcceleratorStream.GetLaunchGridSize(" +
                "(_ilgpuc_extent + _ilgpuc_bX - 1) / _ilgpuc_bX);",
            "_ilgpuc_bY = _ilgpuc_bZ = _ilgpuc_gY = _ilgpuc_gZ = 1;",
        })
        {
            Assert.Contains(line, wrapper, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("_ilgpuc_bY = System", wrapper, StringComparison.Ordinal);
        Assert.DoesNotContain("_ilgpuc_gY = (", wrapper, StringComparison.Ordinal);
    }

    /// <summary>
    /// Implicitly grouped 2D and 3D kernels rebuild their index from the linear
    /// thread id of the 1D grid: X fastest, one division per inner dimension, with
    /// a single guard against the thread count on the backends whose grid has
    /// whole groups, and 32-bit math whenever the launch has fewer than 2^32
    /// threads. Long indices get long fields. No per-axis built-in is used.
    /// </summary>
    [Theory]
    [MemberData(nameof(MultiDimensionalKernels))]
    public void MultiDimensionalKernel_RebuildsIndexFromLinearId(
        BackendType backend,
        string kernelName)
    {
        int dimensions = kernelName.Contains("3D", StringComparison.Ordinal) ? 3 : 2;
        bool isLong = kernelName.StartsWith("Long", StringComparison.Ordinal);
        var (source, _) = Generate(
            backend,
            GetKernel(typeof(ImplicitKernels), kernelName),
            EntryPointLaunch.Implicit(dimensions));
        source = WarpMaskFunction.Replace(source, string.Empty);
        var lines = source.Split('\n').Select(line => line.Trim()).ToList();

        var (u32, u64, linearId, fieldType) = backend switch
        {
            BackendType.Cuda => (
                "unsigned int",
                "unsigned long long",
                "(unsigned long long)blockIdx.x * blockDim.x + threadIdx.x",
                isLong ? "long long" : "int"),
            BackendType.ROCm => (
                "unsigned int",
                "unsigned long long",
                "(unsigned long long)hipBlockIdx_x * hipBlockDim_x + hipThreadIdx_x",
                isLong ? "long long" : "int"),
            BackendType.OpenCL => (
                "uint",
                "ulong",
                "(ulong)get_global_id(0)",
                isLong ? "long" : "int"),
            _ => ("uint", "ulong", "thread_position_in_grid.x", isLong ? "long" : "int"),
        };

        foreach (var builtIn in new[]
        {
            "blockIdx.y", "blockIdx.z", "threadIdx.y", "hipBlockIdx_y",
            "hipThreadIdx_y", "get_global_id(1)", "get_global_id(2)",
            "thread_position_in_grid.y", "thread_position_in_grid.z",
        })
        {
            Assert.DoesNotContain(builtIn, source, StringComparison.Ordinal);
        }

        bool guarded = backend != BackendType.Metal;
        bool wide = backend is BackendType.Cuda or BackendType.OpenCL;
        var count = string.Join(
            " * ",
            Enumerable.Range(0, dimensions)
                .Select(i => $"({u64}){EntryPointLaunch.GetExtentParameterName(i)}"));
        if (guarded)
        {
            Assert.Contains($"{u64} _ilgpuc_i = {linearId};", lines);
            Assert.Contains($"{u64} _ilgpuc_n = {count};", lines);
            Assert.Contains("if (_ilgpuc_i >= _ilgpuc_n) return;", lines);
            Assert.Single(
                lines,
                line => line.EndsWith(") return;", StringComparison.Ordinal)
                    && line.Contains("_ilgpuc_", StringComparison.Ordinal));
        }
        else
        {
            Assert.DoesNotContain("_ilgpuc_n", source, StringComparison.Ordinal);
            Assert.DoesNotContain(") return;", source, StringComparison.Ordinal);
        }
        Assert.Equal(
            wide ? 1 : 0,
            lines.Count(line => line == "if ((_ilgpuc_n >> 32) == 0)"));

        var mulHigh = backend switch
        {
            BackendType.Cuda or BackendType.ROCm => "__umulhi",
            BackendType.OpenCL => "mul_hi",
            _ => "mulhi",
        };
        var launch = EntryPointLaunch.Implicit(dimensions);
        string Quotient(string type, int i)
        {
            // The 32-bit rebuild divides with the magic of the extent, the 64-bit
            // one with a division
            var q = $"_ilgpuc_q{i}";
            var magic = launch.GetDivisorMagicParameterName(i);
            return type == u32
                ? $"{type} _ilgpuc_q{i + 1} = ({type})((({u64}){mulHigh}({q}, " +
                    $"({type}){magic}) + {q}) >> ({type})({magic} >> 32));"
                : $"{type} _ilgpuc_q{i + 1} = {q} / _ilgpuc_d{i};";
        }

        var types = wide ? new[] { u32, u64 } : new[] { u32 };
        foreach (var type in types)
        {
            var linear = guarded ? "_ilgpuc_i" : linearId;
            Assert.Contains($"{type} _ilgpuc_q0 = ({type}){linear};", lines);
            Assert.Contains($"{type} _ilgpuc_d0 = ({type})_ilgpuc_extent0;", lines);
            Assert.Contains(Quotient(type, 0), lines);
            Assert.Contains(
                $"param_0_index.Field0 = ({fieldType})" +
                "(_ilgpuc_q0 - _ilgpuc_q1 * _ilgpuc_d0);",
                lines);
            if (dimensions == 2)
            {
                Assert.Contains(
                    $"param_0_index.Field1 = ({fieldType})_ilgpuc_q1;",
                    lines);
                continue;
            }
            Assert.Contains($"{type} _ilgpuc_d1 = ({type})_ilgpuc_extent1;", lines);
            Assert.Contains(Quotient(type, 1), lines);
            Assert.Contains(
                $"param_0_index.Field1 = ({fieldType})" +
                "(_ilgpuc_q1 - _ilgpuc_q2 * _ilgpuc_d1);",
                lines);
            Assert.Contains($"param_0_index.Field2 = ({fieldType})_ilgpuc_q2;", lines);
        }
    }

    /// <summary>
    /// Implicitly grouped 1D launches keep their index: the linear id, offset by
    /// the launch chunk, with one guard against the extent, and no rebuild.
    /// </summary>
    [Theory]
    [MemberData(nameof(Backends))]
    public void Linear1DLaunch_IsUnchanged(BackendType backend)
    {
        var (source, wrapper) = Generate(
            backend,
            GetKernel(typeof(ImplicitKernels), nameof(ImplicitKernels.Linear1DKernel)),
            EntryPointLaunch.Implicit(1));
        Assert.DoesNotContain("_ilgpuc_q0", source, StringComparison.Ordinal);
        Assert.DoesNotContain("GetLaunchThreadCount", wrapper, StringComparison.Ordinal);
        if (backend == BackendType.Metal)
        {
            // Exactly the threads of each chunk in groups of the automatic size,
            // with a partial last group, and the guard against the extent
            Assert.Contains(
                "if ((uint)param_0_index >= _ilgpuc_extent0) return;",
                source,
                StringComparison.Ordinal);
            Assert.Contains(
                "MetalAPI.DispatchThreads(encoder, " +
                "new Index3D((int)_ilgpuc_count, _ilgpuc_gY, _ilgpuc_gZ), " +
                "new Index3D(_ilgpuc_bX, _ilgpuc_bY, _ilgpuc_bZ));",
                wrapper,
                StringComparison.Ordinal);
            Assert.DoesNotContain(
                "DispatchThreadgroups",
                wrapper,
                StringComparison.Ordinal);
            Assert.DoesNotContain("_ilgpuc_maxBlock", wrapper, StringComparison.Ordinal);
            return;
        }
        // The int index of the thread is compared as unsigned (see
        // ImplicitIndexGuardSourceTests)
        var unsignedType = backend == BackendType.OpenCL ? "uint" : "unsigned int";
        Assert.Contains(
            $"if (({unsignedType})param_0_index >= _ilgpuc_extent0) return;",
            source,
            StringComparison.Ordinal);
        // The launch runs in chunks of the threads of the extent
        Assert.Contains(
            "long _ilgpuc_total = userExtent > 0 ? userExtent " +
            ": (long)launchConfig.GridSize * _ilgpuc_groupSize;",
            wrapper,
            StringComparison.Ordinal);
        Assert.Contains(
            "long _ilgpuc_extent = _ilgpuc_count;",
            wrapper,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// The native compiler of every GPU backend accepts the rebuilt indices of
    /// implicitly grouped kernels, with group functions, shared memory and long
    /// indices.
    /// </summary>
    [SkippableTheory]
    [MemberData(nameof(NativeKernels))]
    public async Task ImplicitKernel_CompilesNatively(
        BackendType backend,
        string kernelName)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(backend),
            $"Native compiler for {backend} is not available");
        using var helper = new CompilationHelper();
        var result = await AssertionRecorder.RunAsync(
            () => helper.CompileToNativeAsync(
                GetKernel(typeof(ImplicitKernels), kernelName),
                backend));
        Assert.NotNull(result);
        Assert.True(result!.Success, $"Native compilation failed: {result.StdErr}");
    }

    /// <summary>
    /// The magic numbers of the 32-bit rebuild divide every 32-bit thread id by
    /// the extent exactly, as the kernels compute it:
    /// <c>(mulhi(n, m) + n) &gt;&gt; s</c> with the sum in 64 bits.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(10)]
    [InlineData(17)]
    [InlineData(100)]
    [InlineData(1024)]
    [InlineData(1025)]
    [InlineData(1920)]
    [InlineData(4093)]
    [InlineData(65535)]
    [InlineData(65537)]
    [InlineData(1 << 20 | 1)]
    [InlineData(1 << 30)]
    [InlineData(int.MaxValue - 1)]
    [InlineData(int.MaxValue)]
    public void GetLaunchDivisorMagic_DividesEveryThreadId(int divisor)
    {
        long packed = AcceleratorStream.GetLaunchDivisorMagic(divisor);
        uint magic = (uint)packed;
        int shift = (int)(packed >> 32);
        uint Divide(uint n) =>
            (uint)(((ulong)(uint)(((ulong)n * magic) >> 32) + n) >> shift);

        var random = new Random(divisor);
        for (int k = 0; k < 200_000; ++k)
        {
            uint n = k switch
            {
                < 70_000 => (uint)k,
                < 140_000 => uint.MaxValue - (uint)(k - 70_000),
                _ => (uint)random.NextInt64(0, 1L << 32),
            };
            Assert.Equal(n / (uint)divisor, Divide(n));
        }
        foreach (uint multiple in new[] { 1u, 2u, 3u, 1000u })
        {
            ulong n = (ulong)divisor * multiple;
            if (n > uint.MaxValue)
                continue;
            Assert.Equal(multiple, Divide((uint)n));
            if (n > 0)
                Assert.Equal(multiple - 1, Divide((uint)(n - 1)));
        }
    }

    /// <summary>
    /// The thread count of 2D and 3D launches is the product of the extent, up to
    /// the limit of the backend; larger or negative extents are rejected, also if
    /// their product does not fit into 64 bits.
    /// </summary>
    [Theory]
    [InlineData(10, 7, 1, 1000L, 70L)]
    [InlineData(10, 7, 3, 210L, 210L)]
    [InlineData(0, 7, 3, 0L, 0L)]
    [InlineData(65536, 32768, 1, int.MaxValue, -1L)]
    [InlineData(46341, 46340, 1, int.MaxValue, 2147441940L)]
    [InlineData(65536, 65536, 1, uint.MaxValue, -1L)]
    [InlineData(65536, 65535, 1, uint.MaxValue, 4294901760L)]
    [InlineData(int.MaxValue, int.MaxValue, int.MaxValue, long.MaxValue, -1L)]
    [InlineData(-1, 7, 3, 1000L, -1L)]
    public void GetLaunchThreadCount_ChecksLimit(
        int dimX,
        int dimY,
        int dimZ,
        long maxThreadCount,
        long expected)
    {
        var extent = new Index3D(dimX, dimY, dimZ);
        if (expected >= 0)
        {
            Assert.Equal(
                expected,
                AcceleratorStream.GetLaunchThreadCount(extent, maxThreadCount));
            return;
        }
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => AcceleratorStream.GetLaunchThreadCount(extent, maxThreadCount));
        Assert.Equal("extent", exception.ParamName);
        Assert.Equal((Int128)dimX * dimY * dimZ, exception.ActualValue);
        Assert.Contains(
            $"(exceeds maximum {maxThreadCount})",
            exception.Message,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Explicitly grouped launches with a <c>KernelIndex</c> keep their 1D grid of
    /// <c>KernelConfig.GridSize</c> groups of <c>KernelConfig.GroupSize</c> threads,
    /// in chunks of whole groups, and the kernel takes the index from the group
    /// offset of the chunk and the group and thread built-ins without an extent.
    /// </summary>
    [Theory]
    [MemberData(nameof(Backends))]
    public void GroupedKernelIndexLaunch_KeepsConfigGrid(BackendType backend)
    {
        var (source, wrapper) = Generate(
            backend,
            nameof(GroupedKernels.GroupedKernelIndexKernel),
            EntryPointLaunch.Grouped(hasKernelIndex: true));
        AssertGroupedLaunch(backend, source, wrapper);

        var (gridIndex, groupIndex) = backend switch
        {
            BackendType.Cuda => (
                "Field0 = _ilgpuc_groupOffset + (long long)blockIdx.x;",
                "Field1 = (int)threadIdx.x;"),
            BackendType.ROCm => (
                "Field0 = _ilgpuc_groupOffset + (long long)hipBlockIdx_x;",
                "Field1 = (int)hipThreadIdx_x;"),
            BackendType.OpenCL => (
                "Field0 = _ilgpuc_groupOffset + (long)get_group_id(0);",
                "Field1 = (int)get_local_id(0);"),
            _ => (
                "Field0 = _ilgpuc_groupOffset + (long)threadgroup_position_in_grid.x;",
                "Field1 = (int)thread_position_in_threadgroup.x;"),
        };
        Assert.Contains(gridIndex, source, StringComparison.Ordinal);
        Assert.Contains(groupIndex, source, StringComparison.Ordinal);
    }

    /// <summary>
    /// Explicitly grouped launches without an index keep their 1D grid.
    /// </summary>
    [Theory]
    [MemberData(nameof(Backends))]
    public void GroupedLaunch_KeepsConfigGrid(BackendType backend)
    {
        var (source, wrapper) = Generate(
            backend,
            nameof(GroupedKernels.GroupedStoreKernel),
            EntryPointLaunch.Grouped(hasKernelIndex: false));
        AssertGroupedLaunch(backend, source, wrapper);
    }

    /// <summary>
    /// Asserts the launch shape of explicitly grouped launches: the configured grid
    /// and group sizes on X, in chunks of whole groups, no thread count of the
    /// extent and no index rebuild.
    /// </summary>
    private static void AssertGroupedLaunch(
        BackendType backend,
        string source,
        string wrapper)
    {
        Assert.DoesNotContain("_ilgpuc_extent", source, StringComparison.Ordinal);
        Assert.DoesNotContain("_ilgpuc_q0", source, StringComparison.Ordinal);
        Assert.DoesNotContain("GetLaunchThreadCount", wrapper, StringComparison.Ordinal);
        if (backend == BackendType.Metal)
        {
            // All groups of the resolved launch configuration, in chunks
            Assert.Contains(
                "MetalAPI.DispatchThreadgroups(encoder, " +
                "new Index3D(_ilgpuc_gX, _ilgpuc_gY, _ilgpuc_gZ), " +
                "new Index3D(_ilgpuc_bX, _ilgpuc_bY, _ilgpuc_bZ));",
                wrapper,
                StringComparison.Ordinal);
        }

        // Chunks of whole groups of the configured group size on every backend
        Assert.Contains(
            "int _ilgpuc_blockSize = _ilgpuc_groupSize;",
            wrapper,
            StringComparison.Ordinal);
        Assert.Contains(
            "long _ilgpuc_total = launchConfig.GridSize;",
            wrapper,
            StringComparison.Ordinal);
        Assert.Contains(
            "_ilgpuc_bX = _ilgpuc_blockSize;",
            wrapper,
            StringComparison.Ordinal);
        Assert.Contains(
            "_ilgpuc_gX = (int)_ilgpuc_count;",
            wrapper,
            StringComparison.Ordinal);
        Assert.Contains(
            "_ilgpuc_bY = _ilgpuc_bZ = _ilgpuc_gY = _ilgpuc_gZ = 1;",
            wrapper,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Generates the kernel source and the launcher of a grouped kernel.
    /// </summary>
    private (string Source, string Wrapper) Generate(
        BackendType backend,
        string kernelName,
        EntryPointLaunch launch) =>
        Generate(backend, GetKernel(typeof(GroupedKernels), kernelName), launch);

    /// <summary>
    /// Generates the kernel source and the launcher of a kernel.
    /// </summary>
    private (string Source, string Wrapper) Generate(
        BackendType backend,
        MethodInfo kernel,
        EntryPointLaunch launch)
    {
        using var helper = new CompilationHelper();
        var (compiled, wrapper) = AssertionRecorder.Run(
            () => helper.GenerateLauncher(kernel, backend, launch));
        output.WriteLine("// ----- Kernel source -----");
        output.WriteLine(compiled.SourceCode);
        output.WriteLine("// ----- Launcher wrapper -----");
        output.WriteLine(wrapper);
        return (compiled.SourceCode, wrapper);
    }

    /// <summary>
    /// Resolves a static kernel method by name.
    /// </summary>
    private static MethodInfo GetKernel(Type kernelClass, string name) =>
        kernelClass.GetMethod(
            name,
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new ArgumentException($"Method '{name}' not found");
}
