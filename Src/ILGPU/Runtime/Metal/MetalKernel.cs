// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MetalKernel.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace ILGPU.Runtime.Metal;

/// <summary>
/// Represents a loaded Metal compute kernel backed by an MTLComputePipelineState.
/// </summary>
public sealed class MetalKernel : Kernel
{
    /// <summary>
    /// Creates a new Metal kernel by compiling the source and creating a
    /// compute pipeline state.
    /// </summary>
    /// <param name="accelerator">The parent Metal accelerator.</param>
    /// <param name="compiledKernel">The compiled kernel containing source code.</param>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "The cleanup must not hide the error of the load")]
    internal MetalKernel(
        MetalAccelerator accelerator,
        MetalCompiledKernel compiledKernel)
        : base(accelerator, compiledKernel)
    {
        // Releases the strings, errors and driver objects Metal autoreleases while
        // building the kernel, which would otherwise live until the thread exits
        using var autoreleasePool = MetalAutoreleasePool.Push();

        if (GetNullSafeLocalsWarning(compiledKernel, accelerator.Name) is
            string warning)
        {
            Trace.WriteLine(warning);
        }

        try
        {
            Load(accelerator.DeviceHandle, compiledKernel);
        }
        catch
        {
            // The kernel owns the library, function and pipeline state it creates
            // (the new... methods return retained objects) and releases them in
            // DisposeAcceleratorObject. Release the ones created before the failure
            // now instead of leaving them to the finalizer. A failure of the
            // cleanup must not replace the error of the load
            try
            {
                Dispose();
            }
            catch (Exception cleanupException)
            {
                Trace.WriteLine(
                    "Releasing a Metal kernel that failed to load failed: " +
                    cleanupException.Message);
            }
            throw;
        }
    }

    /// <summary>
    /// Loads the library and the function of the kernel and creates its compute
    /// pipeline state. Each handle is stored as soon as it exists, so that a failure
    /// releases the ones created before it.
    /// </summary>
    /// <param name="deviceHandle">The Metal device.</param>
    /// <param name="compiledKernel">The compiled kernel to load.</param>
    private void Load(IntPtr deviceHandle, MetalCompiledKernel compiledKernel)
    {
        // Load the Metal library — prefer pre-compiled binary, fall back
        // to runtime source compilation.
        LibraryPtr = LoadLibrary(compiledKernel, deviceHandle);

        // Get the kernel function by name.
        var nsName = MetalAPI.CreateNSString(compiledKernel.KernelName);
        try
        {
            var function = MetalAPI.NewFunctionWithName(LibraryPtr, nsName);
            MetalException.ThrowIfNull(
                function,
                IntPtr.Zero,
                MetalError.FunctionNotFound,
                $"Function '{compiledKernel.KernelName}' not found in " +
                "Metal library");
            FunctionPtr = function;
        }
        finally
        {
            MetalAPI.Release(nsName);
        }

        // Create the compute pipeline state.
        var pipelineState = MetalAPI.NewComputePipelineState(
            deviceHandle, FunctionPtr, out var pipelineError);
        if (pipelineState == IntPtr.Zero)
        {
            var errorMsg = MetalAPI.GetNSErrorDescription(pipelineError);
            Trace.WriteLine("Metal pipeline state creation failed:");
            Trace.WriteLine(errorMsg ?? ">> No error information available");
            throw new MetalException(
                MetalError.PipelineCreationFailed,
                $"Failed to create Metal pipeline state: {errorMsg}");
        }
        PipelineState = pipelineState;
    }

    /// <summary>
    /// The name of the virtual Metal device of macOS virtual machines, which
    /// places the first thread-private object of a kernel at address 0.
    /// </summary>
    private const string ParavirtualDeviceName = "Apple Paravirtual device";

