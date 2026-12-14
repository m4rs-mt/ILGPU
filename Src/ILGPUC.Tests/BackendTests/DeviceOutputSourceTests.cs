// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: DeviceOutputSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System.Text.RegularExpressions;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks the code of <c>Interop.Write</c>, <c>Interop.WriteLine</c>,
/// <c>CudaAsm.Emit</c> and <c>CudaAsm.EmitRef</c>, which every backend dropped
/// from the generated code.
/// </summary>
public sealed class DeviceOutputSourceTests
{
    /// <summary>
    /// The output of the types kernel on each backend: a bool, the signed and
    /// unsigned integers of each size, a float and native integers.
    /// </summary>
    public static TheoryData<BackendType, string> TypesOutput => new()
    {
        {
            BackendType.Cuda,
            "printf(\"%d %d %u %d %u %d %u %lld %llu %f %lld %llu\\n\", (int)(bool)"
        },
        {
            BackendType.ROCm,
            "printf(\"%d %d %u %d %u %d %u %lld %llu %f %lld %llu\\n\", (int)(bool)"
        },
        {
            BackendType.OpenCL,
            "printf(\"%d %d %u %d %u %d %u %ld %lu %f %ld %lu\\n\", (int)(bool)"
        },
        {
            BackendType.Metal,
            "os_log_default.log(\"%d %d %u %d %u %d %u %ld %lu %f %ld %lu\\n\", " +
            "(int)(bool)"
        },
        {
            BackendType.CPU,
            "global::System.Globalization.CultureInfo.InvariantCulture, " +
            "\"{0} {1} {2} {3} {4} {5} {6} {7} {8} {9} {10} {11}\\n\", " +
            "(object)(bool)"
        },
    };

    /// <summary>
    /// Every backend writes the output with the printf conversion of the
    /// managed type of each argument.
    /// </summary>
    [Theory]
    [MemberData(nameof(TypesOutput))]
    public void WriteLine_EmitsOutputOfManagedTypes(BackendType backend, string output)
    {
        var source = GenerateSource(backend, nameof(InteropKernels.WriteLineTypesKernel));
        Assert.Contains(output, source);
    }

    /// <summary>
    /// The 64-bit integer types that native integers are written as on each
    /// backend, and the cast that passes a native integer kept in a variable.
    /// </summary>
    public static TheoryData<BackendType, string, string, string> NativeIntegerTypes =>
        new()
        {
            { BackendType.Cuda, "long long", "unsigned long long", "(void*)" },
            { BackendType.ROCm, "long long", "unsigned long long", "(void*)" },
            { BackendType.OpenCL, "long", "ulong", "(global void*)" },
            { BackendType.Metal, "long", "ulong", "(device void*)" },
        };

    /// <summary>
    /// Native integers made from integers are untyped pointers in the IR. The
    /// GPU backends write them as the signed or unsigned 64-bit integers they
    /// were made from, as the CPU does, and declare variables of them as
    /// pointers.
    /// </summary>
    [Theory]
    [MemberData(nameof(NativeIntegerTypes))]
    public void WriteLine_WritesNativeIntegersAsIntegers(
        BackendType backend,
        string signedType,
        string unsignedType,
        string pointerCast)
    {
        var source = GenerateSource(
            backend,
            nameof(InteropKernels.WriteLineNativeIntegersKernel));
        var signedCast = Regex.Escape($"({signedType})");
        var unsignedCast = Regex.Escape($"({unsignedType})");
        Assert.Matches(
            $@"""%l+d %l+u %l+d\\n"", {signedCast}{signedCast}(tmp_\d+), " +
            $@"{unsignedCast}{signedCast}\1, {signedCast}{signedCast}\1\);",
            source);
        Assert.Matches(
            $@"tmp_\d+ = {Regex.Escape(pointerCast)}{signedCast}tmp_\d+;",
            source);
        Assert.DoesNotContain("nint", source);
    }

    /// <summary>
    /// The CPU writes native integers as signed or unsigned 64-bit integers.
    /// </summary>
    [Fact]
    public void WriteLine_WritesNativeIntegersAsIntegersOnCpu()
    {
        var source = GenerateSource(
            BackendType.CPU,
            nameof(InteropKernels.WriteLineNativeIntegersKernel));
        Assert.Matches(
            @"""\{0\} \{1\} \{2\}\\n"", \(object\)\(long\)_write_ptrs_\d+_0\[_si\], " +
            @"\(object\)\(ulong\)_write_ptrs_\d+_1\[_si\], " +
            @"\(object\)\(long\)_write_ptrs_\d+_2\[_si\]\)",
            source);
    }

