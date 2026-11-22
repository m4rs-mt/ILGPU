// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupCollectiveBarrierIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using ILGPU.Runtime.Cuda;
using ILGPU.Runtime.Metal;
using ILGPU.Runtime.OpenCL;
using ILGPU.Runtime.ROCm;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Tests the group barriers that <see cref="LowerGroupCollectives"/> emits: a
/// group reduction ends with a group barrier after its last read of its shared
/// memory, so that the next call from the same call site, such as in the next
/// iteration of a loop, cannot overwrite a slot that a slower warp has not read,
/// while a group all-reduce and a group scan need no such barrier (see
/// <see cref="GroupCollectiveSlotCountIRTests"/> for two calls from one call
/// site). The kernels use method groups, which the frontend recognizes without
/// inlining.
/// </summary>
public sealed class GroupCollectiveBarrierIRTests
{
    /// <summary>
    /// Kernels compiled directly via <see cref="CompilationHelper"/>. This
    /// class is intentionally outside the <c>ILGPUC.Tests.Kernels</c>
    /// namespace so <see cref="KernelRegistry"/> does not enroll it in the
    /// backend test matrix.
    /// </summary>
    private static class RegressionKernels
    {
        public static void GroupReduceKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Group.Reduce(data[index], int.MinValue, XMath.Max);
        }

