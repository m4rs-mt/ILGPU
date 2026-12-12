// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2024-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AcceleratorStream.Launchers.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using ILGPU.CodeGeneration;
using ILGPU.Resources;
using ILGPU.Util;

namespace ILGPU.Runtime;

partial class AcceleratorStream
{
    #region Launcher Wrappers

    /// <summary>
    /// Triggers a kernel launch on the current accelerator stream. The lambda function
    /// provided will be compiled with ILGPUC.
    /// </summary>
    /// <param name="extent">The extent of the thread grid to launch.</param>
    /// <param name="kernel">The kernel to launch</param>
    /// <exception cref="KernelNotCompiledException">
    /// This method cannot be called directly at runtime. The kernel provided must be
    /// compiled with ILGPUC first.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, DelayCodeGeneration, ReplaceWithLauncher]
    public void Launch(Index1D extent, Action<Index1D> kernel) =>
        LaunchAutoGrouped(extent, index =>
        {
            // Perform automatic bounds checks
            if (index >= extent) return;

            // Invoke real kernel
            kernel((Index1D)index);
        });

    /// <summary>
    /// Triggers a kernel launch on the current accelerator stream. The lambda function
    /// provided will be compiled with ILGPUC.
    /// </summary>
    /// <param name="extent">The extent of the thread grid to launch.</param>
    /// <param name="kernel">The kernel to launch</param>
    /// <exception cref="KernelNotCompiledException">
    /// This method cannot be called directly at runtime. The kernel provided must be
    /// compiled with ILGPUC first.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, DelayCodeGeneration, ReplaceWithLauncher]
    public void Launch(LongIndex1D extent, Action<LongIndex1D> kernel) =>
        LaunchAutoGrouped(extent, index =>
        {
            // Perform automatic bounds checks
            if (index >= extent) return;

            // Invoke real kernel
            kernel(index);
        });

    /// <summary>
    /// Triggers a kernel launch on the current accelerator stream. The lambda function
    /// provided will be compiled with ILGPUC.
    /// </summary>
    /// <param name="kernelConfig">The thread grid configuration to launch.</param>
    /// <param name="kernel">The kernel to launch</param>
    /// <exception cref="KernelNotCompiledException">
    /// This method cannot be called directly at runtime. The kernel provided must be
    /// compiled with ILGPUC first.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, DelayCodeGeneration, ReplaceWithLauncher]
    public void Launch(in KernelConfig kernelConfig, Action<KernelIndex> kernel)
    {
        var dimension = kernelConfig.Dimension;
        LaunchGrouped(kernelConfig, index =>
        {
            // Perform automatic bounds checks
            if (!dimension.IsInBounds(index)) return;

            // Invoke real kernel
            kernel(index);
        });
    }

    #endregion

    /// <summary>
    /// Triggers a 2D kernel launch. Delegates to
    /// <see cref="Launch2D{TStride}(Index2D, Action{Index2D})"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, DelayCodeGeneration, ReplaceWithLauncher]
    public void Launch(Index2D extent, Action<Index2D> kernel) =>
        Launch2D(extent, kernel);

    /// <summary>
    /// Triggers a 3D kernel launch. Delegates to
    /// <see cref="Launch3D(Index3D, Action{Index3D})"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, DelayCodeGeneration, ReplaceWithLauncher]
    public void Launch(Index3D extent, Action<Index3D> kernel) =>
        Launch3D(extent, kernel);

    /// <summary>
    /// Triggers a 2D kernel launch over long indices. Delegates to
    /// <see cref="Launch2D(LongIndex2D, Action{LongIndex2D})"/>.
    /// </summary>
    /// <param name="extent">The extent of the thread grid to launch.</param>
    /// <param name="kernel">The kernel to launch</param>
    /// <exception cref="KernelNotCompiledException">
    /// This method cannot be called directly at runtime. The kernel provided must be
    /// compiled with ILGPUC first.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The extent of a dimension is not positive.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, DelayCodeGeneration, ReplaceWithLauncher]
    public void Launch(LongIndex2D extent, Action<LongIndex2D> kernel) =>
        Launch2D(extent, kernel);

    /// <summary>
    /// Triggers a 3D kernel launch over long indices. Delegates to
    /// <see cref="Launch3D(LongIndex3D, Action{LongIndex3D})"/>.
    /// </summary>
    /// <param name="extent">The extent of the thread grid to launch.</param>
    /// <param name="kernel">The kernel to launch</param>
    /// <exception cref="KernelNotCompiledException">
    /// This method cannot be called directly at runtime. The kernel provided must be
    /// compiled with ILGPUC first.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The extent of a dimension is not positive.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, DelayCodeGeneration, ReplaceWithLauncher]
    public void Launch(LongIndex3D extent, Action<LongIndex3D> kernel) =>
        Launch3D(extent, kernel);

