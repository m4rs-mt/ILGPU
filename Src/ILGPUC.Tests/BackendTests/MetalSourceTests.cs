// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MetalSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Metal;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System;
using System.CommandLine;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that the Metal backend rejects what Metal cannot express with a
/// clear compile-time error instead of emitting invalid source, that it
/// selects precise or fast math and fusion as requested and that it keeps
/// thread storage away from address 0.
/// </summary>
public sealed class MetalSourceTests
{
    /// <summary>
    /// Computes in double precision on float buffers.
    /// </summary>
    internal static void DoubleArithmeticKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data)
    {
        double value = data[index];
        data[index] = (float)(value * 0.5 + 1.0);
    }

    /// <summary>
    /// Metal has no 64-bit floats.
    /// </summary>
    [Fact]
    public void Double_ReportsError()
    {
        var kernel = typeof(MetalSourceTests)
            .GetMethod(
                nameof(DoubleArithmeticKernel),
                BindingFlags.NonPublic | BindingFlags.Static)!;
        using var helper = new CompilationHelper(BackendType.Metal);

        var exception = Assert.ThrowsAny<Exception>(
            () => helper.GenerateBackendCode(kernel, BackendType.Metal));
        Assert.Contains("64-bit floating-point", Flatten(exception));
    }

    /// <summary>
    /// Metal has no 64-bit atomics.
    /// </summary>
    [Fact]
    public void Int64Atomics_ReportError()
    {
        var kernel = typeof(AtomicKernels)
            .GetMethod(nameof(AtomicKernels.AtomicInt64Kernel))!;
        using var helper = new CompilationHelper(BackendType.Metal);

        var exception = Assert.ThrowsAny<Exception>(
            () => helper.GenerateBackendCode(kernel, BackendType.Metal));
        Assert.Contains("not supported by Metal", Flatten(exception));
    }

    internal static void WarpOrKernel(
        Index1D index,
        ArrayView1D<short, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output) =>
        output[index] = Warp.BarrierOr(input[index] < 100) ? 1 : 0;

    internal static void WarpAndKernel(
        Index1D index,
        ArrayView1D<short, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output) =>
        output[index] = Warp.BarrierAnd(input[index] < 100) ? 1 : 0;

    internal static void WarpPopCountKernel(
        Index1D index,
        ArrayView1D<short, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output) =>
        output[index] = Warp.BarrierPopCount(input[index] < 100);

    internal static void GroupOrKernel(
        Index1D index,
        ArrayView1D<short, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output) =>
        output[index] = ILGPU.Group.BarrierOr(input[index] < 100) ? 1 : 0;

    internal static void GroupAndKernel(
        Index1D index,
        ArrayView1D<short, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output) =>
        output[index] = ILGPU.Group.BarrierAnd(input[index] < 100) ? 1 : 0;

    internal static void GroupPopCountKernel(
        Index1D index,
        ArrayView1D<short, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output) =>
        output[index] = ILGPU.Group.BarrierPopCount(input[index] < 100);

    /// <summary>
    /// Apple's GPU compiler evaluates simd_any, simd_all and simd_ballot wrongly
    /// when the predicate compares a signed 8-bit or 16-bit value with a
    /// constant, so warp votes are emitted as SIMD-group reductions of 0 or 1,
    /// and group votes, which are lowered to group reductions, use no native
    /// vote either.
    /// </summary>
    [Theory]
    [InlineData(nameof(WarpOrKernel), @"simd_max\(\(.+\) \? 1u : 0u\) != 0u")]
    [InlineData(nameof(WarpAndKernel), @"simd_min\(\(.+\) \? 1u : 0u\) != 0u")]
    [InlineData(nameof(WarpPopCountKernel), @"\(int\)simd_sum\(\(.+\) \? 1u : 0u\)")]
    [InlineData(nameof(GroupOrKernel), null)]
    [InlineData(nameof(GroupAndKernel), null)]
    [InlineData(nameof(GroupPopCountKernel), null)]
    public void PredicateBarrier_EmitsReductions(string kernelName, string? vote)
    {
        var kernel = typeof(MetalSourceTests)
            .GetMethod(kernelName, BindingFlags.NonPublic | BindingFlags.Static)!;
        using var helper = new CompilationHelper(BackendType.Metal);
        var source = helper.GenerateBackendCode(kernel, BackendType.Metal)
            .SourceCode;

        if (vote is not null)
            Assert.Matches(@"simdgroup_barrier\([^;]*\), " + vote + @"\)", source);
        Assert.DoesNotMatch(@"\bsimd_(any|all|ballot|vote)\b", source);
    }

    /// <summary>
    /// Interlocked.Read is a 64-bit atomic, which Metal does not have.
    /// </summary>
    [Fact]
    public void InterlockedRead_ReportsError()
    {
        var kernel = typeof(InterlockedKernels)
            .GetMethod(nameof(InterlockedKernels.InterlockedReadKernel))!;
        using var helper = new CompilationHelper(BackendType.Metal);

        var exception = Assert.ThrowsAny<Exception>(
            () => helper.GenerateBackendCode(kernel, BackendType.Metal));
        Assert.Contains(
            "Atomic compare-exchange on 64-bit type Int64 is not supported by Metal",
            Flatten(exception));
    }

    /// <summary>
    /// Metal cannot pass buffers of pointers: views of pointers are passed as
    /// byte pointers and converted in the kernel prologue.
    /// </summary>
    [Fact]
    public void PointerViewArguments_PassBytePointers()
    {
        var kernel = typeof(AddressSpaceKernels)
            .GetMethod(nameof(AddressSpaceKernels.PointerViewKernel))!;
        using var helper = new CompilationHelper(BackendType.Metal);
        var source = helper.GenerateBackendCode(kernel, BackendType.Metal).SourceCode;

        Assert.Matches(
            @"device char\* (\w+)_buffer \[\[buffer\(\d+\)\]\]",
            source);
        Assert.Matches(
            @"device int\* device\* (\w+) = \(device int\* device\*\)" +
            @"\1_buffer;",
            source);
        Assert.Matches(
            @"device void\* device\* (\w+) = \(device void\* device\*\)" +
            @"\1_buffer;",
            source);
    }

    /// <summary>
    /// Divides by a constant and subtracts a product in half precision.
    /// </summary>
    internal static void HalfDivisionKernel(
        Index1D index,
        ArrayView1D<Half, Stride1D.Dense> data)
    {
        data[index] = data[index] / (Half)3.0f - data[index + 1] * data[index + 2];
    }

    private static readonly MethodInfo HalfDivision = typeof(MetalSourceTests)
        .GetMethod(
            nameof(HalfDivisionKernel),
            BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// Turning fusion off disables multiply-add fusion. Half values are divided
    /// by constants through the correctly rounded division helper unless a fast
    /// math mode is requested, independent of the fusion mode.
    /// </summary>
    [Theory]
    [InlineData(FusedMultiplyAddMode.Fast, MathMode.Default, true)]
    [InlineData(FusedMultiplyAddMode.Fast, MathMode.Fast, false)]
    [InlineData(FusedMultiplyAddMode.Off, MathMode.Default, true)]
    [InlineData(FusedMultiplyAddMode.Off, MathMode.Fast, false)]
    [InlineData(FusedMultiplyAddMode.Fast, MathMode.Fast32BitOnly, false)]
    public void HalfDivision_EmitsPreciseMath(
        FusedMultiplyAddMode fusedMultiplyAdd,
        MathMode mathMode,
        bool precise)
    {
        using var helper = new CompilationHelper(BackendType.Metal);
        var source = helper.GenerateBackendCode(
            HalfDivision,
            BackendType.Metal,
            new CompilationProperties(
                MathMode: mathMode,
                FusedMultiplyAddMode: fusedMultiplyAdd)).SourceCode;

        Assert.Equal(
            fusedMultiplyAdd == FusedMultiplyAddMode.Off,
            source.Contains("#pragma STDC FP_CONTRACT OFF"));
        // The source header always defines the helper
        Assert.Equal(precise ? 2 : 1, source.Split("ilgpu_div_half(").Length - 1);
        Assert.Equal(
            precise,
            source.Contains("as_type<float>(0x3EAAAAABu)"));
    }

    /// <summary>
    /// The Metal compiler runs with fast math disabled unless a fast math mode
    /// is requested, and so does the runtime compilation of embedded source.
    /// Turning fusion off disables it in the Metal compiler as well.
    /// </summary>
    [Theory]
    [InlineData(MathMode.Default, FusedMultiplyAddMode.Fast, "-fno-fast-math", false)]
    [InlineData(
        MathMode.Default,
        FusedMultiplyAddMode.Off,
        "-fno-fast-math -ffp-contract=off",
        false)]
    [InlineData(MathMode.Fast, FusedMultiplyAddMode.Fast, "-ffast-math", true)]
    [InlineData(
        MathMode.Fast,
        FusedMultiplyAddMode.Off,
        "-ffast-math -ffp-contract=off",
        true)]
    [InlineData(MathMode.Fast32BitOnly, FusedMultiplyAddMode.Fast, "-ffast-math", true)]
    public async Task MathMode_SelectsCompileOptions(
        MathMode mathMode,
        FusedMultiplyAddMode fusedMultiplyAdd,
        string flags,
        bool fastMath)
    {
        var properties = new CompilationProperties(
            MathMode: mathMode,
            FusedMultiplyAddMode: fusedMultiplyAdd);
        using var helper = new CompilationHelper(BackendType.Metal);
        var source = helper.GenerateBackendCode(
            HalfDivision,
            BackendType.Metal,
            properties);

        var manager = new RecordingCompilerManager();
        var backend = CompilationHelper.CreateBackend(BackendType.Metal);
        await backend.CompileSourceAsync(source, manager, properties);
        Assert.Equal(flags, manager.Request?.ExtraFlags);

        var (_, wrapper) = helper.GenerateLauncher(
            HalfDivision,
            BackendType.Metal,
            props: properties);
        Assert.Equal(fastMath, wrapper.Contains("fastMath: true"));
    }

    private static readonly MethodInfo LocalStorage =
        LocalStorageKernels.Get(nameof(LocalStorageKernels.LocalStorageKernel));

    /// <summary>
    /// Some Metal devices place the first thread-private object of a kernel at
    /// address 0, where a local array or local compares equal to null. Local
    /// arrays and allocations start one element into a longer array instead,
    /// unless null-safe locals are turned off, which the compiled kernel then
    /// tells the runtime.
    /// </summary>
    [Theory]
    [InlineData(OptimizationLevel.O0, true)]
    [InlineData(OptimizationLevel.O1, true)]
    [InlineData(OptimizationLevel.O2, true)]
    [InlineData(OptimizationLevel.O0, false)]
    [InlineData(OptimizationLevel.O2, false)]
    public void LocalStorage_StartsAfterAddressZero(
        OptimizationLevel level,
        bool nullSafeLocals)
    {
        var properties = new CompilationProperties(
            OptimizationLevel: level,
            EnableMetalNullSafeLocals: nullSafeLocals);
        using var helper = new CompilationHelper(BackendType.Metal);
        var source = helper.GenerateBackendCode(
            LocalStorage,
            BackendType.Metal,
            properties).SourceCode;

        if (nullSafeLocals)
        {
            Assert.Matches(@"thread int (\w+)_storage\[5\] = \{0\};", source);
            Assert.Matches(@"thread int\* (\w+) = \1_storage \+ 1;", source);
            Assert.Matches(@"thread (\w+) (\w+)_storage_base\[2\] = \{\};", source);
            Assert.Matches(@"thread \w+\* (\w+)_storage = \1_storage_base \+ 1;", source);
        }
        else
        {
            Assert.Matches(@"thread int \w+\[4\] = \{0\}\s*;", source);
            Assert.Matches(@"thread \w+ \w+_storage\[1\];", source);
            Assert.DoesNotContain("_storage_base", source);
            Assert.DoesNotContain(" + 1;", source);
        }

        var (_, wrapper) = helper.GenerateLauncher(
            LocalStorage,
            BackendType.Metal,
            props: properties);
        Assert.Equal(!nullSafeLocals, wrapper.Contains("nullSafeLocals: false"));
    }

    /// <summary>
    /// Null-safe locals are the default of the compilation properties and of the
    /// command line, which turns them off with false.
    /// </summary>
    [Theory]
    [InlineData(new string[0], true)]
    [InlineData(new[] { "--metal-null-safe-locals" }, true)]
    [InlineData(new[] { "--metal-null-safe-locals", "false" }, false)]
    [InlineData(new[] { "--metal-null-safe-locals=false" }, false)]
    public void CommandLine_SelectsNullSafeLocals(string[] args, bool expected)
    {
        Assert.True(new CompilationProperties().EnableMetalNullSafeLocals);

        var command = new Command("compile");
        var options = new Program.CompilationPropertiesOptions(command);
        var result = command.Parse(args);

        Assert.Empty(result.Errors);
        Assert.Equal(
            expected,
            options.GetProperties(result).EnableMetalNullSafeLocals);
    }

    /// <summary>
    /// The Metal runtime warns when it loads a kernel without null-safe locals
    /// on the Apple Paravirtual device of macOS virtual machines, which places
    /// the first thread-private object of a kernel at address 0.
    /// </summary>
    [Theory]
    [InlineData(false, "Apple Paravirtual device", true)]
    [InlineData(true, "Apple Paravirtual device", false)]
    [InlineData(false, "Apple M4 Max", false)]
    public void NullSafeLocals_WarnsOnParavirtualDevice(
        bool nullSafeLocals,
        string deviceName,
        bool warns)
    {
        var kernel = new MetalCompiledKernel(
            Guid.NewGuid(),
            "LocalStorageKernel",
            CompiledKernelType.Auto,
            CompiledKernelSharedMemoryMode.Static,
            MetalTargetOS.macOS,
            MetalGPUFamily.Apple7,
            nullSafeLocals: nullSafeLocals);
        var getWarning = typeof(MetalKernel).GetMethod(
            "GetNullSafeLocalsWarning",
            BindingFlags.NonPublic | BindingFlags.Static)!;

        var warning = (string?)getWarning.Invoke(null, [kernel, deviceName]);
        Assert.Equal(warns, warning is not null);
        if (warning is not null)
        {
            Assert.Contains("'LocalStorageKernel'", warning);
            Assert.Contains("--metal-null-safe-locals", warning);
        }
    }

    /// <summary>
    /// The constructor with the parameters from before device output creates a
    /// kernel without device output, and the one with all parameters still
    /// takes device output as a named argument.
    /// </summary>
    [Fact]
    public void CompiledKernel_KeepsConstructorWithoutDeviceOutput()
    {
        Assert.NotNull(typeof(MetalCompiledKernel).GetConstructor(
        [
            typeof(Guid),
            typeof(string),
            typeof(CompiledKernelType),
            typeof(CompiledKernelSharedMemoryMode),
            typeof(MetalTargetOS),
            typeof(MetalGPUFamily),
            typeof(string),
            typeof(bool),
            typeof(bool),
        ]));
        var withoutOutput = new MetalCompiledKernel(
            Guid.NewGuid(),
            "Kernel",
            CompiledKernelType.Auto,
            CompiledKernelSharedMemoryMode.Static,
            MetalTargetOS.macOS,
            MetalGPUFamily.Apple7,
            null,
            false,
            true);
        Assert.False(withoutOutput.EnableLogging);
        Assert.True(withoutOutput.NullSafeLocals);

        var withOutput = new MetalCompiledKernel(
            Guid.NewGuid(),
            "Kernel",
            CompiledKernelType.Auto,
            CompiledKernelSharedMemoryMode.Static,
            MetalTargetOS.macOS,
            MetalGPUFamily.Apple7,
            enableLogging: true);
        Assert.True(withOutput.EnableLogging);
    }

    /// <summary>
    /// Reads a byte of a pointer selected between two int locals, a byte at
    /// offset 1 of one of them and writes a byte of a second selected pointer.
    /// </summary>
    internal static unsafe void SelectedLocalBytesKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int other = 1;
        int value = data[index];
        bool even = (index & 1) == 0;
        ref int first = ref even ? ref value : ref other;
        ref int second = ref even ? ref other : ref value;
        byte low = Unsafe.As<int, byte>(ref first);
        Unsafe.As<int, byte>(ref second) = 7;
        data[index] = low + ((byte*)&value)[1] + second;
    }

    private static readonly MethodInfo SelectedLocalBytes = typeof(MetalSourceTests)
        .GetMethod(
            nameof(SelectedLocalBytesKernel),
            BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// Apple's GPU compiler crashes on byte accesses of int locals reached
    /// through selected pointers. Metal reads and writes the whole locals
    /// instead and shifts and masks the bytes out of them or into them, while
    /// other backends keep the byte accesses.
    /// </summary>
    [Theory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public void NarrowLocalAccesses_ReadAndWriteWholeLocals(OptimizationLevel level)
    {
        var properties = new CompilationProperties(OptimizationLevel: level);
        using var helper = new CompilationHelper(BackendType.Metal);
        var source = helper.GenerateBackendCode(
            SelectedLocalBytes,
            BackendType.Metal,
            properties).SourceCode;

        Assert.DoesNotContain("*(thread char*)", source);
        Assert.DoesNotContain("*((thread char*)", source);
        Assert.Matches(@"= \(char\)\*", source);
        Assert.Matches(@"= \(char\)\(\(uint\)\*[^;]* >> 8\);", source);
        Assert.Matches(
            @"= \(int\)\(\(\(uint\)\*[^;]* & 0xFFFFFF00u\) \| \(uint\)\(uchar\)7\);",
            source);

        using var cudaHelper = new CompilationHelper(BackendType.Cuda);
        var cudaSource = cudaHelper.GenerateBackendCode(
            SelectedLocalBytes,
            BackendType.Cuda,
            properties).SourceCode;
        Assert.Contains("*(signed char*)", cudaSource);
        Assert.DoesNotContain("0xFFFFFF00u", cudaSource);
    }

    /// <summary>
    /// Writes a byte at offset 3 of a long local and a byte at offset 1 of a
    /// short local, and reads the byte at offset 1 of the short local.
    /// </summary>
    internal static unsafe void WideAndShortLocalBytesKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> data)
    {
        long wide = data[index];
        short narrow = (short)index;
        ((byte*)&wide)[3] = 0x5A;
        ((byte*)&narrow)[1] = 0xA5;
        data[index] = wide + ((byte*)&narrow)[1];
    }

    private static readonly MethodInfo WideAndShortLocalBytes =
        typeof(MetalSourceTests).GetMethod(
            nameof(WideAndShortLocalBytesKernel),
            BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// The mask of a widened store keeps the other bits of the local at the
    /// width of the local: 64 bits with an "ul" suffix for long locals and 16
    /// bits for short locals, which are shifted and masked as unsigned values.
    /// </summary>
    [Theory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public void NarrowLocalAccesses_MaskLongAndShortLocals(OptimizationLevel level)
    {
        var properties = new CompilationProperties(OptimizationLevel: level);
        using var helper = new CompilationHelper(BackendType.Metal);
        var source = helper.GenerateBackendCode(
            WideAndShortLocalBytes,
            BackendType.Metal,
            properties).SourceCode;

        Assert.Matches(
            @"= \(long\)\(\(\(ulong\)\*[^;]* & 0xFFFFFFFF00FFFFFFul\) \| " +
            @"\(ulong\)\(uchar\)[^;]* << 24\);",
            source);
        Assert.Matches(
            @"= \(short\)\(\(\(ushort\)\*[^;]* & 0x00FFu\) \| " +
            @"\(ushort\)\(uchar\)[^;]* << 8\);",
            source);
        Assert.Matches(@"= \(char\)\(\(ushort\)\*[^;]* >> 8\);", source);
    }

    /// <summary>
    /// Writes a byte of an int local through a pointer that is moved from one
    /// local to another in a loop, whose number of iterations is not known.
    /// </summary>
    internal static unsafe void LoopLocalBytesKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int first = data[index];
        int second = first + 1;
        int* current = &first;
        int count = (data[index] & 3) + 1;
        for (int i = 0; i < count; ++i)
        {
            *(byte*)current = (byte)(0x10 * i);
            current = &second;
        }
        data[index] = first + second;
    }

    private static readonly MethodInfo LoopLocalBytes = typeof(MetalSourceTests)
        .GetMethod(
            nameof(LoopLocalBytesKernel),
            BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// The read-modify-write of a widened byte store through a pointer that
    /// is moved in a loop writes its whole local through a volatile pointer,
    /// like the stores to local memory of other pointers based on phis, which
    /// the Apple compiler would drop when it unrolls the loop.
    /// </summary>
    [Theory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public void NarrowLocalAccesses_StoreThroughMovedPointersVolatile(
        OptimizationLevel level)
    {
        var properties = new CompilationProperties(OptimizationLevel: level);
        using var helper = new CompilationHelper(BackendType.Metal);
        var source = helper.GenerateBackendCode(
            LoopLocalBytes,
            BackendType.Metal,
            properties).SourceCode;

        Assert.Matches(
            @"\*\(volatile thread int\*\)[^;]* = \(int\)\(\(\(uint\)\*[^;]* & " +
            @"0xFFFFFF00u\) \| \(uint\)\(uchar\)",
            source);

        using var cudaHelper = new CompilationHelper(BackendType.Cuda);
        var cudaSource = cudaHelper.GenerateBackendCode(
            LoopLocalBytes,
            BackendType.Cuda,
            properties).SourceCode;
        Assert.DoesNotContain("0xFFFFFF00u", cudaSource);
    }

    /// <summary>
    /// Writes and reads a byte of an element of a local array.
    /// </summary>
    internal static void LocalArrayBytesKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int[] values = new int[3];
        values[0] = data[index];
        Unsafe.As<int, byte>(ref values[index % 3]) = 7;
        data[index] = values[0] + Unsafe.As<int, byte>(ref values[1]);
    }

    private static readonly MethodInfo LocalArrayBytes = typeof(MetalSourceTests)
        .GetMethod(
            nameof(LocalArrayBytesKernel),
            BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// Local arrays are lowered to globals, which Metal does not trace back to
    /// integer locals, so byte accesses of their elements stay narrow.
    /// </summary>
    [Theory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public void NarrowArrayAccesses_KeepNarrowAccesses(OptimizationLevel level)
    {
        var properties = new CompilationProperties(OptimizationLevel: level);
        using var helper = new CompilationHelper(BackendType.Metal);
        var source = helper.GenerateBackendCode(
            LocalArrayBytes,
            BackendType.Metal,
            properties).SourceCode;

        Assert.Matches(@"\*\((volatile )?thread char\*\)", source);
        Assert.DoesNotContain("0xFFFFFF00u", source);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static unsafe void SetLowByte(int* pointer, byte value) =>
        *(byte*)pointer = value;

    /// <summary>
    /// Writes a byte through an int pointer parameter of a helper that is not
    /// inlined, passed a pointer to an odd byte of a long local.
    /// </summary>
    internal static unsafe void HelperParameterByteKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> data)
    {
        long value = data[index];
        SetLowByte((int*)((byte*)&value + 6), 0x5A);
        data[index] = value;
    }

    private static readonly MethodInfo HelperParameterByte = typeof(MetalSourceTests)
        .GetMethod(
            nameof(HelperParameterByteKernel),
            BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// A helper cannot see what its pointer parameters point to, such as an
    /// int pointer to the last two bytes of a long local, so Metal keeps the
    /// byte store through the parameter instead of writing a whole int.
    /// </summary>
    [Theory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public void NarrowParameterAccesses_KeepNarrowAccesses(OptimizationLevel level)
    {
        var properties = new CompilationProperties(OptimizationLevel: level);
        using var helper = new CompilationHelper(BackendType.Metal);
        var source = helper.GenerateBackendCode(
            HelperParameterByte,
            BackendType.Metal,
            properties).SourceCode;

        Assert.Matches(
            @"\*\((volatile )?thread char\*\)\(thread char\*\)\w+ = \w+;",
            source);
        Assert.DoesNotContain("0xFFFFFF00u", source);
    }

    /// <summary>
    /// metal::min and metal::max of uchar and ushort operands return uchar and
    /// ushort, while the backend stores byte and ushort values in char and
    /// short variables. The results are cast back to these types, so that a
    /// conversion to sbyte or short extends their sign: (sbyte)Math.Max(10,
    /// 200) is -56, not 200.
    /// </summary>
    [Fact]
    public void SmallUnsignedMinMax_IsCastToTheStorageType()
    {
        var kernel = typeof(BinaryIntOpKernels)
            .GetMethod(nameof(BinaryIntOpKernels.SmallUnsignedMinMaxSignedKernel))!;
        using var helper = new CompilationHelper(BackendType.Metal);
        var source = helper.GenerateBackendCode(kernel, BackendType.Metal).SourceCode;

        Assert.Equal(
            2,
            Regex.Matches(
                source,
                @"\(char\)metal::(min|max)\(\(uchar\)\(tmp_\d+\), " +
                @"\(uchar\)\(tmp_\d+\)\)").Count);
        Assert.Equal(
            2,
            Regex.Matches(
                source,
                @"\(short\)metal::(min|max)\(\(ushort\)\(tmp_\d+\), " +
                @"\(ushort\)\(tmp_\d+\)\)").Count);
    }

    private static string Flatten(Exception exception)
    {
        var message = string.Empty;
        for (Exception? current = exception; current is not null;
            current = current.InnerException)
        {
            message += current.Message + Environment.NewLine;
        }
        return message;
    }
}
