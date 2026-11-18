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

    /// <summary>
    /// Delays between retries of compile requests that failed at the transport
    /// level (connection refused or reset). This rides through a restart of the
    /// service container, e.g. after a failed health check (see Src/docker/run.sh).
    /// </summary>
    private static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(4),
        TimeSpan.FromSeconds(8),
        TimeSpan.FromSeconds(16),
        TimeSpan.FromSeconds(30),
    ];

    private readonly HttpClient _httpClient;

    /// <summary>
    /// Set once a request has exhausted all retries and cleared by the next
    /// successful request. While set, requests are not retried so that an
    /// unreachable service fails fast instead of delaying every request.
    /// </summary>
    private volatile bool _unreachable;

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
            using var response = await PostWithRetryAsync(request, ct)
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
    /// Posts the given compile request and retries it while it fails at the transport
    /// level, waiting <see cref="RetryDelays"/> between the attempts.
    /// </summary>
    /// <param name="request">The compile request to post.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>
    /// The first response of the service, whatever its status code. Responses are
    /// never retried: the service rejects the same request again for the same
    /// reason, such as with 400 INVALID_FLAGS, so the caller reports it right away.
    /// </returns>
    private async Task<HttpResponseMessage> PostWithRetryAsync(
        CompileRequest request,
        CancellationToken ct)
    {
        for (int attempt = 0; ; ++attempt)
        {
            try
            {
                var response = await _httpClient
                    .PostAsJsonAsync(CompileEndpoint, request, ct)
                    .ConfigureAwait(false);
                _unreachable = false;
                return response;
            }
            catch (HttpRequestException ex) when (ex.StatusCode is null && !_unreachable)
            {
                // No response arrived (connection refused or reset). Compilation is
                // idempotent, so retrying is safe
                if (attempt >= RetryDelays.Length)
                {
                    _unreachable = true;
                    throw;
                }
                await Task.Delay(RetryDelays[attempt], ct).ConfigureAwait(false);
            }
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
