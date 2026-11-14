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
using ILGPUC.Tests.Framework;
using System;
using System.Collections.Generic;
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
        public static void AddByteOffset(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Unsafe.AddByteOffset(ref data[0], (nint)4);

        public static void SubtractByteOffset(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Unsafe.SubtractByteOffset(ref data[index + 1], (nint)4);

        public static void ByteOffset(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = (int)Unsafe.ByteOffset(ref data[0], ref data[index]);

        public static void AreSame(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Unsafe.AreSame(ref data[0], ref data[index]) ? 1 : 0;

        public static void IsAddressLessThan(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] =
                Unsafe.IsAddressLessThan(ref data[0], ref data[index]) ? 1 : 0;

        public static void SkipInit(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Unsafe.SkipInit(out int value);
            value = index.X;
            data[index] = value;
        }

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

        public static void InitBlock(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            Unsafe.InitBlock(Unsafe.AsPointer(ref data[index]), 0, 4);
    }

    private static readonly (string Kernel, string Member)[] UnsupportedMembers =
    [
        (nameof(ErrorKernels.AddByteOffset), "Unsafe.AddByteOffset<Int32>"),
        (nameof(ErrorKernels.SubtractByteOffset), "Unsafe.SubtractByteOffset<Int32>"),
        (nameof(ErrorKernels.ByteOffset), "Unsafe.ByteOffset<Int32>"),
        (nameof(ErrorKernels.AreSame), "Unsafe.AreSame<Int32>"),
        (nameof(ErrorKernels.IsAddressLessThan), "Unsafe.IsAddressLessThan<Int32>"),
        (nameof(ErrorKernels.SkipInit), "Unsafe.SkipInit<Int32>"),
        (nameof(ErrorKernels.ReadUnaligned), "Unsafe.ReadUnaligned<Int32>"),
        (nameof(ErrorKernels.WriteUnaligned), "Unsafe.WriteUnaligned<Int32>"),
        (nameof(ErrorKernels.Copy), "Unsafe.Copy<Int32>"),
        (nameof(ErrorKernels.CopyBlock), "Unsafe.CopyBlock"),
        (nameof(ErrorKernels.InitBlock), "Unsafe.InitBlock"),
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
}