    #region Multidimensional

    /// <summary>
    /// Triggers a kernel launch on the current accelerator stream. The lambda function
    /// provided will be compiled with ILGPUC. This kernel will use
    /// <see cref="Stride2D.DenseY"/> information to mimic common kernel behavior.
    /// </summary>
    /// <param name="extent">The extent of the thread grid to launch.</param>
    /// <param name="kernel">The kernel to launch</param>
    /// <exception cref="KernelNotCompiledException">
    /// This method cannot be called directly at runtime. The kernel provided must be
    /// compiled with ILGPUC first.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, DelayCodeGeneration, ReplaceWithLauncher]
    public void Launch2D(Index2D extent, Action<Index2D> kernel) =>
        Launch2D<Stride2D.DenseY>(extent, kernel);

    /// <summary>
    /// Triggers a kernel launch on the current accelerator stream. The lambda function
    /// provided will be compiled with ILGPUC. This kernel will use
    /// <see cref="Stride2D.DenseY"/> information to mimic common kernel behavior.
    /// </summary>
    /// <param name="extent">The extent of the thread grid to launch.</param>
    /// <param name="kernel">The kernel to launch</param>
    /// <exception cref="KernelNotCompiledException">
    /// This method cannot be called directly at runtime. The kernel provided must be
    /// compiled with ILGPUC first.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The extent of a dimension is not positive.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, DelayCodeGeneration, ReplaceWithLauncher]
    public void Launch2D(LongIndex2D extent, Action<LongIndex2D> kernel) =>
        Launch2D<Stride2D.DenseY>(extent, kernel);

    /// <summary>
    /// Triggers a kernel launch on the current accelerator stream. The lambda function
    /// provided will be compiled with ILGPUC.
    /// </summary>
    /// <param name="extent">The extent of the thread grid to launch.</param>
    /// <param name="kernel">The kernel to launch</param>
    /// <exception cref="KernelNotCompiledException">
    /// This method cannot be called directly at runtime. The kernel provided must be
    /// compiled with ILGPUC first.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, DelayCodeGeneration, ReplaceWithLauncher]
    public void Launch2D<TStride>(Index2D extent, Action<Index2D> kernel)
        where TStride : unmanaged, IStride2D<TStride>
    {
        var stride = TStride.FromExtent(extent);
        Launch(extent.Size, index =>
        {
            // Reconstruct 2D index
            var index2D = stride.ReconstructFromElementIndex(index);

            // Perform automatic bounds checks
            if (Bitwise.Or(index2D.X >= extent.X, index2D.Y >= extent.Y)) return;

            // Invoke kernel function
            kernel(index2D);
        });
    }

    /// <summary>
    /// Triggers a kernel launch on the current accelerator stream. The lambda function
    /// provided will be compiled with ILGPUC.
    /// </summary>
    /// <param name="extent">The extent of the thread grid to launch.</param>
    /// <param name="kernel">The kernel to launch</param>
    /// <exception cref="KernelNotCompiledException">
    /// This method cannot be called directly at runtime. The kernel provided must be
    /// compiled with ILGPUC first.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The extent of a dimension is not positive.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, DelayCodeGeneration, ReplaceWithLauncher]
    public void Launch2D<TStride>(LongIndex2D extent, Action<LongIndex2D> kernel)
        where TStride : unmanaged, IStride2D<TStride>
    {
        var stride = TStride.FromExtent(extent);
        Launch(extent.Size, index =>
        {
            // Reconstruct 2D index
            var index2D = stride.ReconstructFromElementIndex(index);

            // Perform automatic bounds checks
            if (Bitwise.Or(index2D.X >= extent.X, index2D.Y >= extent.Y)) return;

            // Invoke kernel function
            kernel(index2D);
        });
    }

    /// <summary>
    /// Triggers a kernel launch on the current accelerator stream. The lambda function
    /// provided will be compiled with ILGPUC. This kernel will use
    /// <see cref="Stride3D.DenseZY"/> information to mimic common kernel behavior.
    /// </summary>
    /// <param name="extent">The extent of the thread grid to launch.</param>
    /// <param name="kernel">The kernel to launch</param>
    /// <exception cref="KernelNotCompiledException">
    /// This method cannot be called directly at runtime. The kernel provided must be
    /// compiled with ILGPUC first.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, DelayCodeGeneration, ReplaceWithLauncher]
    public void Launch3D(Index3D extent, Action<Index3D> kernel) =>
        Launch3D<Stride3D.DenseZY>(extent, kernel);