        public static void GroupAllReduceKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Group.AllReduce(data[index], int.MinValue, XMath.Max);
        }

        public static void GroupInclusiveScanKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Group.InclusiveScan(data[index], int.MaxValue, XMath.Min);
        }

        public static void GroupExclusiveScanKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Group.ExclusiveScan(data[index], int.MinValue, XMath.Max);
        }

        public static void GroupBarrierPopCountKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Group.BarrierPopCount(data[index] != 0);
        }

        public static void GroupBroadcastKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Group.Broadcast(data[index], data[0]);
        }

        public static void GroupRadixSortKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Group.RadixSort<int, AscendingInt32>(data[index]);
        }

        public static void GroupReduceEarlyReturnKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data, int count)
        {
            if (index >= count)
                return;
            data[index] = Group.Reduce(data[index], int.MinValue, XMath.Max);
        }

        public static void GroupAllReduceEarlyReturnKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data, int count)
        {
            if (index >= count)
                return;
            data[index] = Group.AllReduce(data[index], int.MinValue, XMath.Max);
        }

        public static void GroupInclusiveScanEarlyReturnKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data, int count)
        {
            if (index >= count)
                return;
            data[index] = Group.InclusiveScan(data[index], int.MaxValue, XMath.Min);
        }

        public static void GroupBarrierPopCountEarlyReturnKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data, int count)
        {
            if (index >= count)
                return;
            data[index] = Group.BarrierPopCount(data[index] != 0);
        }

        public static void GroupRadixSortEarlyReturnKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data, int count)
        {
            if (index >= count)
                return;
            data[index] = Group.RadixSort<int, AscendingInt32>(data[index]);
        }

        public static void GroupAllReduceGridIndexReturnKernel(
            KernelIndex index, ArrayView1D<int, Stride1D.Dense> data, int count)
        {
            if (index.GridIndex >= count)
                return;
            data[index.GroupIndex] =
                Group.AllReduce(data[index.GroupIndex], int.MinValue, XMath.Max);
        }

        public static void GroupAllReduceGroupIndexReturnKernel(
            KernelIndex index, ArrayView1D<int, Stride1D.Dense> data, int count)
        {
            if (index.GroupIndex >= count)
                return;
            data[index.GroupIndex] =
                Group.AllReduce(data[index.GroupIndex], int.MinValue, XMath.Max);
        }

        public static void GroupAllReduceInBranchKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data, int count)
        {
            if (index < count)
                data[index] = Group.AllReduce(data[index], int.MinValue, XMath.Max);
        }

        public static void GroupAllReduceUniformReturnKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data, int count)
        {
            if (count == 0)
                return;
            data[index] = Group.AllReduce(data[index], int.MinValue, XMath.Max);
        }

        public static void GroupAllReduceDivergentStoreKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int x = Group.AllReduce(data[index], int.MinValue, XMath.Max);
            if ((index & 1) == 0)
                data[index] = x;
        }

        public static void GroupAllReduceUniformLoopKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data, int count)
        {
            int x = data[index];
            for (int k = 0; k < count; ++k)
                x = Group.AllReduce(x, int.MinValue, XMath.Max) + k;
            data[index] = x;
        }

        public static void GroupAllReduceDivergentLoopKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int x = data[index];
            for (int k = 0; k < (x & 7); ++k)
                x = Group.AllReduce(x, int.MinValue, XMath.Max) + k;
            data[index] = x;
        }

        public static void GroupAllReduceReturnInLoopKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int x = data[index];
            for (int k = 0; k < 8; ++k)
            {
                x = Group.AllReduce(x, int.MinValue, XMath.Max) + k;
                if (x == index)
                    return;
            }
            data[index] = x;
        }
    }

    /// <summary>
    /// Returns the capabilities of the GPU backend with the given name: CUDA, ROCm
    /// or Metal.
    /// </summary>
    private static AcceleratorCapabilities GetBackendCapabilities(string backend) =>
        backend switch
        {
            "Cuda" => CudaAcceleratorCapabilities.FromArchitecture(
                CudaArchitecture.SM_80),
            "ROCm" => ROCmAcceleratorCapabilities.FromArchitectureString("gfx1100"),
            "Metal" => new MetalAcceleratorCapabilities(),
            _ => throw new System.ArgumentOutOfRangeException(nameof(backend)),
        };

    /// <summary>
    /// Returns true if the given value reaches a shared memory global through
    /// its operands.
    /// </summary>
    private static bool UsesSharedMemory(Value value)
    {
        var visited = new HashSet<Value>();
        var worklist = new Stack<Value>();
        worklist.Push(value);
        while (worklist.TryPop(out var current))
        {
            if (!visited.Add(current))
                continue;
            if (current is Global { AddressSpace: MemoryAddressSpace.Shared })
                return true;
            foreach (var operand in current.Values)
                worklist.Push(operand);
        }
        return false;
    }

    /// <summary>
    /// Lowers the collectives of the given kernel for groups of up to the given
    /// number of threads in warps of the given size, by default several warps of
    /// 32 threads, and returns the values of the lowered kernel in order.
    /// </summary>
    private static List<Value> LowerKernel(
        string kernelName,
        AcceleratorCapabilities capabilities,
        int warpSize = 32,
        int maxNumThreadsPerGroup = 1024,
        bool groupedLaunch = false,
        bool exactGroupThreadCount = false,
        bool ssa = false)
    {
        using var helper = new CompilationHelper();
        var kernel = typeof(RegressionKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        var properties = new CompilationProperties();
        var module = helper.CompileToModule(kernel, properties);
        if (ssa)
        {
            // Inline the accessors of structures, such as the kernel index, and
            // promote locals, such as loop counters, to SSA values
            var builder = Transformer.CreateBuilder();
            builder.Add(static args => new Inliner(args));
            builder.Add(static args => new SimplifyControlFlow(args));
            builder.Add(static args => new SSAConstruction(args));
            builder.Add(static args => new SSACleanup(args));
            module = builder.ToTransformer().Apply(
                properties,
                helper.TypeManager,
                module);
        }

        var specification = new ArchitectureSpecification(
            capabilities,
            warpSize,
            new AcceleratorArchitecture(0, 0),
            SupportsViews: false,
            maxNumThreadsPerGroup)
        {
            GroupedLaunch = groupedLaunch,
            ExactGroupThreadCount = exactGroupThreadCount,
        };
        var transformer = Transformer.Create(
            args => new LowerGroupCollectives(args, specification));
        var lowered = transformer.Apply(properties, helper.TypeManager, module);

        var values = new List<Value>();
        foreach (var method in lowered.Methods)
        {
            if (!method.HasImplementation || method.Source?.Name != kernelName)
                continue;
            foreach (var block in method.Blocks)
            {
                foreach (var (value, _) in block.BasicBlockValues)
                    values.Add(value);
            }
        }
        return values;
    }

    /// <summary>
    /// Returns the shared memory globals that the given values reach through
    /// their operands.
    /// </summary>
    private static HashSet<Global> GetSharedGlobals(List<Value> values)
    {
        var globals = new HashSet<Global>();
        var visited = new HashSet<Value>();
        var worklist = new Stack<Value>(values);
        while (worklist.TryPop(out var current))
        {
            if (!visited.Add(current) || current is Method)
                continue;
            if (current is Global { AddressSpace: MemoryAddressSpace.Shared } global)
                globals.Add(global);
            foreach (var operand in current.Values)
                worklist.Push(operand);
        }
        return globals;
    }

    [Fact]
    public void GroupReduce_EndsWithBarrierAfterItsLastSharedRead()
    {
        var values = LowerKernel(
            nameof(RegressionKernels.GroupReduceKernel),
            CPUAcceleratorCapabilities.Default);
        int lastRead = values.FindLastIndex(
            value => value is Load load && UsesSharedMemory(load.Source));
        Assert.True(lastRead >= 0, "expected a load of shared memory");
        Assert.Contains(
            values.GetRange(lastRead + 1, values.Count - lastRead - 1),
            value => value is Barrier { Kind: BarrierKind.GroupLevel });
    }

    /// <summary>
    /// A group reduction has 3 group barriers: after the init of the per-warp
    /// slots, after the stores of the per-warp results, and after the loads of
    /// the per-warp results. A group all-reduce and a group scan, and a predicate
    /// barrier on Metal, which is a group all-reduce, have no barrier after their
    /// last load: after the init, after the stores of the per-warp results and
    /// after the first warp published its results.
    /// </summary>
    [Theory]
    [InlineData(nameof(RegressionKernels.GroupReduceKernel), "Cuda", 3)]
    [InlineData(nameof(RegressionKernels.GroupReduceKernel), "ROCm", 3)]
    [InlineData(nameof(RegressionKernels.GroupReduceKernel), "Metal", 3)]
    [InlineData(nameof(RegressionKernels.GroupAllReduceKernel), "Cuda", 3)]
    [InlineData(nameof(RegressionKernels.GroupAllReduceKernel), "ROCm", 3)]
    [InlineData(nameof(RegressionKernels.GroupAllReduceKernel), "Metal", 3)]
    [InlineData(nameof(RegressionKernels.GroupInclusiveScanKernel), "Cuda", 3)]
    [InlineData(nameof(RegressionKernels.GroupInclusiveScanKernel), "ROCm", 3)]
    [InlineData(nameof(RegressionKernels.GroupInclusiveScanKernel), "Metal", 3)]
    [InlineData(nameof(RegressionKernels.GroupExclusiveScanKernel), "Cuda", 3)]
    [InlineData(nameof(RegressionKernels.GroupExclusiveScanKernel), "ROCm", 3)]
    [InlineData(nameof(RegressionKernels.GroupExclusiveScanKernel), "Metal", 3)]
    [InlineData(nameof(RegressionKernels.GroupBarrierPopCountKernel), "Metal", 3)]
    [InlineData(nameof(RegressionKernels.GroupRadixSortKernel), "Cuda", 49)]
    [InlineData(nameof(RegressionKernels.GroupRadixSortKernel), "ROCm", 49)]
    [InlineData(nameof(RegressionKernels.GroupRadixSortKernel), "Metal", 49)]
    public void GroupCollective_HasGroupBarriers(
        string kernelName,
        string backend,
        int barriers)
    {
        var values = LowerKernel(kernelName, GetBackendCapabilities(backend));
        Assert.Equal(
            barriers,
            values.Count(value => value is Barrier { Kind: BarrierKind.GroupLevel }));
        Assert.DoesNotContain(values, value => value is PredicateBarrier);
    }

    /// <summary>
    /// In an explicitly grouped launch, every thread of a group reaches the
    /// collective and every warp stores its per-warp slot, so the init of the
    /// slots and its barrier are left out, here and in a radix sort, which then
    /// has 3 barriers per 2-bit digit.
    /// </summary>
    [Theory]
    [InlineData(nameof(RegressionKernels.GroupReduceKernel), 2)]
    [InlineData(nameof(RegressionKernels.GroupAllReduceKernel), 2)]
    [InlineData(nameof(RegressionKernels.GroupInclusiveScanKernel), 2)]
    [InlineData(nameof(RegressionKernels.GroupExclusiveScanKernel), 2)]
    [InlineData(nameof(RegressionKernels.GroupBarrierPopCountKernel), 2)]
    [InlineData(nameof(RegressionKernels.GroupRadixSortKernel), 48)]
    public void GroupCollective_GroupedLaunch_HasNoInitBarrier(
        string kernelName,
        int barriers)
    {
        var values = LowerKernel(
            kernelName,
            new MetalAcceleratorCapabilities(),
            groupedLaunch: true);
        Assert.Equal(
            barriers,
            values.Count(value => value is Barrier { Kind: BarrierKind.GroupLevel }));
    }

    /// <summary>
    /// In an explicitly grouped launch, the warps of the threads that return
    /// before a collective, or that a branch whose condition differs between
    /// the threads of a group leads around it, store no per-warp slot, so the
    /// collective keeps the init of its slots and its barrier: one barrier more
    /// than <see cref="GroupCollective_GroupedLaunch_HasNoInitBarrier"/>.
    /// Branches whose condition is the same for all threads of a group, such as
    /// on a parameter of the kernel, the grid index of a <c>KernelIndex</c> or
    /// a loop of a fixed trip count, and
    /// divergent branches after the collective keep the init-free form.
    /// </summary>
    [Theory]
    [InlineData(nameof(RegressionKernels.GroupReduceEarlyReturnKernel), 3)]
    [InlineData(nameof(RegressionKernels.GroupAllReduceEarlyReturnKernel), 3)]
    [InlineData(nameof(RegressionKernels.GroupInclusiveScanEarlyReturnKernel), 3)]
    [InlineData(nameof(RegressionKernels.GroupBarrierPopCountEarlyReturnKernel), 3)]
    [InlineData(nameof(RegressionKernels.GroupRadixSortEarlyReturnKernel), 49)]
    [InlineData(nameof(RegressionKernels.GroupAllReduceInBranchKernel), 3)]
    [InlineData(nameof(RegressionKernels.GroupAllReduceDivergentLoopKernel), 3)]
    [InlineData(nameof(RegressionKernels.GroupAllReduceReturnInLoopKernel), 3)]
    [InlineData(nameof(RegressionKernels.GroupAllReduceUniformReturnKernel), 2)]
    [InlineData(nameof(RegressionKernels.GroupAllReduceGridIndexReturnKernel), 2)]
    [InlineData(nameof(RegressionKernels.GroupAllReduceGroupIndexReturnKernel), 3)]
    [InlineData(nameof(RegressionKernels.GroupAllReduceDivergentStoreKernel), 2)]
    [InlineData(nameof(RegressionKernels.GroupAllReduceUniformLoopKernel), 2)]
    public void GroupCollective_GroupedLaunch_KeepsInitIfThreadsSkipIt(
        string kernelName,
        int barriers)
    {
        var values = LowerKernel(
            kernelName,
            new MetalAcceleratorCapabilities(),
            groupedLaunch: true,
            ssa: true);
        Assert.Equal(
            barriers,
            values.Count(value => value is Barrier { Kind: BarrierKind.GroupLevel }));
    }

    /// <summary>
    /// On a target with an exact group thread count, such as Metal, every
    /// thread that the group thread count counts reaches the collective in an
    /// implicitly grouped launch too, so the init of the slots and its barrier
    /// are left out, and the group thread count, not the group dimension,
    /// bounds the warps whose slots the loads keep. Without it, an implicitly
    /// grouped launch keeps the init and reads no group thread count.
    /// </summary>
    [Theory]
    [InlineData(nameof(RegressionKernels.GroupReduceKernel), 2)]
    [InlineData(nameof(RegressionKernels.GroupAllReduceKernel), 2)]
    [InlineData(nameof(RegressionKernels.GroupInclusiveScanKernel), 2)]
    [InlineData(nameof(RegressionKernels.GroupExclusiveScanKernel), 2)]
    [InlineData(nameof(RegressionKernels.GroupBarrierPopCountKernel), 2)]
    [InlineData(nameof(RegressionKernels.GroupRadixSortKernel), 48)]
    public void GroupCollective_ExactGroupThreadCount_HasNoInitBarrier(
        string kernelName,
        int barriers)
    {
        var values = LowerKernel(
            kernelName,
            new MetalAcceleratorCapabilities(),
            exactGroupThreadCount: true);
        Assert.Equal(
            barriers,
            values.Count(value => value is Barrier { Kind: BarrierKind.GroupLevel }));
        Assert.True(
            GetPureValues(values).Any(value => value is GroupThreadCountValue),
            "expected the warps to be bounded by the group thread count");

        var implicitValues = LowerKernel(kernelName, new MetalAcceleratorCapabilities());
        Assert.Equal(
            barriers + 1,
            implicitValues.Count(
                value => value is Barrier { Kind: BarrierKind.GroupLevel }));
        Assert.DoesNotContain(
            GetPureValues(implicitValues),
            value => value is GroupThreadCountValue);
    }

    /// <summary>
    /// Returns the values that the given values reach through their operands
    /// within their method.
    /// </summary>
    private static HashSet<Value> GetPureValues(List<Value> values)
    {
        var visited = new HashSet<Value>();
        var worklist = new Stack<Value>(values);
        while (worklist.TryPop(out var current))
        {
            if (current is Method || !visited.Add(current))
                continue;
            foreach (var operand in current.Values)
                worklist.Push(operand);
        }
        return visited;
    }

    /// <summary>
    /// A group broadcast on Metal, CUDA and ROCm stores the value of the origin
    /// thread to one of two slots, without a shuffle in every warp, and keeps
    /// its two group barriers: after the store, and after the load, before the
    /// next call from the same call site stores again.
    /// </summary>
    [Theory]
    [InlineData("Cuda")]
    [InlineData("ROCm")]
    [InlineData("Metal")]
    public void GroupBroadcast_StoresOnlyTheValueOfTheOrigin(string backend)
    {
        var values = LowerKernel(
            nameof(RegressionKernels.GroupBroadcastKernel),
            GetBackendCapabilities(backend));
        Assert.Equal(
            2,
            values.Count(value => value is Barrier { Kind: BarrierKind.GroupLevel }));
        Assert.DoesNotContain(values, value => value is Shuffle or Broadcast);
        var shared = GetSharedGlobals(values);
        Assert.Equal(2, Assert.Single(shared).ArrayLength?.Int32Value);
    }

    /// <summary>
    /// If every group is one warp, as on the CPU, a group reduction, all-reduce
    /// and scan are the warp collective and one group barrier, and use no shared
    /// memory; a group radix sort moves the elements through shared memory with
    /// one group barrier per 2-bit digit and no per-warp slots.
    /// </summary>
    [Theory]
    [InlineData(nameof(RegressionKernels.GroupReduceKernel), 1)]
    [InlineData(nameof(RegressionKernels.GroupAllReduceKernel), 1)]
    [InlineData(nameof(RegressionKernels.GroupInclusiveScanKernel), 1)]
    [InlineData(nameof(RegressionKernels.GroupExclusiveScanKernel), 1)]
    [InlineData(nameof(RegressionKernels.GroupRadixSortKernel), 16)]
    public void GroupCollective_SingleWarpGroups_LowersToWarpCollective(
        string kernelName,
        int barriers)
    {
        var values = LowerKernel(
            kernelName,
            CPUAcceleratorCapabilities.Default,
            warpSize: 8,
            maxNumThreadsPerGroup: 8);
        Assert.Equal(
            barriers,
            values.Count(value => value is Barrier { Kind: BarrierKind.GroupLevel }));
        Assert.Contains(values, value => value is WarpReduce or WarpScan);
        var shared = GetSharedGlobals(values);
        if (kernelName == nameof(RegressionKernels.GroupRadixSortKernel))
            Assert.Equal(GlobalArrayScale.GroupThreads, Assert.Single(shared).ArrayScale);
        else
            Assert.Empty(shared);
    }

    /// <summary>
    /// Returns the capabilities of a GPU target of the given name.
    /// </summary>
    private static AcceleratorCapabilities GetGpuCapabilities(string target) =>
        target switch
        {
            "Cuda" => CudaAcceleratorCapabilities.FromArchitecture(
                new AcceleratorArchitecture(7, 0)),
            "Metal" => new MetalAcceleratorCapabilities(),
            "Rocm64" => ROCmAcceleratorCapabilities.FromArchitectureString("gfx90a"),
            "Intel16" or "Amd64" => new CLAcceleratorCapabilities(),
            _ => ROCmAcceleratorCapabilities.FromArchitectureString("gfx1030"),
        };

    /// <summary>
    /// The GPU targets with groups of one warp: CUDA and Metal with 32 lanes,
    /// ROCm with wavefronts of 64 and 32 lanes, and the Intel and AMD OpenCL
    /// targets with sub-groups of 16 and 64 work-items.
    /// </summary>
    private static readonly (string Name, int WarpSize)[] GpuSingleWarpTargets =
    [
        ("Cuda", 32),
        ("Metal", 32),
        ("Rocm64", 64),
        ("Rocm32", 32),
        ("Intel16", 16),
        ("Amd64", 64),
    ];

    public static TheoryData<string, string, int> GpuSingleWarpCases()
    {
        var data = new TheoryData<string, string, int>();
        foreach (var (target, warpSize) in GpuSingleWarpTargets)
        {
            data.Add(nameof(RegressionKernels.GroupReduceKernel), target, warpSize);
            data.Add(nameof(RegressionKernels.GroupAllReduceKernel), target, warpSize);
            data.Add(
                nameof(RegressionKernels.GroupInclusiveScanKernel),
                target,
                warpSize);
            data.Add(
                nameof(RegressionKernels.GroupExclusiveScanKernel),
                target,
                warpSize);
            data.Add(nameof(RegressionKernels.GroupRadixSortKernel), target, warpSize);
        }
        // Predicate barriers are lowered on Metal only
        data.Add(nameof(RegressionKernels.GroupBarrierPopCountKernel), "Metal", 32);
        return data;
    }

    /// <summary>
    /// If every group of a GPU target is one warp, as in the single-warp variants
    /// of kernels, a group reduction, all-reduce and scan are the warp collective
    /// without a barrier, a predicate barrier on Metal is the warp collective and
    /// one group barrier, and they use no shared memory. The lanes of a GPU warp
    /// do not run in lockstep, so a group radix sort has a group barrier before
    /// the scatter of every 2-bit digit, which orders it after the read-backs of
    /// the previous digit or call, in addition to the barrier after every
    /// scatter: 32 barriers for a 32-bit key.
    /// </summary>
    [Theory]
    [MemberData(nameof(GpuSingleWarpCases))]
    public void GroupCollective_GpuSingleWarpSpec_LowersToWarpCollective(
        string kernelName,
        string target,
        int warpSize)
    {
        var values = LowerKernel(
            kernelName,
            GetGpuCapabilities(target),
            warpSize: warpSize,
            maxNumThreadsPerGroup: warpSize,
            groupedLaunch: true);
        bool radixSort = kernelName == nameof(RegressionKernels.GroupRadixSortKernel);
        int barriers = kernelName switch
        {
            nameof(RegressionKernels.GroupRadixSortKernel) => 32,
            nameof(RegressionKernels.GroupBarrierPopCountKernel) => 1,
            _ => 0,
        };
        Assert.Equal(
            barriers,
            values.Count(value => value is Barrier { Kind: BarrierKind.GroupLevel }));
        Assert.Contains(values, value => value is WarpReduce or WarpScan);
        Assert.DoesNotContain(
            values,
            value => value is GroupReduce or GroupScan or PredicateBarrier);
        var shared = GetSharedGlobals(values);
        if (radixSort)
            Assert.Equal(GlobalArrayScale.GroupThreads, Assert.Single(shared).ArrayScale);
        else
            Assert.Empty(shared);
    }

    public static TheoryData<string, int> GpuSingleWarpTargetCases()
    {
        var data = new TheoryData<string, int>();
        foreach (var (target, warpSize) in GpuSingleWarpTargets)
            data.Add(target, warpSize);
        return data;
    }

    /// <summary>
    /// If every group of a GPU target is one warp, as in the single-warp variants
    /// of kernels, a group broadcast is a warp broadcast from the lane of the
    /// origin, without shared memory and barriers.
    /// </summary>
    [Theory]
    [MemberData(nameof(GpuSingleWarpTargetCases))]
    public void GroupBroadcast_GpuSingleWarpSpec_IsWarpBroadcast(
        string target,
        int warpSize)
    {
        var values = LowerKernel(
            nameof(RegressionKernels.GroupBroadcastKernel),
            GetGpuCapabilities(target),
            warpSize: warpSize,
            maxNumThreadsPerGroup: warpSize,
            groupedLaunch: true);
        Assert.DoesNotContain(values, value => value is Barrier);
        Assert.Equal(
            BroadcastKind.WarpLevel,
            Assert.IsType<Broadcast>(
                Assert.Single(values, value => value is Broadcast)).Kind);
        Assert.Empty(GetSharedGlobals(values));
    }

    /// <summary>
    /// The groups of the CPU are one warp as well, but the CPU emits its group
    /// broadcasts natively: they stay group broadcasts.
    /// </summary>
    [Fact]
    public void GroupBroadcast_CpuSingleWarpGroups_StaysGroupBroadcast()
    {
        var values = LowerKernel(
            nameof(RegressionKernels.GroupBroadcastKernel),
            CPUAcceleratorCapabilities.Default,
            warpSize: 8,
            maxNumThreadsPerGroup: 8);
        Assert.Equal(
            BroadcastKind.GroupLevel,
            Assert.IsType<Broadcast>(
                Assert.Single(values, value => value is Broadcast)).Kind);
        Assert.Empty(GetSharedGlobals(values));
    }

    /// <summary>
    /// Only the SIMD lanes of the CPU run in lockstep; the lanes of the warps of
    /// every GPU accelerator are scheduled independently.
    /// </summary>
    [Fact]
    public void LockstepWarps_OnlyOnTheCpu()
    {
        static bool IsLockstep(AcceleratorCapabilities capabilities) =>
            new ArchitectureSpecification(
                capabilities,
                32,
                new AcceleratorArchitecture(0, 0),
                SupportsViews: false,
                32).LockstepWarps;

        Assert.True(IsLockstep(CPUAcceleratorCapabilities.Default));
        foreach (var (target, _) in GpuSingleWarpTargets)
            Assert.False(IsLockstep(GetGpuCapabilities(target)), target);
        Assert.False(IsLockstep(new CLAcceleratorCapabilities()));
    }
}
