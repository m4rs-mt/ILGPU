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

        var deviceHandle = accelerator.DeviceHandle;
        try
        {
            PipelineState = CreatePipelineState(
                compiledKernel,
                () => CreateOptimizedPipelineState(deviceHandle, compiledKernel),
                () => CreateUnoptimizedPipelineState(deviceHandle, compiledKernel));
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
    /// The result of an attempt to create the pipeline state of a kernel.
    /// </summary>
    /// <param name="State">The pipeline state, or zero if the attempt failed.</param>
    /// <param name="Domain">The domain of the error.</param>
    /// <param name="Code">The code of the error.</param>
    /// <param name="Description">The description of the error.</param>
    internal readonly record struct PipelineAttempt(
        IntPtr State,
        string? Domain = null,
        long Code = 0,
        string? Description = null)
    {
        /// <summary>
        /// Returns true if the attempt failed in Apple's GPU compiler.
        /// </summary>
        public bool FailedInGPUCompiler =>
            State == IntPtr.Zero && IsGPUCompilerError(Domain, Code);
    }

    /// <summary>
    /// The error code of a crash of Apple's GPU compiler service.
    /// </summary>
    internal const long GPUCompilerCrashCode = 2;

    /// <summary>
    /// The error code of an internal error of Apple's GPU compiler.
    /// </summary>
    internal const long GPUCompilerInternalErrorCode = 3;

    /// <summary>
    /// Creates the pipeline state of a kernel. When Apple's GPU compiler fails,
    /// a crash of its service is retried once with optimizations, and then the
    /// kernel is compiled again without optimizations from its embedded source.
    /// Only after an internal compiler error, which the kernel causes, do later
    /// loads compile the kernel without optimizations right away; a crash of
    /// the service can also come from memory pressure.
    /// </summary>
    /// <param name="compiledKernel">The compiled kernel to load.</param>
    /// <param name="createOptimized">
    /// Creates the pipeline state from the optimized kernel.
    /// </param>
    /// <param name="createUnoptimized">
    /// Creates the pipeline state from the embedded source compiled without
    /// optimizations, or returns null if the kernel embeds no source.
    /// </param>
    /// <returns>The pipeline state.</returns>
    internal static IntPtr CreatePipelineState(
        MetalCompiledKernel compiledKernel,
        Func<PipelineAttempt> createOptimized,
        Func<PipelineAttempt?> createUnoptimized)
    {
        var kernelName = compiledKernel.KernelName;
        string? unoptimizedError = null;
        if (compiledKernel.LoadsUnoptimized)
        {
            Trace.WriteLine(
                $"Compiling Metal kernel '{kernelName}' without optimizations " +
                "right away, as the GPU compiler failed on it before");
            PipelineAttempt? unoptimized;
            try
            {
                unoptimized = createUnoptimized();
            }
            catch (MetalException e)
            {
                unoptimized = new PipelineAttempt(
                    IntPtr.Zero,
                    Description: e.Message);
            }
            if (unoptimized is PipelineAttempt first)
            {
                if (first.State != IntPtr.Zero)
                    return first.State;

                // The kernel may fail without optimizations on this accelerator
                // only, so the optimized kernel gets its chance as well
                unoptimizedError = first.Description ?? string.Empty;
                Trace.WriteLine(
                    $"Compiling Metal kernel '{kernelName}' without " +
                    "optimizations failed, trying it with optimizations: " +
                    unoptimizedError);
            }
        }

        var attempt = createOptimized();
        if (attempt.State != IntPtr.Zero)
            return attempt.State;
        if (attempt.FailedInGPUCompiler && attempt.Code == GPUCompilerCrashCode)
        {
            // The crash of the compiler service may be transient
            Trace.WriteLine(
                $"The GPU compiler crashed while creating the Metal pipeline " +
                $"state of kernel '{kernelName}', trying again: " +
                attempt.Description);
            attempt = createOptimized();
            if (attempt.State != IntPtr.Zero)
                return attempt.State;
        }
        if (!attempt.FailedInGPUCompiler || unoptimizedError is not null)
        {
            // Either an error that compiling without optimizations does not
            // fix, or the kernel failed without optimizations already
            throw CreatePipelineException(
                attempt.Description,
                retryError: unoptimizedError);
        }

        // Apple's GPU compiler fails on some valid kernels that it compiles
        // without optimizations, so retry once without them
        Trace.WriteLine(
            $"Metal pipeline state creation of kernel '{kernelName}' failed " +
            "in the GPU compiler, compiling it again without optimizations: " +
            attempt.Description);
        if (createUnoptimized() is not PipelineAttempt retry)
            throw CreatePipelineException(attempt.Description, needsSource: true);
        if (retry.State == IntPtr.Zero)
        {
            throw CreatePipelineException(
                attempt.Description,
                retryError: retry.Description ?? string.Empty);
        }
        if (attempt.Code == GPUCompilerInternalErrorCode)
            compiledKernel.LoadsUnoptimized = true;
        return retry.State;
    }

    /// <summary>
    /// Creates the pipeline state from the optimized kernel of the binary or
    /// the source, loading the library and the function on first use.
    /// </summary>
    private PipelineAttempt CreateOptimizedPipelineState(
        IntPtr deviceHandle,
        MetalCompiledKernel compiledKernel)
    {
        if (_loadedUnoptimized)
        {
            // A failed attempt without optimizations left its library behind
            ReleaseLibrary();
            _loadedUnoptimized = false;
        }
        if (LibraryPtr == IntPtr.Zero)
        {
            LibraryPtr = LoadLibrary(compiledKernel, deviceHandle);
            FunctionPtr = GetFunction(LibraryPtr, compiledKernel.KernelName);
        }
        return NewPipelineState(deviceHandle, FunctionPtr);
    }

    /// <summary>
    /// Creates the pipeline state from the embedded source compiled without
    /// optimizations, which replaces the library and the function, or returns
    /// null if the kernel embeds no source.
    /// </summary>
    private PipelineAttempt? CreateUnoptimizedPipelineState(
        IntPtr deviceHandle,
        MetalCompiledKernel compiledKernel)
    {
        if (GetSource(compiledKernel) is not string source ||
            AddOptNoneAttribute(source, compiledKernel.KernelName) is not
            string unoptimizedSource)
        {
            return null;
        }

        ReleaseLibrary();
        _loadedUnoptimized = true;
        LibraryPtr = CompileLibrary(
            unoptimizedSource,
            compiledKernel.FastMath,
            compiledKernel.EnableLogging,
            deviceHandle);
        FunctionPtr = GetFunction(LibraryPtr, compiledKernel.KernelName);
        return NewPipelineState(deviceHandle, FunctionPtr);
    }

    /// <summary>
    /// Releases the library and the function, which may not exist yet.
    /// </summary>
    private void ReleaseLibrary()
    {
        if (FunctionPtr != IntPtr.Zero)
            MetalAPI.Release(FunctionPtr);
        FunctionPtr = IntPtr.Zero;
        if (LibraryPtr != IntPtr.Zero)
            MetalAPI.Release(LibraryPtr);
        LibraryPtr = IntPtr.Zero;
    }

    /// <summary>
    /// Creates the pipeline state of a function.
    /// </summary>
    private static PipelineAttempt NewPipelineState(
        IntPtr deviceHandle,
        IntPtr function)
    {
        // As every NSError out parameter of Cocoa, the error is autoreleased
        // and must not be released here
        var state = MetalAPI.NewComputePipelineState(
            deviceHandle,
            function,
            out var error);
        return state != IntPtr.Zero
            ? new(state)
            : new(
                state,
                MetalAPI.GetNSErrorDomain(error),
                MetalAPI.GetNSErrorCode(error),
                MetalAPI.GetNSErrorDescription(error));
    }

    /// <summary>
    /// Writes the message of a failed pipeline state creation to the trace and
    /// returns an exception with it.
    /// </summary>
    private static MetalException CreatePipelineException(
        string? error,
        bool needsSource = false,
        string? retryError = null)
    {
        var message = GetPipelineErrorMessage(error, needsSource, retryError);
        Trace.WriteLine(message);
        return new MetalException(MetalError.PipelineCreationFailed, message);
    }

    /// <summary>
    /// Returns the message of a failed pipeline state creation.
    /// </summary>
    /// <param name="error">The description of the error.</param>
    /// <param name="needsSource">
    /// True if Apple's GPU compiler failed on a kernel without embedded source,
    /// which the runtime would compile again without optimizations.
    /// </param>
    /// <param name="retryError">
    /// The description of the error of the kernel compiled again without
    /// optimizations, or null if it was not compiled again.
    /// </param>
    internal static string GetPipelineErrorMessage(
        string? error,
        bool needsSource,
        string? retryError = null) =>
        $"Failed to create Metal pipeline state: {error}" +
        (needsSource
            ? " The kernel embeds no source to compile again without " +
                "optimizations; compile it with --embed-source (the MSBuild " +
                "property ILGPUEmbedSource) to retry automatically."
            : string.Empty) +
        (retryError is not null
            ? " Compiled again without optimizations, it failed too: " +
                (string.IsNullOrWhiteSpace(retryError)
                    ? "(no description)"
                    : retryError)
            : string.Empty);

    /// <summary>
    /// The attribute that disables the optimizations of a Metal function.
    /// </summary>
    internal const string OptNoneAttribute = "[[clang::optnone]]";

    /// <summary>
    /// Returns true if the given error domain and code of a failed pipeline
    /// state creation belong to an error of Apple's GPU compiler: an internal
    /// compiler error (code 3) or a crash of the compiler service (code 2).
    /// </summary>
    /// <param name="domain">The domain of the error.</param>
    /// <param name="code">The code of the error.</param>
    internal static bool IsGPUCompilerError(string? domain, long code) =>
        domain is not null &&
        domain.StartsWith("AGXMetalG", StringComparison.Ordinal) &&
        code is 2 or 3;

    /// <summary>
    /// Returns the given Metal source with <see cref="OptNoneAttribute"/> on
    /// the definition of the kernel function, or null if the source does not
    /// define the kernel function. The Metal backend emits the kernel
    /// function as <c>kernel void name(</c> at the start of a line.
    /// </summary>
    /// <param name="source">The Metal source of the kernel.</param>
    /// <param name="kernelName">The name of the kernel function.</param>
    internal static string? AddOptNoneAttribute(string source, string kernelName)
    {
        var definition = $"kernel void {kernelName}(";
        for (
            int index = source.IndexOf(definition, StringComparison.Ordinal);
            index >= 0;
            index = source.IndexOf(
                definition,
                index + definition.Length,
                StringComparison.Ordinal))
        {
            if (index == 0 || source[index - 1] == '\n')
                return source.Insert(index, OptNoneAttribute + " ");
        }
        return null;
    }

    /// <summary>
    /// Returns the embedded source of the given kernel, or null if the kernel
    /// embeds only a binary.
    /// </summary>
    /// <param name="compiledKernel">The compiled kernel to load.</param>
    private static string? GetSource(MetalCompiledKernel compiledKernel)
    {
        try
        {
            return compiledKernel.GetSourceAsString();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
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
        return CompileLibrary(
            compiledKernel.GetSourceAsString(),
            compiledKernel.FastMath,
            compiledKernel.EnableLogging,
            deviceHandle);
    }

    /// <summary>
    /// Compiles a Metal library from source code.
    /// </summary>
    private static IntPtr CompileLibrary(
        string source,
        bool fastMath,
        bool enableLogging,
        IntPtr deviceHandle)
    {
        var nsSource = MetalAPI.CreateNSString(source);
        try
        {
            // Metal enables fast math by default; strict kernels opt out
            var options = MetalAPI.CreateCompileOptions(fastMath, enableLogging);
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
    /// Gets the kernel function of a Metal library by name.
    /// </summary>
    private static IntPtr GetFunction(IntPtr library, string kernelName)
    {
        var nsName = MetalAPI.CreateNSString(kernelName);
        try
        {
            var function = MetalAPI.NewFunctionWithName(library, nsName);
            MetalException.ThrowIfNull(
                function,
                IntPtr.Zero,
                MetalError.FunctionNotFound,
                $"Function '{kernelName}' not found in Metal library");
            return function;
        }
        finally
        {
            MetalAPI.Release(nsName);
        }
    }

    /// <summary>
    /// True if the library and the function come from the embedded source
    /// compiled without optimizations.
    /// </summary>
    private bool _loadedUnoptimized;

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