    /// <summary>
    /// Triggers a kernel launch on the current accelerator stream. The lambda function
    /// provided will be compiled with ILGPUC. This kernel will use
    /// <see cref="Stride3D.DenseZY"/> information to mimic common kernel behavior.
    /// </summary>
    /// <param name="extent">The extent of the thread grid to launch.</param>
    /// <param name="kernel">The kernel to launch</param>
    /// <exception cref="KernelNotCompiledException">
    /// This method cannot be called directly at runtime. The kernel provided must be
    /// compiled with ILGPUC first.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The extent of a dimension is not positive.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, DelayCodeGeneration, ReplaceWithLauncher]
    public void Launch3D(LongIndex3D extent, Action<LongIndex3D> kernel) =>
        Launch3D<Stride3D.DenseZY>(extent, kernel);

    /// <summary>
    /// Triggers a kernel launch on the current accelerator stream. The lambda function
    /// provided will be compiled with ILGPUC.
    /// </summary>
    /// <param name="extent">The extent of the thread grid to launch.</param>
    /// <param name="kernel">The kernel to launch</param>
    /// <exception cref="KernelNotCompiledException">
    /// This method cannot be called directly at runtime. The kernel provided must be
    /// compiled with ILGPUC first.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, DelayCodeGeneration, ReplaceWithLauncher]
    public void Launch3D<TStride>(Index3D extent, Action<Index3D> kernel)
        where TStride : unmanaged, IStride3D<TStride>
    {
        var stride = TStride.FromExtent(extent);
        Launch(extent.Size, index =>
        {
            // Reconstruct 2D index
            var index3D = stride.ReconstructFromElementIndex(index);

            // Perform automatic bounds checks
            if (Bitwise.Or(
                index3D.X >= extent.X,
                index3D.Y >= extent.Y,
                index3D.Z >= extent.Z))
            {
                return;
            }

            // Invoke kernel function
            kernel(index3D);
        });
    }

    /// <summary>
    /// Triggers a kernel launch on the current accelerator stream. The lambda function
    /// provided will be compiled with ILGPUC.
    /// </summary>
    /// <param name="extent">The extent of the thread grid to launch.</param>
    /// <param name="kernel">The kernel to launch</param>
    /// <exception cref="KernelNotCompiledException">
    /// This method cannot be called directly at runtime. The kernel provided must be
    /// compiled with ILGPUC first.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The extent of a dimension is not positive.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, DelayCodeGeneration, ReplaceWithLauncher]
    public void Launch3D<TStride>(LongIndex3D extent, Action<LongIndex3D> kernel)
        where TStride : unmanaged, IStride3D<TStride>
    {
        var stride = TStride.FromExtent(extent);
        Launch(extent.Size, index =>
        {
            // Reconstruct 3D index
            var index3D = stride.ReconstructFromElementIndex(index);

            // Perform automatic bounds checks
            if (Bitwise.Or(
                index3D.X >= extent.X,
                index3D.Y >= extent.Y,
                index3D.Z >= extent.Z))
            {
                return;
            }

            // Invoke kernel function
            kernel(index3D);
        });
    }

    #endregion

    #region Kernel Launchers

    /// <summary>
    /// Triggers a kernel launch on the current accelerator stream. The lambda function
    /// provided will be compiled with ILGPUC.
    /// </summary>
    /// <param name="extent">The extent of the thread grid to launch.</param>
    /// <param name="kernel">The kernel to launch</param>
    /// <exception cref="KernelNotCompiledException">
    /// This method cannot be called directly at runtime. The kernel provided must be
    /// compiled with ILGPUC first.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, DelayCodeGeneration]
    private void LaunchAutoGrouped(long extent, Action<long> kernel) =>
        LaunchAutoGroupedInternal(extent, (offset, index) => kernel(offset + index));

    /// <summary>
    /// Triggers a kernel launch on the current accelerator stream. The lambda function
    /// provided will be compiled with ILGPUC.
    /// </summary>
    /// <param name="extent">The extent of the thread grid to launch.</param>
    /// <param name="kernel">The kernel to launch</param>
    /// <exception cref="KernelNotCompiledException">
    /// This method cannot be called directly at runtime. The kernel provided must be
    /// compiled with ILGPUC first.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, IsLauncher(isGrouped: false)]
    private void LaunchAutoGroupedInternal(long extent, Action<long, long> kernel) =>
        throw CreateKernelNotCompiledException(kernel);

    /// <summary>
    /// Triggers a kernel launch on the current accelerator stream. The lambda function
    /// provided will be compiled with ILGPUC.
    /// </summary>
    /// <param name="kernelConfig">The kernel config of the thread grid to launch.</param>
    /// <param name="kernel">The kernel to launch</param>
    /// <exception cref="KernelNotCompiledException">
    /// This method cannot be called directly at runtime. The kernel provided must be
    /// compiled with ILGPUC first.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, DelayCodeGeneration]
    private void LaunchGrouped(
        KernelConfig kernelConfig,
        Action<KernelIndex> kernel) =>
        LaunchGroupedInternal(kernelConfig, (offset, index) =>
            kernel(new(index.GridIndex + offset, index.GroupIndex)));