    /// <summary>
    /// Returns a warning if the kernel may place a local at address 0 on the
    /// given device, where it compares equal to null, or null otherwise.
    /// </summary>
    /// <param name="compiledKernel">The compiled kernel to load.</param>
    /// <param name="deviceName">The name of the Metal device.</param>
    private static string? GetNullSafeLocalsWarning(
        MetalCompiledKernel compiledKernel,
        string deviceName) =>
        !compiledKernel.NullSafeLocals && deviceName == ParavirtualDeviceName
            ? $"Kernel '{compiledKernel.KernelName}' was compiled with " +
                "--metal-null-safe-locals false, but the Metal device " +
                $"'{deviceName}' places the first thread-private object of " +
                "a kernel at address 0, so a local array or the address of a " +
                "local may compare equal to null"
            : null;

    /// <summary>
    /// Loads a Metal library from binary data or source code.
    /// </summary>
    private static IntPtr LoadLibrary(
        MetalCompiledKernel compiledKernel,
        IntPtr deviceHandle)
    {
        // Try pre-compiled binary first (metallib)
        try
        {
            var binary = compiledKernel.GetCompiledBinary();
            if (binary.Length > 0)
            {
                var library = MetalAPI.NewLibraryWithData(
                    deviceHandle, binary.Span, out var error);
                if (library != IntPtr.Zero)
                    return library;

                var errorMsg = MetalAPI.GetNSErrorDescription(error);
                var msg = $"Metal binary library load failed " +
                    $"({binary.Length} bytes), lib=0x{library:X}, " +
                    $"err=0x{error:X}: {errorMsg}";
                Trace.WriteLine(msg);
                Console.Error.WriteLine(msg);
            }
        }
        catch (NotSupportedException)
        {
            // No binary available — fall through to source compilation
        }

        // Fall back to runtime source compilation
        var source = compiledKernel.GetSourceAsString();
        var nsSource = MetalAPI.CreateNSString(source);
        try
        {
            // Metal enables fast math by default; strict kernels opt out
            var options = MetalAPI.CreateCompileOptions(compiledKernel.FastMath);
            IntPtr library;
            IntPtr libraryError;
            try
            {
                library = MetalAPI.NewLibraryWithSource(
                    deviceHandle, nsSource, options, out libraryError);
            }
            finally
            {
                MetalAPI.Release(options);
            }
            if (library == IntPtr.Zero)
            {
                var errorMsg = MetalAPI.GetNSErrorDescription(libraryError);
                Trace.WriteLine("Metal library compilation failed:");
                Trace.WriteLine(
                    errorMsg ?? ">> No error information available");
                throw new MetalException(
                    MetalError.LibraryCompilationFailed,
                    $"Failed to compile Metal library: {errorMsg}");
            }
            return library;
        }
        finally
        {
            MetalAPI.Release(nsSource);
        }
    }

    /// <summary>
    /// Returns the Metal library handle.
    /// </summary>
    internal IntPtr LibraryPtr { get; private set; }

    /// <summary>
    /// Returns the Metal function handle.
    /// </summary>
    internal IntPtr FunctionPtr { get; private set; }

    /// <summary>
    /// Returns the Metal compute pipeline state handle.
    /// </summary>
    public IntPtr PipelineState { get; private set; }

    /// <inheritdoc/>
    protected override void DisposeAcceleratorObject(bool disposing)
    {
        // Releases the objects Metal autoreleases while deallocating the pipeline
        // state, such as an allocator of the driver of the Apple Paravirtual device
        // (macOS virtual machines); kernels are disposed after the pool of the
        // accelerator
        using var autoreleasePool = MetalAutoreleasePool.Push();
        if (PipelineState != IntPtr.Zero)
        {
            MetalAPI.Release(PipelineState);
            PipelineState = IntPtr.Zero;
        }

        if (FunctionPtr != IntPtr.Zero)
        {
            MetalAPI.Release(FunctionPtr);
            FunctionPtr = IntPtr.Zero;
        }

        if (LibraryPtr != IntPtr.Zero)
        {
            MetalAPI.Release(LibraryPtr);
            LibraryPtr = IntPtr.Zero;
        }
    }
}
