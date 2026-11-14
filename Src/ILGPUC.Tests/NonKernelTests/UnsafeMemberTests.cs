// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: UnsafeMemberTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Frontend;
using ILGPUC.Frontend.Intrinsic;
using ILGPUC.IR;
using ILGPUC.Tests.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests that members of <see cref="Unsafe"/> without a kernel implementation are
/// rejected as not supported. Their library bodies are fallbacks of the JIT that
/// throw PlatformNotSupportedException, which must not be reported as an
/// exception thrown by the kernel.
/// </summary>
public sealed class UnsafeMemberTests
{
    // Kernels defined here (not in Kernels/) to avoid auto-discovery by
    // KernelRegistry.
    private static unsafe class ErrorKernels
    {
        public static void ByteOffset(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = (int)Unsafe.ByteOffset(ref data[0], ref data[index]);

        public static void IsAddressLessThan(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] =
                Unsafe.IsAddressLessThan(ref data[0], ref data[index]) ? 1 : 0;

        public static void ReadUnaligned(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Unsafe.ReadUnaligned<int>(
                ref Unsafe.As<int, byte>(ref data[index]));

        public static void WriteUnaligned(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            Unsafe.WriteUnaligned(ref Unsafe.As<int, byte>(ref data[index]), 9);

        public static void Copy(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int value = 0;
            Unsafe.Copy(ref value, Unsafe.AsPointer(ref data[index]));
            data[index] = value + 1;
        }

        public static void CopyBlock(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int value = 0;
            Unsafe.CopyBlock(&value, Unsafe.AsPointer(ref data[index]), 4);
            data[index] = value + 1;
        }

        public static void IsAddressGreaterThan(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] =
                Unsafe.IsAddressGreaterThan(ref data[0], ref data[index]) ? 1 : 0;

        public static void CopyBlockUnalignedReferences(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int value = 0;
            Unsafe.CopyBlockUnaligned(
                ref Unsafe.As<int, byte>(ref value),
                ref Unsafe.As<int, byte>(ref data[index]),
                4);
            data[index] = value + 1;
        }

        public static void InitBlock(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            Unsafe.InitBlock(Unsafe.AsPointer(ref data[index]), 0, 4);

        public static void ReadUnalignedPointer(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Unsafe.ReadUnaligned<int>(
                Unsafe.AsPointer(ref data[index]));

        public static void WriteUnalignedPointer(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            Unsafe.WriteUnaligned(Unsafe.AsPointer(ref data[index]), 9);

        public static void CopyBlockReference(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            Unsafe.CopyBlock(
                ref Unsafe.As<int, byte>(ref data[index]),
                ref Unsafe.As<int, byte>(ref data[0]),
                4);

        public static void CopyBlockUnaligned(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            Unsafe.CopyBlockUnaligned(
                Unsafe.AsPointer(ref data[index]),
                Unsafe.AsPointer(ref data[0]),
                4);

        public static void InitBlockUnaligned(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            Unsafe.InitBlockUnaligned(Unsafe.AsPointer(ref data[index]), 0, 4);

        // The library body of this overload is a loop of byte stores through
        // Unsafe.AddByteOffset
        public static void InitBlockUnalignedReference(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            Unsafe.InitBlockUnaligned(
                ref Unsafe.As<int, byte>(ref data[index]),
                0,
                4);
    }

    private static class AreSameKernels
    {
        public static void MixedSpaces(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int value = data[index];
            if (Unsafe.AreSame(ref value, ref data[index])) // MixedSpaceAreSame
                data[index] = 0;
        }
    }

    private static class OffsetKernels
    {
        public static void SubtractConstants(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            ref int reference = ref data[index];
            data[index] = Unsafe.Subtract(ref reference, 2) +
                Unsafe.Subtract(ref reference, int.MinValue);
        }
    }

    /// <summary>
    /// A constant offset to move back by is negated at compile time and stays a
    /// 32-bit offset if it fits, like the constants of pointer arithmetic, while
    /// int.MinValue, whose negation does not fit 32 bits, is a 64-bit offset.
    /// </summary>
    [Fact]
    public void SubtractConstants_StayNarrowIfTheyFit()
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        var ir = helper.GetNormalizedIR(
            typeof(OffsetKernels).GetMethod(nameof(OffsetKernels.SubtractConstants))!,
            IRDumpPoint.AfterFrontend);

        Assert.Contains("getelementptr i32, ptr %2, i32 -2", ir);
        Assert.Contains("getelementptr i32, ptr %2, i64 2147483648", ir);
    }

    private static readonly (string Kernel, string Member)[] UnsupportedMembers =
    [
        (nameof(ErrorKernels.ByteOffset), "Unsafe.ByteOffset<Int32>"),
        (nameof(ErrorKernels.IsAddressLessThan), "Unsafe.IsAddressLessThan<Int32>"),
        (nameof(ErrorKernels.ReadUnaligned), "Unsafe.ReadUnaligned<Int32>"),
        (nameof(ErrorKernels.WriteUnaligned), "Unsafe.WriteUnaligned<Int32>"),
        (nameof(ErrorKernels.Copy), "Unsafe.Copy<Int32>"),
        (nameof(ErrorKernels.CopyBlock), "Unsafe.CopyBlock"),
        (
            nameof(ErrorKernels.IsAddressGreaterThan),
            "Unsafe.IsAddressGreaterThan<Int32>"),
        (
            nameof(ErrorKernels.CopyBlockUnalignedReferences),
            "Unsafe.CopyBlockUnaligned"),
        (nameof(ErrorKernels.InitBlock), "Unsafe.InitBlock"),
        (
            nameof(ErrorKernels.ReadUnalignedPointer),
            "Unsafe.ReadUnaligned<Int32>"),
        (
            nameof(ErrorKernels.WriteUnalignedPointer),
            "Unsafe.WriteUnaligned<Int32>"),
        (nameof(ErrorKernels.CopyBlockReference), "Unsafe.CopyBlock"),
        (nameof(ErrorKernels.CopyBlockUnaligned), "Unsafe.CopyBlockUnaligned"),
        (nameof(ErrorKernels.InitBlockUnaligned), "Unsafe.InitBlockUnaligned"),
        (
            nameof(ErrorKernels.InitBlockUnalignedReference),
            "Unsafe.InitBlockUnaligned"),
    ];

    public static TheoryData<string, string, BackendType> UnsupportedMemberCases()
    {
        var data = new TheoryData<string, string, BackendType>();
        foreach (var (kernel, member) in UnsupportedMembers)
        {
            foreach (var backend in Enum.GetValues<BackendType>())
                data.Add(kernel, member, backend);
        }
        return data;
    }

    /// <summary>
    /// A call to a member without a kernel implementation is a compile error that
    /// names the member, not an exception thrown by its library body, on every
    /// backend.
    /// </summary>
    [Theory]
    [MemberData(nameof(UnsupportedMemberCases))]
    public void UnsupportedMember_IsCompileError(
        string kernelName,
        string member,
        BackendType backend)
    {
        var kernel = typeof(ErrorKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper(backend);
        var exception = Assert.ThrowsAny<Exception>(() =>
            helper.GenerateBackendCode(kernel, backend));

        var messages = new List<string>();
        for (
            var current = exception;
            current is not null;
            current = current.InnerException)
        {
            messages.Add(current.Message);
        }
        var text = string.Join("\n", messages);
        Assert.Contains(
            $"calls '{member}', which could not be compiled: " +
            $"Not supported runtime method '{member}'",
            text,
            StringComparison.Ordinal);
        Assert.DoesNotContain("PlatformNotSupportedException", text);
        Assert.False(ReachableThrowException.IsCausedBy(exception));
    }

    /// <summary>
    /// Unsafe.Unbox has no kernel implementation either. A kernel cannot reach it,
    /// as it requires an object, a type kernels do not support; it is rejected
    /// anyway so that its fallback body is never compiled.
    /// </summary>
    [Fact]
    public void Unbox_IsUnsupported()
    {
        var unbox = typeof(Unsafe).GetMethod(nameof(Unsafe.Unbox))!
            .MakeGenericMethod(typeof(int));
        Assert.True(Intrinsics.IsUnsupportedMethod(unbox));
    }

    // Members of Unsafe that kernels compile from their IL library bodies.
    private static unsafe class SupportedKernels
    {
        public static void ReadWrite(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            void* p = Unsafe.AsPointer(ref data[index]);
            Unsafe.Write(p, Unsafe.Read<int>(p) + Unsafe.SizeOf<long>());
            if (!Unsafe.IsNullRef(ref data[index]))
                data[index] += 1;
        }
    }

    /// <summary>
    /// Members of Unsafe that kernels compile from their library bodies are not
    /// reported as unsupported.
    /// </summary>
    [Fact]
    public void CompiledMembers_AreSupported()
    {
        var kernel = typeof(SupportedKernels).GetMethod(
            nameof(SupportedKernels.ReadWrite),
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper(BackendType.CPU);
        helper.GenerateBackendCode(kernel, BackendType.CPU);
    }

    /// <summary>
    /// Returns true if the IL body of <paramref name="method"/> creates a
    /// <see cref="PlatformNotSupportedException"/>, which marks the fallback body of
    /// a member that only the JIT implements.
    /// </summary>
    private static bool ThrowsPlatformNotSupported(MethodInfo method)
    {
        var il = method.GetMethodBody()?.GetILAsByteArray();
        if (il is null)
            return false;
        foreach (var constructor in
            typeof(PlatformNotSupportedException).GetConstructors())
        {
            // newobj <ctor token>
            var pattern = new List<byte> { 0x73 };
            pattern.AddRange(BitConverter.GetBytes(constructor.MetadataToken));
            if (il.AsSpan().IndexOf(pattern.ToArray().AsSpan()) >= 0)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Every public member of Unsafe is remapped, generated, rejected, or compiled
    /// from a body that does not throw PlatformNotSupportedException. A member added
    /// by a new .NET version whose body is a JIT fallback fails this test until it is
    /// implemented or rejected.
    /// </summary>
    [Fact]
    public void EveryMember_IsImplementedRejectedOrCompilable()
    {
        int checkedMembers = 0;
        foreach (var method in typeof(Unsafe).GetMethods(
            BindingFlags.Public | BindingFlags.Static))
        {
            ++checkedMembers;
            if (Intrinsics.IsUnsupportedMethod(method) ||
                Intrinsics.HasIntrinsicRemapping(method) ||
                Intrinsics.HasIntrinsicGenerator(method))
            {
                continue;
            }
            Assert.False(
                ThrowsPlatformNotSupported(method),
                $"'{method}' has a JIT fallback body that throws " +
                "PlatformNotSupportedException but is not rejected");
        }
        Assert.True(checkedMembers > 30, $"Only {checkedMembers} members checked");
    }

    /// <summary>
    /// Without generic pointers, references into different address spaces can
    /// have the same address, so Unsafe.AreSame of a local and a view element is
    /// reported like other comparisons of such pointers (ILGPU1216), at the call.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.OpenCL)]
    public void MixedSpaceAreSame_WithoutGenericPointers_Reports1216(
        BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var exception = Assert.Throws<KernelCompilationException>(() =>
            helper.GenerateBackendCode(GetAreSameKernel(), backend));

        Assert.Equal("ILGPU1216", exception.Id);
        Assert.Contains(
            "Method 'AreSameKernels.MixedSpaces' compares a pointer to local " +
            "memory with a pointer to global memory, which " +
            $"{backend} does not support",
            exception.Message,
            StringComparison.Ordinal);
        var location = Assert.IsAssignableFrom<FileLocation>(exception.Location);
        Assert.Equal(GetMarkerLine("MixedSpaceAreSame"), location.StartLine);
    }

    /// <summary>
    /// Backends with generic pointers compare references into different address
    /// spaces.
    /// </summary>
    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    public void MixedSpaceAreSame_WithGenericPointers_Compiles(BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var source = AssertionRecorder.Run(() =>
            helper.GenerateBackendCode(GetAreSameKernel(), backend).SourceCode);
        Assert.False(string.IsNullOrEmpty(source));

        // The two references are compared as addresses, whatever their spaces:
        // a comparison of pointers on CUDA and ROCm, of the lanes' addresses on
        // the CPU
        if (backend == BackendType.CPU)
        {
            Assert.Contains("CPUMathIntrinsics.NotEqual<nint>(", source);
        }
        else
        {
            Assert.Matches(@"!\(\w+ != \w+\.Field0 \+ \w+\)", source);
        }
    }

    private static MethodInfo GetAreSameKernel() =>
        typeof(AreSameKernels).GetMethod(
            nameof(AreSameKernels.MixedSpaces),
            BindingFlags.Public | BindingFlags.Static)!;

    private static int GetMarkerLine(
        string marker,
        [CallerFilePath] string sourcePath = "") =>
        Array.FindIndex(
            File.ReadAllLines(sourcePath),
            l => l.EndsWith("// " + marker, StringComparison.Ordinal)) + 1;
}