    /// <summary>
    /// Triggers a kernel launch on the current accelerator stream. The lambda function
    /// provided will be compiled with ILGPUC.
    /// </summary>
    /// <param name="kernelConfig">The kernel config of the thread grid to launch.</param>
    /// <param name="kernel">The kernel to launch</param>
    /// <exception cref="KernelNotCompiledException">
    /// This method cannot be called directly at runtime. The kernel provided must be
    /// compiled with ILGPUC first.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, IsLauncher(isGrouped: true)]
    private void LaunchGroupedInternal(
        KernelConfig kernelConfig,
        Action<long, KernelIndex> kernel) =>
        throw CreateKernelNotCompiledException(kernel);

    /// <summary>
    /// Creates the exception reported by the runtime launchers: they are reached
    /// only if ILGPUC did not compile the launch site of the kernel.
    /// </summary>
    /// <param name="kernel">The kernel passed to the runtime launcher.</param>
    private KernelNotCompiledException CreateKernelNotCompiledException(
        Delegate kernel) =>
        new(
            GetKernelName(kernel),
            AcceleratorType,
            RuntimeErrorMessages.KernelNotCompiledLaunchSite);

    /// <summary>
    /// Returns a readable name of the kernel launched by the user, in the scheme of
    /// <see cref="KernelNames"/>. The launcher wrappers of this class capture the
    /// user kernel in closures, which are unwrapped to name the user kernel instead
    /// of a wrapper.
    /// </summary>
    /// <param name="kernel">The kernel passed to a runtime launcher.</param>
    /// <returns>
    /// The kernel name in the form Type.Method, with the file and the line of the
    /// launching statement for lambdas of the calling code.
    /// </returns>
    private static string GetKernelName(Delegate kernel)
    {
        var current = kernel;
        while (current.Target is { } target &&
            target.GetType().DeclaringType == typeof(AcceleratorStream))
        {
            Delegate? captured = null;
            foreach (var field in target.GetType().GetFields())
            {
                if (field.GetValue(target) is Delegate capturedKernel)
                {
                    captured = capturedKernel;
                    break;
                }
            }
            if (captured is null)
                break;
            current = captured;
        }

        // Lambdas are named <Method>b__0_0 and local functions <Method>g__Local|0_0
        // and live in compiler-generated closure classes
        var method = current.Method;
        if (GetForwardedMethod(method) is { } forwarded)
            method = forwarded;
        var methodName = method.Name;
        int nameEnd = GetGeneratedNameEnd(methodName);
        bool isLambda = false;
        if (nameEnd > 1)
        {
            var generated = methodName[(nameEnd + 1)..];
            isLambda = generated.StartsWith("b__", StringComparison.Ordinal);
            int localEnd = generated.IndexOf('|', StringComparison.Ordinal);
            string? localName = generated.StartsWith("g__", StringComparison.Ordinal) &&
                localEnd > 3
                ? generated[3..localEnd]
                : null;
            methodName = methodName[1..nameEnd];
            if (localName is not null)
                methodName = $"{methodName}.{localName}";
        }

        var type = GetUserType(method.DeclaringType);
        if (type is null)
            return methodName;
        var typeName = GetTypeName(type);
        if (!isLambda || type.Assembly == typeof(AcceleratorStream).Assembly)
            return KernelNames.Create(typeName, methodName);

        // The file and the line of the launching statement name the lambda
        var frame = GetLaunchingFrame(type, methodName);
        return KernelNames.CreateInline(
            typeName,
            methodName,
            frame?.GetFileName(),
            frame?.GetFileLineNumber() ?? 0);
    }

