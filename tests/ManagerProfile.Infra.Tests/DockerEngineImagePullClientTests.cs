using System.Net;
using System.Net.Sockets;
using System.Text;
using ManagerProfile.Core.Models;
using ManagerProfile.Infrastructure.Phones;

namespace ManagerProfile.Infra.Tests;

public sealed class DockerEngineImagePullClientTests
{
    [Fact]
    public void ResolveEndpoint_HandlesDefaultAndDockerHostVariants()
    {
        Assert.Equal(new DockerLocalEndpoint(DockerEndpointKind.UnixSocket, "/var/run/docker.sock"),
            DockerEngineImagePullClient.ResolveEndpoint(null, isWindows: false));

        Assert.Equal(new DockerLocalEndpoint(DockerEndpointKind.UnixSocket, "/run/user/1000/docker.sock"),
            DockerEngineImagePullClient.ResolveEndpoint("unix:///run/user/1000/docker.sock", isWindows: false));

        Assert.Equal(new DockerLocalEndpoint(DockerEndpointKind.NamedPipe, "docker_engine"),
            DockerEngineImagePullClient.ResolveEndpoint(null, isWindows: true));

        Assert.Equal(new DockerLocalEndpoint(DockerEndpointKind.NamedPipe, "custom_pipe"),
            DockerEngineImagePullClient.ResolveEndpoint("npipe:////./pipe/custom_pipe", isWindows: true));

        var remote = DockerEngineImagePullClient.ResolveEndpoint("tcp://192.168.1.10:2375", isWindows: false);
        Assert.False(remote.IsSupportedLocalEndpoint);
    }

    [Fact]
    public async Task PullImageAsync_StreamsNdjsonByteProgressAndSpeed()
    {
        var clock = new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);
        var ndjson = string.Join('\n',
        [
            """{"status":"Pulling from redroid/redroid","id":"12.0.0_64only-latest"}""",
            """{"status":"Pulling fs layer","id":"5c0109100969"}""",
            """{"status":"Downloading","id":"5c0109100969","progressDetail":{"current":52428800,"total":209715200}}""",
            """{"status":"Downloading","id":"5c0109100969","progressDetail":{"current":157286400,"total":209715200}}""",
            """{"status":"Extracting","id":"5c0109100969","progressDetail":{"current":104857600,"total":209715200}}""",
            """{"status":"Pull complete","id":"5c0109100969"}""",
            """{"status":"Status: Downloaded newer image for redroid/redroid:12.0.0_64only-latest"}""",
        ]) + "\n";

        var reqCount = 0;
        using var handler = new StubHandler(req =>
        {
            reqCount++;
            Assert.Equal(HttpMethod.Post, req.Method);
            Assert.Contains("/images/create", req.RequestUri!.AbsoluteUri, StringComparison.Ordinal);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ndjson, Encoding.UTF8, "application/json"),
            };
        });

        using var client = new DockerEngineImagePullClient(
            utcNowProvider: () =>
            {
                clock = clock.AddMilliseconds(500);
                return clock;
            },
            emitInterval: TimeSpan.Zero,
            httpMessageHandler: handler);

        var reported = new List<RedroidSetupProgress>();
        var result = await client.PullImageAsync("redroid/redroid:12.0.0_64only-latest", new SyncProgress<RedroidSetupProgress>(reported.Add));

        Assert.True(result.Success);
        Assert.Equal(1, reqCount);
        Assert.Contains(reported, r => r.Percentage is null); // initial Pulling fs layer is indeterminate
        Assert.Contains(reported, r => r.DownloadedBytes == 157_286_400L && r.TotalBytes == 209_715_200L);
        Assert.Contains(reported, r => r.SpeedBytesPerSecond is > 0);
        Assert.Equal(100d, reported.Last().Percentage);
    }

    [Fact]
    public async Task PullImageAsync_HandlesNdjsonError_HttpError_TransportFallback_AndCancellation()
    {
        // 1. NDJSON error -> hard failure, no CLI fallback.
        using var errHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"error":"manifest unknown"}""", Encoding.UTF8, "application/json"),
        });
        using var errClient = new DockerEngineImagePullClient(emitInterval: TimeSpan.Zero, httpMessageHandler: errHandler);
        var errRes = await errClient.PullImageAsync("bad/image:nope");
        Assert.False(errRes.Success);
        Assert.False(errRes.UsedFallbackNeeded);
        Assert.Contains("manifest unknown", errRes.Message, StringComparison.Ordinal);

        // 2. HTTP 404 -> hard failure, no CLI fallback.
        using var http404 = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            Content = new StringContent("""{"message":"repository does not exist"}""", Encoding.UTF8, "application/json"),
        });
        using var httpClient404 = new DockerEngineImagePullClient(emitInterval: TimeSpan.Zero, httpMessageHandler: http404);
        var res404 = await httpClient404.PullImageAsync("missing/repo:1");
        Assert.False(res404.Success);
        Assert.False(res404.UsedFallbackNeeded);
        Assert.Contains("HTTP 404", res404.Message, StringComparison.Ordinal);

        // 3. Transport socket failure -> signals UsedFallbackNeeded = true.
        using var sockHandler = new StubHandler(_ => throw new HttpRequestException("refused", new SocketException((int)SocketError.ConnectionRefused)));
        using var sockClient = new DockerEngineImagePullClient(httpMessageHandler: sockHandler);
        var sockRes = await sockClient.PullImageAsync("redroid/redroid:latest");
        Assert.False(sockRes.Success);
        Assert.True(sockRes.UsedFallbackNeeded);

        // 4. Remote DOCKER_HOST -> immediate UsedFallbackNeeded = true without network calls.
        using var remoteClient = new DockerEngineImagePullClient(
            dockerHostProvider: () => "tcp://10.0.0.5:2375",
            isWindowsPredicate: () => false);
        var remoteRes = await remoteClient.PullImageAsync("redroid/redroid:latest");
        Assert.False(remoteRes.Success);
        Assert.True(remoteRes.UsedFallbackNeeded);

        // 5. Missing unix socket file -> immediate UsedFallbackNeeded = true.
        using var missingSockClient = new DockerEngineImagePullClient(
            dockerHostProvider: () => "unix:///tmp/non-existent-mp.sock",
            isWindowsPredicate: () => false,
            socketFileExistsPredicate: _ => false);
        var missingSockRes = await missingSockClient.PullImageAsync("redroid/redroid:latest");
        Assert.False(missingSockRes.Success);
        Assert.True(missingSockRes.UsedFallbackNeeded);

        // 6. Cancellation mid-pull -> WasCancelled = true.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var cancelHandler = new StubHandler(_ => throw new TaskCanceledException("cancelled", null, cts.Token));
        using var cancelClient = new DockerEngineImagePullClient(httpMessageHandler: cancelHandler);
        var cancelRes = await cancelClient.PullImageAsync("redroid/redroid:latest", cancellationToken: cts.Token);
        Assert.False(cancelRes.Success);
        Assert.True(cancelRes.WasCancelled);
    }

    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }
}