    /// <summary>
    /// Native integers that are not made from integers in the kernel, such as
    /// elements of views, parameters, fields and addresses, are untyped pointers
    /// in the IR. The GPU backends write them as the signed or unsigned 64-bit
    /// integers of their bits, as the CPU does, not as addresses.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda, "long long", "unsigned long long", "(void*)")]
    [InlineData(BackendType.ROCm, "long long", "unsigned long long", "(void*)")]
    [InlineData(BackendType.OpenCL, "long", "ulong", "(private void*)")]
    [InlineData(BackendType.Metal, "long", "ulong", "(thread void*)")]
    public void WriteLine_WritesNativeIntegerValuesAsIntegers(
        BackendType backend,
        string signedType,
        string unsignedType,
        string addressCast)
    {
        var signedCast = Regex.Escape($"({signedType})");
        var bitsCast = Regex.Escape($"({unsignedType})");
        var source = GenerateSource(
            backend,
            nameof(InteropKernels.WriteLineNativeIntegerValuesKernel));
        Assert.Matches(
            $@"""%l+d %l+d %l+u\\n"", {signedCast}{bitsCast}\w+, " +
            $@"{signedCast}{bitsCast}\w+, {bitsCast}{bitsCast}\w+\);",
            source);
        Assert.DoesNotContain("%p", source);

        source = GenerateSource(
            backend,
            nameof(InteropKernels.WriteLineLocalAddressKernel));
        Assert.Matches(
            $@"""%l+d\\n"", {signedCast}{bitsCast}" +
            $@"{Regex.Escape(addressCast)}tmp_\d+\);",
            source);
    }

    /// <summary>
    /// The CPU writes the output of every active lane.
    /// </summary>
    [Fact]
    public void WriteLine_WritesActiveLanesOnCpu()
    {
        var source = GenerateSource(
            BackendType.CPU,
            nameof(InteropKernels.WriteLineDivergentKernel));
        Assert.Matches(
            @"for \(int _si = 0; _si < SIMDWidth; _si\+\+\)\s+if \(activeMask\[_si\]\)" +
            @"\s+global::System\.Console\.Write\(",
            source);
    }

    /// <summary>
    /// Text is escaped for C string literals and printf formats, and arguments
    /// are passed in the order of the format.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    public void Write_EscapesTextAndOrdersArguments(BackendType backend)
    {
        var source = GenerateSource(backend, nameof(InteropKernels.WriteEscapedKernel));
        Assert.Contains(
            "printf(\"100%% \\\"quoted\\\" \\\\ {braces} ?\\?/ tab\\t\");",
            source);
        // "{1} {0} {1}" refers to the element, the index and the element
        Assert.Matches(
            @"printf\(""%d %d %d\\n"", \(int\)(tmp_\d+), \(int\)param_0_index, " +
            @"\(int\)\1\);",
            source);
    }