    /// <summary>
    /// Returns the method that a launch lambda only forwards to, such as
    /// <c>index =&gt; Kernels.K(index, view)</c>, whose body loads its arguments
    /// and calls one static method, or <see langword="null"/> if the delegate is
    /// no such lambda. ILGPUC compiles such a launch as the kernel method, so the
    /// runtime names it like the compiled launch, by the method. The code that the
    /// compiler emits for a build without optimizations is accepted as well: it
    /// has <c>nop</c> instructions around the call, and no local, as the kernel
    /// returns nothing.
    /// </summary>
    /// <param name="lambda">The method of the delegate passed to a launcher.</param>
    private static System.Reflection.MethodInfo? GetForwardedMethod(
        System.Reflection.MethodInfo lambda)
    {
        if (!lambda.Name.Contains(">b__", StringComparison.Ordinal))
            return null;
        var il = lambda.GetMethodBody()?.GetILAsByteArray();
        if (il is null)
            return null;

        System.Reflection.MethodBase? target = null;
        for (int i = 0; i < il.Length;)
        {
            switch (il[i])
            {
                case 0x00:
                    // nop
                    i += 1;
                    break;
                case 0x02 or 0x03 or 0x04 or 0x05:
                    // ldarg.0 to ldarg.3
                    i += 1;
                    break;
                case 0x0E:
                    // ldarg.s
                    i += 2;
                    break;
                case 0x7B:
                    // ldfld
                    i += 5;
                    break;
                case 0x28 when target is null && i + 5 <= il.Length:
                    // call
                    try
                    {
                        target = lambda.Module.ResolveMethod(
                            BitConverter.ToInt32(il, i + 1),
                            lambda.DeclaringType?.GetGenericArguments(),
                            null);
                    }
                    catch (ArgumentException)
                    {
                        return null;
                    }
                    i += 5;
                    break;
                case 0x2A:
                    // ret
                    return i + 1 == il.Length && target is System.Reflection.MethodInfo
                        {
                            IsStatic: true,
                        } forwarded
                        ? forwarded
                        : null;
                default:
                    return null;
            }
        }
        return null;
    }

    /// <summary>
    /// Returns the index of the angle bracket that closes the name of the user method
    /// in a compiler-generated name, such as <c>&lt;Method&gt;b__0_0</c> or
    /// <c>&lt;&lt;Main&gt;$&gt;g__Local|0_0</c> for a local function of top-level
    /// statements, or -1 if the name is not generated.
    /// </summary>
    private static int GetGeneratedNameEnd(string name)
    {
        int depth = 0;
        for (int i = 0; i < name.Length && (i < 1 || depth > 0); ++i)
        {
            if (name[i] == '<')
                ++depth;
            else if (name[i] == '>' && --depth == 0)
                return i;
        }
        return -1;
    }

