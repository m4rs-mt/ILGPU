// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RemoteCompilerManager.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

#pragma warning disable CA1031 // Do not catch general exception types

namespace ILGPUC.Compilers;

/// <summary>
/// An <see cref="ICompilerManager"/> that forwards compilation requests to a remote
/// ILGPUC.CompilerService instance over HTTP.
/// </summary>
public sealed class RemoteCompilerManager : ICompilerManager
{
    private const string CompileEndpoint = "api/v1/compile";
    private const string CapabilitiesEndpoint = "api/v1/capabilities";

    private readonly HttpClient _httpClient;

    /// <summary>
    /// Returns the base URL this manager forwards requests to.
    /// </summary>
    public Uri BaseUrl { get; }

    /// <summary>
    /// Initializes a new <see cref="RemoteCompilerManager"/> that sends requests to
    /// the given base URL.
    /// </summary>
    /// <param name="baseUrl">The base URL of the remote compiler service.</param>
    public RemoteCompilerManager(Uri baseUrl)
        : this(baseUrl, new HttpClient())
    { }

    /// <summary>
    /// Initializes a new <see cref="RemoteCompilerManager"/> with an explicit
    /// <see cref="HttpClient"/> instance (useful for testing or DI).
    /// </summary>
    /// <param name="baseUrl">The base URL of the remote compiler service.</param>
    /// <param name="httpClient">The HTTP client to use for requests.</param>
    public RemoteCompilerManager(Uri baseUrl, HttpClient httpClient)
    {
        BaseUrl = baseUrl;
        _httpClient = httpClient;
        _httpClient.BaseAddress = baseUrl;
    }

    /// <inheritdoc/>
    public async Task<CompilationResult> CompileAsync(
        CompileRequest request,
        CancellationToken ct)
    {

        try
        {
            var response = await _httpClient
                .PostAsJsonAsync(CompileEndpoint, request, ct)
                .ConfigureAwait(false);

            // A rejected request (such as INVALID_FLAGS) fails with the reason the
            // service gives, which retrying the same request cannot change
            if (response.StatusCode == HttpStatusCode.BadRequest &&
                await ReadErrorAsync(response, ct).ConfigureAwait(false) is { } error)
            {
                return new CompilationResult
                {
                    Success = false,
                    StdErr = $"Remote compiler service rejected the request: {error}",
                    ExitCode = -1,
                    Target = request.Target,
                    OutputType = request.OutputType,
                };
            }

            response.EnsureSuccessStatusCode();

            var result = await response.Content
                .ReadFromJsonAsync<CompilationResult>(ct)
                .ConfigureAwait(false);

            return result ?? new CompilationResult
            {
                Success = false,
                StdErr = "Remote compiler service returned an empty response.",
                ExitCode = -1,
                Target = request.Target,
                OutputType = request.OutputType,
            };
        }
        catch (Exception ex)
        {
            return new CompilationResult
            {
                Success = false,
                StdErr = $"Remote compiler service request failed: {ex.Message}",
                ExitCode = -1,
                Target = request.Target,
                OutputType = request.OutputType,
            };
        }
    }

    /// <summary>
    /// Returns the error of a response with the error body of the compiler service
    /// (<c>{"error": {"code": ..., "message": ...}}</c>) as <c>"code: message"</c>,
    /// or <c>null</c> if the response has no such body.
    /// </summary>
    /// <param name="response">The response of the compiler service.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    private static async Task<string?> ReadErrorAsync(
        HttpResponseMessage response,
        CancellationToken ct)
    {
        try
        {
            using var body = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false),
                cancellationToken: ct).ConfigureAwait(false);
            if (body.RootElement.ValueKind != JsonValueKind.Object ||
                !body.RootElement.TryGetProperty("error", out var error) ||
                error.ValueKind != JsonValueKind.Object ||
                !error.TryGetProperty("message", out var message) ||
                message.ValueKind != JsonValueKind.String)
            {
                return null;
            }
            return error.TryGetProperty("code", out var code) &&
                code.ValueKind == JsonValueKind.String
                ? $"{code.GetString()}: {message.GetString()}"
                : message.GetString();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <inheritdoc/>
    public async Task<CompilationCapabilities> GetCapabilitiesAsync(CancellationToken ct)
    {
        try
        {
            var capabilities = await _httpClient
                .GetFromJsonAsync<CompilationCapabilities>(CapabilitiesEndpoint, ct)
                .ConfigureAwait(false);

            return capabilities ?? new CompilationCapabilities { Compilers = [] };
        }
        catch
        {
            return new CompilationCapabilities { Compilers = [] };
        }
    }
}

#pragma warning restore CA1031 // Do not catch general exception types
