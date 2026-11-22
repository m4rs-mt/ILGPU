// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelLoadingExecutionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Compilers;
using ILGPUC.Tests.Framework;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.ExecutionTests;

/// <summary>
/// Pins when and for which accelerator compiled kernels are loaded: every
/// accelerator launches the kernels it loaded itself, loads them at their first
/// launch unless the context loads them eagerly, and keeps the reason of a kernel
/// it cannot load.
/// </summary>
public abstract class KernelLoadingExecutionTests : ExecutionTestBase
{
    protected KernelLoadingExecutionTests(
        ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    /// <summary>
    /// Launches on an accelerator still run after another accelerator of the same
    /// device that loaded the same kernel was disposed.
    /// </summary>
    [SkippableFact]
    public async Task DisposedAccelerator_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/KernelLoading/DisposedAccelerator.cs",
            ["Kernels.ScaleKernel"],
            [
                "first 0 3 6 9",
                "second 0 3 6 9",
                "first after dispose 0 3 6 9",
                "third 0 3 6 9",
                "third after dispose 0 3 6 9",
            ]);
    }

    /// <summary>
    /// By default accelerators load each kernel at its first launch; LoadKernels and
    /// the eager mode load all registered kernels.
    /// </summary>
    [SkippableFact]
    public async Task LoadingModes_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/KernelLoading/LoadingModes.cs",
            ["Kernels.ScaleKernel", "Kernels.OffsetKernel"],
            [
                "mode Lazy",
                "created ScaleKernel NotLoaded OffsetKernel NotLoaded",
                "scale 0 3 6 9",
                "launched ScaleKernel Loaded OffsetKernel NotLoaded",
                "report 2 all loaded True",
                "loaded ScaleKernel Loaded OffsetKernel Loaded",
                "mode Eager",
                "created ScaleKernel Loaded OffsetKernel Loaded",
                "scale 0 3 6 9",
                "offset 5 6 7 8",
            ]);
    }

    /// <summary>
    /// An eagerly loading accelerator is created although a registered kernel cannot
    /// be loaded, keeps the reason and runs the other kernels; EnsureAllLoaded
    /// reports the kernel that is not loaded.
    /// </summary>
    [SkippableFact]
    public async Task FailingKernels_ProducesCorrectOutput()
    {
        Skip.If(
            Backend is not (BackendType.CPU or BackendType.Metal),
            "Registers kernels for the CPU and Metal accelerators");
        var (status, exception) = Backend == BackendType.CPU
            ? ("BrokenKernel Incompatible the device lacks a feature of the kernel",
                "CapabilityNotSupportedException")
            : ("BrokenKernel Failed Failed to compile Metal library", "MetalException");
        await VerifyProgramOutputAsync(
            "TestPrograms/KernelLoading/FailingKernels.cs",
            ["Kernels.ScaleKernel"],
            [
                "created",
                status,
                "Kernels.ScaleKernel Loaded",
                "scale 0 3 6 9",
                "report 2 not loaded 1",
                $"ensure 1 BrokenKernel {exception}",
                "message True",
            ]);
    }

    /// <summary>
    /// Threads that launch a kernel first at the same time all run it.
    /// </summary>
    [SkippableFact]
    public async Task ParallelFirstLaunch_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/KernelLoading/ParallelFirstLaunch.cs",
            ["Kernels.ScaleKernel"],
            ["before NotLoaded", "threads 8 correct 8", "after Loaded"]);
    }

    /// <summary>
    /// Explicitly grouped kernels with group collectives run their single-warp
    /// variants on CUDA, ROCm, Metal and OpenCL (the Intel target, with
    /// sub-groups of 16) for groups of at most one warp, which the accelerator
    /// loads at the first such launch, or when it is created if it loads kernels
    /// eagerly, and the kernels themselves for larger groups. Both give the
    /// results of the host. The CPU has no variants. The OpenCL expectations hold for
    /// the Intel target, which the test framework compiles OpenCL kernels for, so
    /// the test is skipped on OpenCL if another target is mapped.
    /// </summary>
    [SkippableFact]
    public async Task GroupCollectivesSingleWarpVariant_ProducesCorrectOutput()
    {
        Skip.If(
            Backend == BackendType.OpenCL &&
            Availability.MapToTarget(Backend) != CompilationTarget.OpenCLIntel,
            "The expected variants are those of sub-groups of 16 (Intel target).");
        bool variants = Backend != BackendType.CPU;
        static string Group(int size) =>
            $"group {size}: all 0 min 0 reduce 0 inclusive 0 exclusive 0 " +
            "popcount 0 sort 0 sortf 0 broadcast 0 broadcastl 0";
        await VerifyProgramOutputAsync(
            "TestPrograms/SingleWarpVariant/GroupCollectivesSingleWarpVariant.cs",
            [
                "Kernels.AllReduceAddKernel",
                "Kernels.AllReduceMinKernel",
                "Kernels.ReduceKernel",
                "Kernels.InclusiveScanKernel",
                "Kernels.ExclusiveScanKernel",
                "Kernels.PopCountKernel",
                "Kernels.RadixSortIntKernel",
                "Kernels.RadixSortFloatKernel",
                "Kernels.BroadcastKernel",
                "Kernels.BroadcastTypesKernel",
            ],
            [
                Group(64),
                $"after 64 {(variants ? "NotLoaded" : "none")}",
                Group(32),
                // OpenCL sub-groups have 16 work-items
                $"after 32 {(!variants ? "none" : Backend == BackendType.OpenCL
                    ? "NotLoaded" : "Loaded")}",
                .. new[] { 1, 5, 16, 31, 33, 256, 1024 }.Select(Group),
                // CUDA, ROCm and OpenCL emit predicate barriers natively
                Backend switch
                {
                    BackendType.CPU => "report optional 0 loaded 0",
                    BackendType.Metal => "report optional 10 loaded 10",
                    _ => "report optional 9 loaded 9",
                },
                $"eager {(variants ? "Loaded" : "none")}",
                Group(32),
            ]);
    }
}