    /// <summary>
    /// The CPU escapes text for C# string literals and composite formats.
    /// </summary>
    [Fact]
    public void Write_EscapesTextOnCpu()
    {
        var source = GenerateSource(
            BackendType.CPU,
            nameof(InteropKernels.WriteEscapedKernel));
        Assert.Contains(
            "\"100% \\\"quoted\\\" \\\\ {{braces}} ??/ tab\\t\")",
            source);
        Assert.Matches(
            @"""\{0\} \{1\} \{2\}\\n"", \(object\)\(int\)(pool\.\w+\[_si\]), " +
            @"\(object\)\(int\)laneIdx\[_si\], \(object\)\(int\)\1\)",
            source);
    }

    /// <summary>
    /// Metal writes the output through <c>os_log</c> and needs the logging
    /// header, the logging compiler flag and, for source compiled at runtime,
    /// logging in the compile options. Kernels without output need none of it.
    /// </summary>
    [Fact]
    public void WriteLine_EnablesLoggingOnMetal()
    {
        using var helper = new CompilationHelper(BackendType.Metal);
        var output = typeof(InteropKernels).GetMethod(
            nameof(InteropKernels.WriteLineKernel))!;
        var (compiled, wrapper) = helper.GenerateLauncher(output, BackendType.Metal);
        Assert.True(compiled.UsesDeviceOutput);
        Assert.Contains("#include <metal_logging>", compiled.SourceCode);
        Assert.Contains("enableLogging: true", wrapper);

        var noOutput = typeof(InteropKernels).GetMethod(
            nameof(InteropKernels.InlinePtxGuardedKernel))!;
        (compiled, wrapper) = helper.GenerateLauncher(noOutput, BackendType.Metal);
        Assert.False(compiled.UsesDeviceOutput);
        Assert.DoesNotContain("metal_logging", compiled.SourceCode);
        Assert.DoesNotContain("enableLogging", wrapper);
    }

    /// <summary>
    /// Release builds disable IO operations, which removes the output.
    /// </summary>
    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.Metal)]
    public void WriteLine_Release_EmitsNoOutput(BackendType backend)
    {
        var source = GenerateSource(
            backend,
            nameof(InteropKernels.WriteLineKernel),
            new CompilationProperties().WithMode(CompilationMode.Release));
        Assert.DoesNotContain("printf", source);
        Assert.DoesNotContain("os_log", source);
        Assert.DoesNotContain("metal_logging", source);
        Assert.DoesNotContain("Console.Write", source);
    }

    /// <summary>
    /// Cuda passes outputs and inputs of inline PTX as operands of an
    /// <c>asm volatile</c> statement and stores the outputs afterwards.
    /// </summary>
    [Fact]
    public void InlinePtx_EmitsAsmOnCuda()
    {
        var source = GenerateSource(
            BackendType.Cuda,
            nameof(InteropKernels.InlinePtxOperandsKernel));
        Assert.Matches(
            @"\{ unsigned int _ptx0; asm volatile\(""add\.s32 %0, %1, %2;"" : " +
            @"""=r""\(_ptx0\) : ""r""\(tmp_\d+\), ""r""\(param_0_index\) : " +
            @"""memory""\); " +
            @"\*\w+ = \(int\)_ptx0; \}",
            source);
        Assert.Contains(
            "asm volatile(\"mov.u32 %0, %%laneid;\" : \"=r\"(_ptx0) : : \"memory\");",
            source);
    }

    /// <summary>
    /// Native integers made from integers are passed to inline PTX as the
    /// 64-bit integers they were made from.
    /// </summary>
    [Fact]
    public void InlinePtx_PassesNativeIntegersAsIntegers()
    {
        var source = GenerateSource(
            BackendType.Cuda,
            nameof(InteropKernels.InlinePtxNativeIntegersKernel));
        Assert.Matches(
            @"asm volatile\(""add\.s64 %0, %1, %2;"" : ""=l""\(_ptx0\) : " +
            @"""l""\(\(unsigned long long\)\(long long\)(tmp_\d+)\), " +
            @"""l""\(\(unsigned long long\)\(long long\)\1\) : ""memory""\);",
            source);
        Assert.DoesNotContain("nint", source);
    }

    /// <summary>
    /// 8-bit integers are passed to inline PTX in 16-bit registers, which hold
    /// the zero-extended values of unsigned bytes and the sign-extended values of
    /// signed ones.
    /// </summary>
    [Fact]
    public void InlinePtx_ExtendsBytesByTheirSignedness()
    {
        var source = GenerateSource(
            BackendType.Cuda,
            nameof(InteropKernels.InlinePtxByteInputsKernel));
        Assert.Matches(
            @"asm volatile\(""cvt\.rn\.f32\.u16 %0, %1;"" : ""=f""\(_ptx0\) : " +
            @"""h""\(\(unsigned short\)\(unsigned char\)tmp_\d+\) : ""memory""\);",
            source);
        Assert.Matches(
            @"asm volatile\(""cvt\.rn\.f32\.s16 %0, %1;"" : ""=f""\(_ptx0\) : " +
            @"""h""\(\(short\)tmp_\d+\) : ""memory""\);",
            source);
    }

    /// <summary>
    /// Inline PTX guarded by <c>CudaAsm.IsSupported</c> only remains on Cuda.
    /// </summary>
    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.Metal)]
    public void InlinePtx_Guarded_OnlyRemainsOnCuda(BackendType backend)
    {
        foreach (var kernelName in new[]
        {
            nameof(InteropKernels.InlinePtxGuardedKernel),
            nameof(InteropKernels.InlinePtxRefGuardedKernel),
        })
        {
            var source = GenerateSource(backend, kernelName);
            Assert.Equal(
                backend == BackendType.Cuda,
                source.Contains("asm volatile"));
        }
    }

    /// <summary>
    /// Cuda passes the arguments of inline PTX by reference as operands that
    /// are outputs, both outputs and inputs, or inputs, and refers to them by
    /// their operand numbers, which count the outputs first.
    /// </summary>
    [Theory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public void InlinePtxRef_EmitsAsmOnCuda(OptimizationLevel level)
    {
        var source = GenerateSource(
            BackendType.Cuda,
            nameof(InteropKernels.InlinePtxRefOperandsKernel),
            new CompilationProperties(OptimizationLevel: level));
        Assert.Matches(
            @"\{ unsigned long long _ptx1; unsigned int _ptx2 = \*(tmp_\d+); " +
            @"asm volatile\(""\{ \.reg \.s64 t0; \.reg \.s64 t2; " +
            @"cvt\.s64\.s32 t0, %2; cvt\.s64\.s32 t2, %1; sub\.s64 %0, t2, t0; " +
            @"add\.s32 %1, %1, 1; \}"" : ""=l""\(_ptx1\), ""\+r""\(_ptx2\) : " +
            @"""r""\(\*tmp_\d+\) : ""memory""\); " +
            @"\*tmp_\d+ = \(long long\)_ptx1; \*\1 = \(int\)_ptx2; \}",
            source);
    }

    /// <summary>
    /// The operand numbers of more than ten arguments by reference replace their
    /// argument numbers of one or two digits, with the outputs first, and an
    /// unsigned byte that is both an input and an output is zero-extended.
    /// </summary>
    [Fact]
    public void InlinePtxRef_RenumbersManyOperands()
    {
        var source = GenerateSource(
            BackendType.Cuda,
            nameof(InteropKernels.InlinePtxRefManyOperandsKernel));
        Assert.Contains(
            "asm volatile(\"add.s32 %1, %5, %12; add.s32 %3, %0, %11; " +
            "add.s32 %0, %0, %6; add.s64 %2, %2, 1; add.u16 %4, %4, 1; " +
            "// 100%% done\" : \"+r\"(_ptx1), \"=r\"(_ptx3), \"+l\"(_ptx5), " +
            "\"=r\"(_ptx11), \"+h\"(_ptx12) : \"r\"(",
            source);
        Assert.Matches(
            @"unsigned short _ptx12 = \(unsigned short\)\(unsigned char\)\*tmp_\d+;",
            source);
    }

    /// <summary>
    /// Arguments of inline PTX by reference are loaded into and stored from
    /// the registers of their types.
    /// </summary>
    [Fact]
    public void InlinePtxRef_ConvertsRegisterTypes()
    {
        var source = GenerateSource(
            BackendType.Cuda,
            nameof(InteropKernels.InlinePtxRefTypesKernel));
        Assert.Matches(
            @"\{ float _ptx0 = \*(tmp_\d+); " +
            @"unsigned short _ptx2 = __half_as_ushort\(\*(tmp_\d+)\); " +
            @"unsigned int _ptx3; asm volatile\(""\{ \.reg \.pred p; " +
            @"cvt\.rn\.f32\.u16 %0, %3; add\.f16 %1, %1, %1; " +
            @"setp\.ne\.f32 p, %0, 0\.0; selp\.u32 %2, 1, 0, p; \}"" : " +
            @"""\+f""\(_ptx0\), ""\+h""\(_ptx2\), ""=r""\(_ptx3\) : " +
            @"""h""\(\(unsigned short\)\(unsigned char\)\*tmp_\d+\) : " +
            @"""memory""\); " +
            @"\*\1 = \(float\)_ptx0; \*\2 = __ushort_as_half\(_ptx2\); " +
            @"\*tmp_\d+ = _ptx3 != 0; \}",
            source);
    }

    /// <summary>
    /// Backends other than Cuda reject inline PTX at the call instead of
    /// dropping it.
    /// </summary>
    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.Metal)]
    public void InlinePtx_ReportsErrorOnOtherBackends(BackendType backend)
    {
        var kernel = typeof(InteropKernels).GetMethod(
            nameof(InteropKernels.InlinePtxOperandsKernel))!;
        using var helper = new CompilationHelper(backend);
        var exception = Assert.Throws<InternalCompilerException>(
            () => helper.GenerateBackendCode(kernel, backend));
        Assert.IsType<System.NotSupportedException>(exception.InnerException);
        Assert.Contains(
            "Inline PTX assembly 'add.s32 %0, %1, %2;' is only supported by the " +
            "Cuda backend",
            exception.InnerException!.Message);
        Assert.Contains("InteropKernels.cs", exception.Message);
    }

    /// <summary>
    /// Backends other than Cuda reject inline PTX with arguments by reference
    /// at the call at every optimization level, naming the PTX code as written.
    /// </summary>
    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.Metal)]
    public void InlinePtxRef_ReportsErrorOnOtherBackends(BackendType backend)
    {
        var kernel = typeof(InteropKernels).GetMethod(
            nameof(InteropKernels.InlinePtxRefOperandsKernel))!;
        using var helper = new CompilationHelper(backend);
        foreach (var level in System.Enum.GetValues<OptimizationLevel>())
        {
            var exception = Assert.Throws<InternalCompilerException>(
                () => helper.GenerateBackendCode(
                    kernel,
                    backend,
                    new CompilationProperties(OptimizationLevel: level)));
            Assert.IsType<System.NotSupportedException>(exception.InnerException);
            Assert.Contains(
                "Inline PTX assembly '{ .reg .s64 t0; .reg .s64 t2; " +
                "cvt.s64.s32 t0, %0; cvt.s64.s32 t2, %2; sub.s64 %1, t2, t0; " +
                "add.s32 %2, %2, 1; }' is only supported by the Cuda backend",
                exception.InnerException!.Message);
            Assert.Contains("InteropKernels.cs", exception.Message);
        }
    }

    /// <summary>
    /// Generates the source of a kernel of <see cref="InteropKernels"/>.
    /// </summary>
    private static string GenerateSource(
        BackendType backend,
        string kernelName,
        CompilationProperties? properties = null)
    {
        var kernel = typeof(InteropKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(backend);
        return helper.GenerateBackendCode(kernel, backend, properties).SourceCode;
    }
}
