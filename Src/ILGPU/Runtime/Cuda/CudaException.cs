// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2017-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CudaException.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Runtime.CompilerServices;
using static ILGPU.Runtime.Cuda.CudaAPI;

namespace ILGPU.Runtime.Cuda;

/// <summary>
/// Represents a Cuda exception that can be thrown by the Cuda runtime.
/// </summary>
[Serializable]
public sealed class CudaException : AcceleratorException
{
    #region Instance

    /// <summary>
    /// Constructs a new Cuda exception.
    /// </summary>
    public CudaException() { }

    /// <summary>
    /// Constructs a new Cuda exception.
    /// </summary>
    /// <param name="error">The Cuda runtime error.</param>
    public CudaException(CudaError error)
        : base(CurrentAPI.GetErrorString(error))
    {
        Error = error.ToString();
    }

    /// <summary>
    /// Constructs a new Cuda exception.
    /// </summary>
    /// <param name="error">The Cuda runtime error.</param>
    /// <param name="expression">The Cuda runtime error expression.</param>
    public CudaException(CudaError error, string expression)
        : base(CurrentAPI.GetErrorString(error) + expression)
    {
        Error = error.ToString();
    }

    /// <summary>
    /// Constructs a new Cuda exception.
    /// </summary>
    /// <param name="message">The message that describes the error.</param>
    public CudaException(string message) : base(message) { }

    /// <summary>
    /// Constructs a new Cuda exception for the given error with the given message,
    /// without asking the Cuda driver for the message of the error.
    /// </summary>
    /// <param name="message">The message that describes the error.</param>
    /// <param name="error">The Cuda runtime error.</param>
    internal CudaException(string message, CudaError error) : base(message)
    {
        Error = error.ToString();
    }

    /// <summary>
    /// Constructs a new Cuda exception.
    /// </summary>
    /// <param name="message">
    /// The error message that explains the reason for the exception.
    /// </param>
    /// <param name="innerException">
    /// The exception that is the cause of the current exception, or a null reference
    /// if no inner exception is specified.
    /// </param>
    public CudaException(string message, Exception innerException)
        : base(message, innerException)
    { }

    #endregion

    #region Properties

    /// <summary>
    /// Returns the error.
    /// </summary>
    public string Error { get; } = "N/A";

    /// <summary>
    /// Returns <see cref="AcceleratorType.Cuda"/>.
    /// </summary>
    public override AcceleratorType AcceleratorType => AcceleratorType.Cuda;

    /// <summary>
    /// Returns true for <see cref="CudaError.CUDA_ERROR_OUT_OF_MEMORY"/> and
    /// <see cref="CudaError.CUDA_ERROR_LAUNCH_OUT_OF_RESOURCES"/>.
    /// </summary>
    internal override bool IsTransientFailure =>
        Error is nameof(CudaError.CUDA_ERROR_OUT_OF_MEMORY) or
            nameof(CudaError.CUDA_ERROR_LAUNCH_OUT_OF_RESOURCES);

    #endregion

    #region Methods

    /// <summary>
    /// Checks the given status and throws an exception in case of an error if
    /// <paramref name="disposing"/> is set to true. If it is set to false, the
    /// exception will be suppressed in all cases.
    /// </summary>
    /// <param name="disposing">
    /// True, if this function has been called by the dispose method, false otherwise.
    /// </param>
    /// <param name="cudaStatus">The Cuda status to check.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void VerifyDisposed(bool disposing, CudaError cudaStatus)
    {
        if (disposing)
            ThrowIfFailed(cudaStatus);
    }

    /// <summary>
    /// Checks the given status and throws an exception in case of an error.
    /// </summary>
    /// <param name="cudaStatus">The Cuda status to check.</param>
    /// <param name="expression">The expression that caused the error.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ThrowIfFailed(
        CudaError cudaStatus,
        [CallerArgumentExpression(nameof(cudaStatus))] string? expression = null)
    {
        expression = string.IsNullOrEmpty(expression) ? "" : " at " + expression;
        if (cudaStatus != CudaError.CUDA_SUCCESS)
            throw new CudaException(cudaStatus, expression);
    }

    #endregion
}
