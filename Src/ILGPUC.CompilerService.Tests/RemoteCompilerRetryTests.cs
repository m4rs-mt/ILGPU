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
/// that got no response (connection refused or reset) are retried a bounded number
/// of times, while every response of the service, such as 400 <c>INVALID_FLAGS</c>,
/// and every other transport failure, such as a DNS error, is reported after a single
/// request. Once the retries are exhausted, requests fail fast for a limited time.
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

    /// <summary>
    /// A clock that only advances when told to.
    /// </summary>
    private sealed class ManualTimeProvider : TimeProvider
    {
        private long _timestamp = 1;

        public override long TimestampFrequency => 1000;

        public override long GetTimestamp() => Interlocked.Read(ref _timestamp);

        public void Advance(TimeSpan span) =>
            Interlocked.Add(ref _timestamp, (long)(span.TotalSeconds * 1000));
    }

    private static readonly TimeSpan FailFastWindow = TimeSpan.FromSeconds(30);

    private static HttpRequestException ConnectionRefused() => new(
        HttpRequestError.ConnectionError,
        "Connection refused");

    private static HttpResponseMessage Success(HttpRequestMessage _) => new(
        HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new CompilationResult
        {
            Success = true,
            Output = "AA==",
            Target = CompilationTarget.Hip,
            OutputType = default,
        }),
    };

    /// <summary>
    /// Creates a manager that retries twice without waiting.
    /// </summary>
    private static RemoteCompilerManager CreateManager(
        HttpMessageHandler handler,
        TimeProvider timeProvider) =>
        new(
            BaseUrl,
            new HttpClient(handler),
            [TimeSpan.Zero, TimeSpan.Zero],
            FailFastWindow,
            timeProvider);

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

    [Theory]
    [InlineData(HttpRequestError.ConnectionError)]
    [InlineData(HttpRequestError.ResponseEnded)]
    public async Task Compile_ConnectionLevelError_IsRetried(HttpRequestError error)
    {
        var request = CreateRequest();
        var handler = new ScriptedHandler(
            _ => throw new HttpRequestException(error, "Connection failed"),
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
        var manager = CreateManager(handler, new ManualTimeProvider());

        var result = await manager.CompileAsync(request, CancellationToken.None);

        Assert.Equal(2, handler.RequestCount);
        Assert.True(result.Success, result.StdErr);
    }

    [Theory]
    [InlineData(HttpRequestError.NameResolutionError)]
    [InlineData(HttpRequestError.SecureConnectionError)]
    [InlineData(HttpRequestError.Unknown)]
    public async Task Compile_NonTransientTransportError_IsNotRetried(
        HttpRequestError error)
    {
        var handler = new ScriptedHandler(
            _ => throw new HttpRequestException(error, "failed"));
        var manager = CreateManager(handler, new ManualTimeProvider());

        var result = await manager.CompileAsync(CreateRequest(), CancellationToken.None);

        Assert.Equal(1, handler.RequestCount);
        Assert.False(result.Success);
    }

    [Fact]
    public async Task Compile_ConnectionErrorsExhaustRetries_FailsAfterAllAttempts()
    {
        var handler = new ScriptedHandler(_ => throw ConnectionRefused());
        var manager = CreateManager(handler, new ManualTimeProvider());

        var result = await manager.CompileAsync(CreateRequest(), CancellationToken.None);

        // The first attempt plus one retry per delay
        Assert.Equal(3, handler.RequestCount);
        Assert.False(result.Success);
        Assert.StartsWith("Remote compiler service request failed: ", result.StdErr);
    }

    [Fact]
    public async Task Compile_AfterExhaustedRetries_FailsFastForTheWindow()
    {
        var handler = new ScriptedHandler(_ => throw ConnectionRefused());
        var time = new ManualTimeProvider();
        var manager = CreateManager(handler, time);

        await manager.CompileAsync(CreateRequest(), CancellationToken.None);
        Assert.Equal(3, handler.RequestCount);

        time.Advance(FailFastWindow - TimeSpan.FromSeconds(1));
        var result = await manager.CompileAsync(CreateRequest(), CancellationToken.None);

        Assert.Equal(4, handler.RequestCount);
        Assert.False(result.Success);
    }

    [Fact]
    public async Task Compile_AfterTheFailFastWindow_RetriesAgain()
    {
        var handler = new ScriptedHandler(_ => throw ConnectionRefused());
        var time = new ManualTimeProvider();
        var manager = CreateManager(handler, time);

        await manager.CompileAsync(CreateRequest(), CancellationToken.None);
        time.Advance(FailFastWindow + TimeSpan.FromSeconds(1));
        await manager.CompileAsync(CreateRequest(), CancellationToken.None);

        Assert.Equal(6, handler.RequestCount);
    }

    [Fact]
    public async Task Compile_AfterSuccess_RetriesAgain()
    {
        var down = true;
        var handler = new ScriptedHandler(
            r => down ? throw ConnectionRefused() : Success(r));
        var time = new ManualTimeProvider();
        var manager = CreateManager(handler, time);

        // Exhaust the retries, then let the service come back within the window
        await manager.CompileAsync(CreateRequest(), CancellationToken.None);
        down = false;
        var result = await manager.CompileAsync(CreateRequest(), CancellationToken.None);
        Assert.True(result.Success, result.StdErr);
        Assert.Equal(4, handler.RequestCount);

        // A later outage is retried in full again, although no time has passed
        down = true;
        await manager.CompileAsync(CreateRequest(), CancellationToken.None);
        Assert.Equal(7, handler.RequestCount);
    }
}
