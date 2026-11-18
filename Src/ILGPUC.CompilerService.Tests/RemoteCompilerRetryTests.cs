// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RemoteCompilerRetryTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System.Net;
using System.Net.Http.Json;
using System.Text;
using ILGPUC.Compilers;

namespace ILGPUC.CompilerService.Tests;

/// <summary>
/// Pins which compile requests <see cref="RemoteCompilerManager"/> retries: requests
/// that got no response (connection refused or reset) are retried, while every
/// response of the service, such as 400 <c>INVALID_FLAGS</c>, is reported after a
/// single request.
/// </summary>
public sealed class RemoteCompilerRetryTests
{
    /// <summary>
    /// Answers each request with the next response of a list and counts the requests.
    /// </summary>
    private sealed class ScriptedHandler(
        params Func<HttpRequestMessage, HttpResponseMessage>[] responses)
        : HttpMessageHandler
    {
        private int _requestCount;

        public int RequestCount => _requestCount;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            int index = Interlocked.Increment(ref _requestCount) - 1;
            return Task.FromResult(responses[Math.Min(index, responses.Length - 1)](
                request));
        }
    }

    private static readonly Uri BaseUrl = new("http://compiler-service.test/");

    private static CompileRequest CreateRequest() => new()
    {
        SourceCode = $"// retry test {Guid.NewGuid()}",
        Target = CompilationTarget.Hip,
        ExtraFlags = "--offload-arch=gfx1100 -o /tmp/x",
    };

    private static HttpResponseMessage InvalidFlags(HttpRequestMessage _) => new(
        HttpStatusCode.BadRequest)
    {
        Content = new StringContent(
            "{\"success\":false,\"error\":{\"code\":\"INVALID_FLAGS\"," +
            "\"message\":\"Compiler flag '-o' is not allowed for target Hip.\"}}",
            Encoding.UTF8,
            "application/json"),
    };

    [Fact]
    public async Task Compile_RejectedWithInvalidFlags_IsNotRetried()
    {
        var handler = new ScriptedHandler(InvalidFlags);
        var manager = new RemoteCompilerManager(BaseUrl, new HttpClient(handler));

        var result = await manager.CompileAsync(CreateRequest(), CancellationToken.None);

        Assert.Equal(1, handler.RequestCount);
        Assert.False(result.Success);
        Assert.Equal(
            "Remote compiler service rejected the request: INVALID_FLAGS: " +
            "Compiler flag '-o' is not allowed for target Hip.",
            result.StdErr);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Compile_ErrorResponse_IsNotRetried(HttpStatusCode statusCode)
    {
        var handler = new ScriptedHandler(_ => new HttpResponseMessage(statusCode));
        var manager = new RemoteCompilerManager(BaseUrl, new HttpClient(handler));

        var result = await manager.CompileAsync(CreateRequest(), CancellationToken.None);

        Assert.Equal(1, handler.RequestCount);
        Assert.False(result.Success);
        Assert.StartsWith("Remote compiler service request failed: ", result.StdErr);
    }

    [Fact]
    public async Task Compile_ConnectionError_IsRetried()
    {
        var request = CreateRequest();
        var handler = new ScriptedHandler(
            _ => throw new HttpRequestException(
                HttpRequestError.ConnectionError,
                "Connection refused"),
            _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new CompilationResult
                {
                    Success = true,
                    Output = "AA==",
                    Target = request.Target,
                    OutputType = request.OutputType,
                }),
            });
        var manager = new RemoteCompilerManager(BaseUrl, new HttpClient(handler));

        var result = await manager.CompileAsync(request, CancellationToken.None);

        Assert.Equal(2, handler.RequestCount);
        Assert.True(result.Success, result.StdErr);
    }
}