    /// <summary>
    /// Returns the type that the user declared for the given type: the type itself,
    /// or the type that contains the compiler-generated classes it is nested in.
    /// </summary>
    private static Type? GetUserType(Type? type)
    {
        while (type?.DeclaringType is { } declaringType &&
            type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
        {
            type = declaringType;
        }
        return type;
    }

    /// <summary>
    /// Returns the frame of the code that called the runtime launcher: the first
    /// frame that is not part of this assembly, if it runs code of the method that
    /// declares the lambda. The frame of a method that the JIT inlined into its
    /// caller is missing, and the frame found then belongs to the caller, whose
    /// position does not name the lambda.
    /// </summary>
    /// <param name="type">The user type that declares the lambda.</param>
    /// <param name="methodName">The name of the method that declares the lambda.</param>
    private static StackFrame? GetLaunchingFrame(Type type, string methodName)
    {
        var frames = new StackTrace(fNeedFileInfo: true).GetFrames();
        foreach (var frame in frames)
        {
            var method = frame.GetMethod();
            if (method?.DeclaringType?.Assembly == typeof(AcceleratorStream).Assembly)
                continue;

            // The method itself, a lambda or local function of it, or the state
            // machine of an async method or an iterator
            var frameMethod = method?.Name;
            if (frameMethod == "MoveNext")
                frameMethod = method!.DeclaringType?.Name;
            int nameEnd = frameMethod is null || frameMethod == methodName
                ? -1
                : GetGeneratedNameEnd(frameMethod);
            if (nameEnd > 1)
                frameMethod = frameMethod![1..nameEnd];
            return frameMethod == methodName &&
                GetUserType(method?.DeclaringType) == type
                ? frame
                : null;
        }
        return null;
    }

    /// <summary>
    /// Returns the namespace-qualified name of the given type without generic
    /// arity suffixes, using dots to separate nested types.
    /// </summary>
    /// <param name="type">The type.</param>
    private static string GetTypeName(Type type)
    {
        var name = type.Name;
        int arityStart = name.IndexOf('`', StringComparison.Ordinal);
        if (arityStart >= 0)
            name = name[..arityStart];

        if (type.DeclaringType is { } declaringType)
            return $"{GetTypeName(declaringType)}.{name}";
        return string.IsNullOrEmpty(type.Namespace) ? name : $"{type.Namespace}.{name}";
    }

    /// <summary>
    /// Returns the number of groups of a launch as the <see cref="int"/> grid
    /// dimension that the 1D launch methods of the CUDA and ROCm driver APIs pass
    /// to the driver. These methods launch a kernel once, while the launchers
    /// generated by ILGPUC split larger launches into chunks.
    /// </summary>
    /// <param name="gridSize">The number of groups of the launch.</param>
    /// <returns>The number of groups as an <see cref="int"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The number of groups is negative or exceeds <see cref="int.MaxValue"/>.
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [NotInsideKernel, MustNotBeCalledByClient]
    public static int GetLaunchGridSize(long gridSize) =>
        gridSize is >= 0 and <= int.MaxValue
        ? (int)gridSize
        : throw new ArgumentOutOfRangeException(
            nameof(gridSize),
            gridSize,
            string.Format(
                CultureInfo.CurrentCulture,
                gridSize < 0
                    ? RuntimeErrorMessages.InvalidKernelLaunchNegativeGridDimension
                    : RuntimeErrorMessages.InvalidKernelLaunchGridDimension,
                gridSize,
                int.MaxValue));

    /// <summary>
    /// Prepares a kernel launch at runtime.
    /// </summary>
    /// <param name="kernel">The kernel to launch.</param>
    /// <param name="kernelConfig">The thread grid configuration to launch.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [NotInsideKernel, MustNotBeCalledByClient]
    public KernelConfig PrepareKernelLaunch(
        Kernel kernel,
        in KernelConfig kernelConfig) =>
        Accelerator.AsNotNull().PrepareKernelLaunch(kernel, kernelConfig);

    /// <summary>
    /// Resolves and validates a grouped launch of a CPU kernel exactly like
    /// <see cref="Runtime.Accelerator.PrepareKernelLaunch(Kernel, in KernelConfig)"/>:
    /// a configuration with group size 0 gets the group size that its group-size
    /// request fits to the limit of the kernel (whose automatic group size is its
    /// maximum), and an explicit group size is validated against the limit (called
    /// by generated CPU launchers).
    /// </summary>
    /// <param name="config">The thread grid configuration to launch.</param>
    /// <param name="maxGroupSize">
    /// The maximum group size of the CPU kernel on this stream.
    /// </param>
    /// <param name="kernelName">The name of the compiled kernel.</param>
    /// <returns>The explicit configuration to launch.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// In case the specified group size or grid size is negative.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// In case the group size exceeds the limit of the kernel, or no group size of
    /// the kernel satisfies the group-size request of the configuration.
    /// </exception>
    [NotInsideKernel, MustNotBeCalledByClient]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public KernelConfig PrepareCPUKernelLaunch(
        in KernelConfig config,
        int maxGroupSize,
        string kernelName) =>
        Runtime.Accelerator.ResolveKernelLaunch(
            config,
            maxGroupSize,
            maxGroupSize,
            Accelerator?.WarpSize ?? maxGroupSize,
            Accelerator?.MaxNumThreadsPerGroup ?? maxGroupSize,
            kernelName);

    /// <summary>
    /// Verifies that a kernel compiled by ILGPUC for the given accelerator type can
    /// be launched on this stream.
    /// </summary>
    /// <param name="kernelName">The name of the compiled kernel.</param>
    /// <param name="acceleratorType">
    /// The accelerator type the kernel was compiled for.
    /// </param>
    /// <exception cref="KernelNotCompiledException">
    /// The kernel was compiled for a different accelerator type.
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [NotInsideKernel, MustNotBeCalledByClient]
    public void VerifyCompiledKernel(string kernelName, AcceleratorType acceleratorType)
    {
        if (AcceleratorType != acceleratorType)
            ThrowKernelNotCompiled(kernelName, acceleratorType);
    }

    /// <summary>
    /// Returns the extent of one dimension of an implicitly grouped 2D or 3D
    /// launch. The launchers generated by ILGPUC run these launches in chunks over
    /// all their threads, so a dimension of a launch over long indices may exceed
    /// <see cref="int.MaxValue"/>.
    /// </summary>
    /// <remarks>
    /// The launch site computes the kernel configuration from the number of threads
    /// first, which rejects launches without threads, so an extent of 0 never
    /// reaches this method.
    /// </remarks>
    /// <param name="extent">The extent of one dimension of the launch.</param>
    /// <returns>The extent.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The extent is negative.
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [NotInsideKernel, MustNotBeCalledByClient]
    public static long GetLaunchDimension(long extent) =>
        extent >= 0
        ? extent
        : throw new ArgumentOutOfRangeException(
            nameof(extent),
            extent,
            string.Format(
                CultureInfo.CurrentCulture,
                RuntimeErrorMessages.LaunchDimensionOutOfRange,
                extent,
                long.MaxValue));

    /// <summary>
    /// Returns the number of threads <c>x * y</c> of an implicitly grouped 2D launch.
    /// The product is computed without overflow, as the extents of a launch over
    /// long indices may have a product beyond the range of <see cref="long"/>.
    /// </summary>
    /// <param name="x">The extent of the X dimension.</param>
    /// <param name="y">The extent of the Y dimension.</param>
    /// <returns>The number of threads of the launch.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// An extent is negative or the number of threads exceeds
    /// <see cref="long.MaxValue"/>.
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [NotInsideKernel, MustNotBeCalledByClient]
    public static long GetLaunchThreadCount(long x, long y) =>
        GetLaunchThreadCount(x, y, 1L);

    /// <summary>
    /// Returns the number of threads <c>x * y * z</c> of an implicitly grouped 3D
    /// launch. The product is computed without overflow, as the extents of a launch
    /// may have a product beyond the range of <see cref="long"/>.
    /// </summary>
    /// <param name="x">The extent of the X dimension.</param>
    /// <param name="y">The extent of the Y dimension.</param>
    /// <param name="z">The extent of the Z dimension.</param>
    /// <returns>The number of threads of the launch.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// An extent is negative or the number of threads exceeds
    /// <see cref="long.MaxValue"/>.
    /// </exception>
    [NotInsideKernel, MustNotBeCalledByClient]
    public static long GetLaunchThreadCount(long x, long y, long z)
    {
        // Each extent is at most long.MaxValue, so the product of two extents fits
        // into an Int128 and is checked before multiplying by the third extent. All
        // extents are validated first, and a launch of an empty extent has no
        // threads, whatever the other extents are
        long extentX = GetLaunchDimension(x);
        long extentY = GetLaunchDimension(y);
        long extentZ = GetLaunchDimension(z);
        if (extentX == 0 || extentY == 0 || extentZ == 0)
            return 0L;

        // The extent that makes the product exceed the range is the one reported
        var threadCount = (Int128)extentX * extentY;
        bool exceedsAtY = threadCount > long.MaxValue;
        if (!exceedsAtY)
            threadCount *= extentZ;
        if (threadCount > long.MaxValue)
        {
            throw new ArgumentOutOfRangeException(
                exceedsAtY ? nameof(y) : nameof(z),
                threadCount,
                string.Format(
                    CultureInfo.CurrentCulture,
                    RuntimeErrorMessages.LaunchThreadCountOutOfRange,
                    x,
                    y,
                    z,
                    long.MaxValue));
        }
        return (long)threadCount;
    }

    /// <summary>
    /// Verifies that a launch of a kernel compiled by ILGPUC with 32-bit launch
    /// indices fits a single launch of at most <see cref="MaxThreadsPerLaunch"/>
    /// threads.
    /// </summary>
    /// <param name="numThreads">The number of threads of the launch.</param>
    /// <param name="kernelName">The name of the compiled kernel.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The launch has more threads than a single launch.
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [NotInsideKernel, MustNotBeCalledByClient]
    public void VerifyThreadsPerLaunch(long numThreads, string kernelName)
    {
        if (numThreads > MaxThreadsPerLaunch)
        {
            throw new ArgumentOutOfRangeException(
                nameof(numThreads),
                numThreads,
                string.Format(
                    CultureInfo.CurrentCulture,
                    RuntimeErrorMessages.ThreadsPerLaunchExceeded,
                    kernelName,
                    numThreads,
                    MaxThreadsPerLaunch));
        }
    }

    /// <summary>
    /// Returns the runtime kernel of a kernel compiled by ILGPUC for the given
    /// accelerator type to launch it on this stream. The accelerator of this stream
    /// loads the kernel when it is launched first, unless it has tried to load it
    /// before.
    /// </summary>
    /// <typeparam name="TKernel">The accelerator-specific kernel type.</typeparam>
    /// <param name="compiledKernel">The compiled kernel to launch.</param>
    /// <param name="kernelName">The name of the compiled kernel.</param>
    /// <param name="acceleratorType">
    /// The accelerator type the kernel was compiled for.
    /// </param>
    /// <returns>The runtime kernel to launch.</returns>
    /// <exception cref="KernelNotCompiledException">
    /// The kernel was compiled for a different accelerator type.
    /// </exception>
    /// <exception cref="KernelLoadException">
    /// The accelerator of this stream could not load the kernel.
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [NotInsideKernel, MustNotBeCalledByClient]
    public TKernel GetCompiledKernel<TKernel>(
        CompiledKernel compiledKernel,
        string kernelName,
        AcceleratorType acceleratorType)
        where TKernel : Kernel
    {
        if (compiledKernel is null)
            throw new ArgumentNullException(nameof(compiledKernel));
        VerifyCompiledKernel(kernelName, acceleratorType);
        return Accelerator.AsNotNull().GetKernel<TKernel>(compiledKernel);
    }

    /// <summary>
    /// Returns the runtime kernel of the single-warp variant of a kernel compiled by
    /// ILGPUC for the given accelerator type to launch it on this stream, which the
    /// generated launcher calls for groups of at most one warp. The accelerator of
    /// this stream loads the variant when it is launched first, unless it has tried
    /// to load it before. If the variant cannot be loaded, it returns the runtime
    /// kernel of the compiled kernel, which runs every group.
    /// </summary>
    /// <typeparam name="TKernel">The accelerator-specific kernel type.</typeparam>
    /// <param name="variant">The single-warp variant to launch.</param>
    /// <param name="compiledKernel">The compiled kernel of the variant.</param>
    /// <param name="kernelName">The name of the compiled kernel.</param>
    /// <param name="acceleratorType">
    /// The accelerator type the kernel was compiled for.
    /// </param>
    /// <returns>The runtime kernel to launch.</returns>
    /// <exception cref="KernelNotCompiledException">
    /// The kernel was compiled for a different accelerator type.
    /// </exception>
    /// <exception cref="KernelLoadException">
    /// The accelerator of this stream could load neither the variant nor the kernel.
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [NotInsideKernel, MustNotBeCalledByClient]
    public TKernel GetCompiledKernelVariant<TKernel>(
        CompiledKernel variant,
        CompiledKernel compiledKernel,
        string kernelName,
        AcceleratorType acceleratorType)
        where TKernel : Kernel
    {
        if (variant is null)
            throw new ArgumentNullException(nameof(variant));
        if (compiledKernel is null)
            throw new ArgumentNullException(nameof(compiledKernel));
        VerifyCompiledKernel(kernelName, acceleratorType);
        return Accelerator.AsNotNull().GetKernelVariant<TKernel>(
            variant,
            compiledKernel);
    }

    /// <summary>
    /// Creates the exception reporting that a generic kernel compiled by ILGPUC is
    /// launched with type arguments it was not compiled for.
    /// </summary>
    /// <param name="kernelName">
    /// The name of the generic kernel including its type arguments.
    /// </param>
    /// <returns>The exception to throw.</returns>
    [NotInsideKernel, MustNotBeCalledByClient]
    public KernelNotCompiledException CreateKernelNotSpecializedException(
        string kernelName) =>
        new(
            kernelName,
            AcceleratorType,
            RuntimeErrorMessages.KernelNotCompiledTypeArguments);

    /// <summary>
    /// Returns the magic number <c>m</c> (low 32 bits) and shift <c>s</c> (high 32
    /// bits) with which implicitly grouped 2D and 3D kernels divide a 32-bit
    /// thread id <c>n</c> by an extent <c>d</c> of the launch:
    /// <c>n / d = (mulhi(n, m) + n) &gt;&gt; s</c>, with the sum in 33 bits.
    /// Kernels divide with the magic number only if the launch has fewer than
    /// 2^32 threads, so that every extent fits a <see cref="uint"/>; long
    /// launches with larger extents divide in 64 bits and get 1.
    /// </summary>
    /// <param name="divisor">The extent, at least 1.</param>
    /// <returns>The packed magic number and shift.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [NotInsideKernel, MustNotBeCalledByClient]
    public static long GetLaunchDivisorMagic(long divisor)
    {
        if (divisor <= 1 || divisor > uint.MaxValue)
            return 1L;
        int shift = 32 - BitOperations.LeadingZeroCount((uint)(divisor - 1));
        ulong magic = ((1UL << 32) * ((1UL << shift) - (ulong)divisor)) /
            (ulong)divisor + 1;
        return (long)((ulong)shift << 32 | (uint)magic);
    }

    /// <summary>
    /// Creates the exception reporting that a kernel compiled by ILGPUC for other
    /// accelerator types is launched on this stream.
    /// </summary>
    /// <param name="kernelName">The name of the compiled kernel.</param>
    /// <param name="acceleratorTypes">
    /// The accelerator types the kernel was compiled for.
    /// </param>
    /// <returns>The exception to throw.</returns>
    [NotInsideKernel, MustNotBeCalledByClient]
    public KernelNotCompiledException CreateKernelNotCompiledForAcceleratorException(
        string kernelName,
        params AcceleratorType[] acceleratorTypes) =>
        new(
            kernelName,
            AcceleratorType,
            string.Format(
                CultureInfo.CurrentCulture,
                RuntimeErrorMessages.KernelNotCompiledOtherAccelerator,
                string.Join(", ", acceleratorTypes),
                AcceleratorType));

    /// <summary>
    /// Throws the exception reporting that a kernel compiled for another accelerator
    /// type was launched on this stream.
    /// </summary>
    /// <param name="kernelName">The name of the compiled kernel.</param>
    /// <param name="acceleratorType">
    /// The accelerator type the kernel was compiled for.
    /// </param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowKernelNotCompiled(
        string kernelName,
        AcceleratorType acceleratorType) =>
        throw CreateKernelNotCompiledForAcceleratorException(
            kernelName,
            acceleratorType);

    #endregion
}
