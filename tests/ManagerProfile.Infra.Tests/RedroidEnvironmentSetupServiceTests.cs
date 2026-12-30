using System.Net;
using System.Text;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Infrastructure.Phones;

namespace ManagerProfile.Infra.Tests;

public sealed class RedroidEnvironmentSetupServiceTests
{
    [Fact]
    public async Task EnsureEnvironmentReadyAsync_WhenDockerBinderAndImageReady_SkipsPullAndSetup()
    {
        var calls = new List<string>();
        var runner = new FakeStreamingCommandRunner((file, args, _, _, _) =>
        {
            calls.Add($"{file} {string.Join(' ', args)}");
            if (file == "docker" && args[0] == "--version") return Ok("Docker version 27.1.1");
            if (file == "docker" && args[0] == "info") return Ok("27.1.1");
            if (file == "docker" && args[0] == "image" && args[1] == "inspect") return Ok("sha256:abc");
            return Fail($"unexpected: {file}");
        });

        using var http = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var svc = new RedroidEnvironmentSetupService(
            runner,
            http,
            isLinuxPredicate: () => true,
            isWindowsPredicate: () => false,
            binderExistsPredicate: () => true,
            directoryWritableProbe: _ => true);

        var settings = new RedroidProviderSettings();
        Assert.False(await svc.NeedsInteractiveSetupAsync(settings));

        var result = await svc.EnsureEnvironmentReadyAsync(settings);
        Assert.True(result.Success);
        Assert.False(result.RequiredEnvironmentSetup);
        Assert.DoesNotContain(calls, c => c.Contains("pull", StringComparison.Ordinal));
        Assert.DoesNotContain(calls, c => c.Contains("modprobe", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EnsureEnvironmentReadyAsync_WhenImageMissing_StreamsPullWithAscendingProgress()
    {
        var events = new List<RedroidSetupProgress>();
        var progress = new SyncProgress<RedroidSetupProgress>(events.Add);
        var runner = new FakeStreamingCommandRunner((file, args, onOut, onErr, _) =>
        {
            if (args[0] == "--version") return Ok("Docker version 27.1.1");
            if (args[0] == "info") return Ok("27.1.1");
            if (args[0] == "image" && args[1] == "inspect") return Fail("No such image");
            if (args[0] == "pull")
            {
                onOut?.Invoke("aaaaaaaaaaaa: Pulling fs layer");
                onOut?.Invoke("bbbbbbbbbbbb: Pulling fs layer");
                onOut?.Invoke("aaaaaaaaaaaa: Downloading [==> ]  25MB/100MB");
                onErr?.Invoke("bbbbbbbbbbbb: Downloading [=====> ]  50MB/100MB");
                onOut?.Invoke("aaaaaaaaaaaa: Download complete");
                onOut?.Invoke("aaaaaaaaaaaa: Pull complete");
                onOut?.Invoke("bbbbbbbbbbbb: Download complete");
                onOut?.Invoke("bbbbbbbbbbbb: Pull complete");
                onOut?.Invoke("Status: Downloaded newer image for redroid/redroid:12.0.0_64only-latest");
                return Ok("done");
            }

            return Fail($"unexpected: {file}");
        });

        using var http = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var svc = new RedroidEnvironmentSetupService(
            runner,
            http,
            isLinuxPredicate: () => true,
            isWindowsPredicate: () => false,
            binderExistsPredicate: () => true,
            directoryWritableProbe: _ => true);

        var settings = new RedroidProviderSettings();
        Assert.True(await svc.NeedsInteractiveSetupAsync(settings));

        var result = await svc.EnsureEnvironmentReadyAsync(settings, progress);
        Assert.True(result.Success);
        Assert.True(result.RequiredEnvironmentSetup);

        var pullEvents = events.Where(e => e.Stage == RedroidSetupStage.PullingImage).ToList();
        Assert.Contains(pullEvents, e => e.Percentage is null); // initial phase is indeterminate, never static 0%

        var pullPercentages = pullEvents
            .Where(e => e.Percentage.HasValue)
            .Select(e => e.Percentage!.Value)
            .ToList();

        Assert.NotEmpty(pullPercentages);
        Assert.True(pullPercentages.First() > 0d);
        Assert.Equal(100d, pullPercentages.Last());
        for (var i = 1; i < pullPercentages.Count; i++)
        {
            Assert.True(pullPercentages[i] >= pullPercentages[i - 1],
                $"Expected non-decreasing percentage at index {i}: {pullPercentages[i - 1]} -> {pullPercentages[i]}");
        }
    }

    [Fact]
    public async Task EnsureEnvironmentReadyAsync_PrefersDockerApiPullClient_AndFallsBackToIndeterminateCliHeartbeat()
    {
        // 1. Prefers IDockerImagePullClient (never invokes `docker pull` CLI).
        var cliPullCalled = false;
        var apiRunner = new FakeStreamingCommandRunner((_, args, _, _, _) =>
        {
            if (args[0] == "--version") return Ok("Docker version 27.1.1");
            if (args[0] == "info") return Ok("27.1.1");
            if (args[0] == "image" && args[1] == "inspect") return Fail("No such image");
            if (args[0] == "pull")
            {
                cliPullCalled = true;
                return Ok("should-not-run");
            }
            return Fail("unexpected");
        });

        var apiPullClient = new FakeDockerPullClient((img, progress, _) =>
        {
            progress?.Report(new RedroidSetupProgress(RedroidSetupStage.PullingImage, 42, 304_087_040, 723_517_440, "Đang tải...", img, 8_808_038));
            progress?.Report(new RedroidSetupProgress(RedroidSetupStage.PullingImage, 100, 723_517_440, 723_517_440, "Hoàn tất", img));
            return Task.FromResult(new DockerImagePullResult(true));
        });

        using var http = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var apiEvents = new List<RedroidSetupProgress>();
        var apiSvc = new RedroidEnvironmentSetupService(
            apiRunner,
            http,
            isLinuxPredicate: () => true,
            isWindowsPredicate: () => false,
            binderExistsPredicate: () => true,
            imagePullClient: apiPullClient);

        var apiRes = await apiSvc.EnsureEnvironmentReadyAsync(new RedroidProviderSettings(), new SyncProgress<RedroidSetupProgress>(apiEvents.Add));
        Assert.True(apiRes.Success);
        Assert.False(cliPullCalled);
        Assert.Contains(apiEvents, e => e.Percentage == 42 && e.DownloadedBytes == 304_087_040 && e.SpeedBytesPerSecond == 8_808_038);

        // 2. When API client signals UsedFallbackNeeded -> falls back to CLI with Percentage = null + elapsed heartbeat.
        var fallbackCliEvents = new List<RedroidSetupProgress>();
        var fallbackRunner = new FakeAsyncStreamingCommandRunner(async (_, args, onOut, _, ct) =>
        {
            if (args[0] == "--version") return Ok("Docker version 27.1.1");
            if (args[0] == "info") return Ok("27.1.1");
            if (args[0] == "image" && args[1] == "inspect") return Fail("No such image");
            if (args[0] == "pull")
            {
                onOut?.Invoke("5c0109100969: Pulling fs layer");
                await Task.Delay(120, ct);
                return Ok("pulled");
            }
            return Fail("unexpected");
        });

        var fallbackClient = new FakeDockerPullClient((_, _, _) =>
            Task.FromResult(new DockerImagePullResult(false, UsedFallbackNeeded: true)));

        var fallbackSvc = new RedroidEnvironmentSetupService(
            fallbackRunner,
            http,
            isLinuxPredicate: () => true,
            isWindowsPredicate: () => false,
            binderExistsPredicate: () => true,
            imagePullClient: fallbackClient,
            cliPullHeartbeatInterval: TimeSpan.FromMilliseconds(25));

        var fallbackRes = await fallbackSvc.EnsureEnvironmentReadyAsync(
            new RedroidProviderSettings(),
            new SyncProgress<RedroidSetupProgress>(fallbackCliEvents.Add));

        Assert.True(fallbackRes.Success);
        var beforeDone = fallbackCliEvents.Where(e => e.Stage == RedroidSetupStage.PullingImage && e.Percentage != 100).ToList();
        Assert.NotEmpty(beforeDone);
        Assert.All(beforeDone, e => Assert.Null(e.Percentage));
        Assert.Contains(beforeDone, e => e.Message.Contains("đã chạy", StringComparison.OrdinalIgnoreCase) && e.Elapsed.HasValue);

        // 3. Cancel during API pull -> returns WasCancelled = true.
        var cancelClient = new FakeDockerPullClient((_, _, _) =>
            Task.FromResult(new DockerImagePullResult(false, WasCancelled: true, Message: "Đã hủy.")));
        var cancelSvc = new RedroidEnvironmentSetupService(
            apiRunner,
            http,
            isLinuxPredicate: () => true,
            isWindowsPredicate: () => false,
            binderExistsPredicate: () => true,
            imagePullClient: cancelClient);

        var cancelRes = await cancelSvc.EnsureEnvironmentReadyAsync(new RedroidProviderSettings());
        Assert.False(cancelRes.Success);
        Assert.True(cancelRes.WasCancelled);
    }

    [Fact]
    public async Task EnsureEnvironmentReadyAsync_WhenDaemonStopped_StartsDaemonAndPollsUntilReady()
    {
        var calls = new List<string>();
        var infoCalls = 0;
        var runner = new FakeStreamingCommandRunner((file, args, _, _, _) =>
        {
            calls.Add($"{file} {string.Join(' ', args)}");
            if (file == "docker" && args[0] == "--version") return Ok("Docker version 27.1.1");
            if (file == "docker" && args[0] == "info")
            {
                infoCalls++;
                return infoCalls >= 3 ? Ok("27.1.1") : Fail("Cannot connect to the Docker daemon");
            }
            if (file == "systemctl" && args[0] == "start") return Fail("Interactive authentication required");
            if (file == "pkexec" && args[0] == "systemctl") return Ok("started");
            if (file == "docker" && args[0] == "image" && args[1] == "inspect") return Ok("sha256:abc");
            return Fail($"unexpected: {file}");
        });

        using var http = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var svc = new RedroidEnvironmentSetupService(
            runner,
            http,
            isLinuxPredicate: () => true,
            isWindowsPredicate: () => false,
            binderExistsPredicate: () => true,
            delayAsync: (_, _) => Task.CompletedTask,
            daemonPollTimeout: TimeSpan.FromSeconds(10),
            daemonPollInterval: TimeSpan.FromSeconds(1));

        var events = new List<RedroidSetupProgress>();
        var res = await svc.EnsureEnvironmentReadyAsync(new RedroidProviderSettings(), new SyncProgress<RedroidSetupProgress>(events.Add));
        Assert.True(res.Success);
        Assert.True(res.RequiredEnvironmentSetup);
        Assert.Contains(calls, c => c == "systemctl start docker");
        Assert.Contains(calls, c => c == "pkexec systemctl start docker");
        Assert.Contains(events, e => e.Stage == RedroidSetupStage.StartingDockerDaemon);
        Assert.True(infoCalls >= 3);
    }

    [Fact]
    public async Task EnsureEnvironmentReadyAsync_LinuxMissingBinder_LoadsModprobeViaPkexec_AndHandlesDenial()
    {
        var binderLoaded = false;
        var calls = new List<string>();
        var runner = new FakeStreamingCommandRunner((file, args, _, _, _) =>
        {
            calls.Add($"{file} {string.Join(' ', args)}");
            if (file == "docker" && args[0] == "--version") return Ok("Docker version 27.1.1");
            if (file == "docker" && args[0] == "info") return Ok("27.1.1");
            if (file == "modprobe") return Fail("Operation not permitted");
            if (file == "pkexec" && args[0] == "modprobe")
            {
                binderLoaded = true;
                return Ok("loaded");
            }
            if (file == "docker" && args[0] == "image" && args[1] == "inspect") return Ok("sha256:abc");
            return Fail($"unexpected: {file}");
        });

        using var http = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var svc = new RedroidEnvironmentSetupService(
            runner,
            http,
            isLinuxPredicate: () => true,
            isWindowsPredicate: () => false,
            binderExistsPredicate: () => binderLoaded);

        var okResult = await svc.EnsureEnvironmentReadyAsync(new RedroidProviderSettings());
        Assert.True(okResult.Success);
        Assert.Contains(calls, c => c == "modprobe binder_linux devices=binder,hwbinder,vndbinder");
        Assert.Contains(calls, c => c == "pkexec modprobe binder_linux devices=binder,hwbinder,vndbinder");

        // Denied pkexec returns clear Vietnamese failure with modprobe hint.
        var deniedRunner = new FakeStreamingCommandRunner((file, args, _, _, _) =>
        {
            if (file == "docker" && args[0] == "--version") return Ok("Docker version 27.1.1");
            if (file == "docker" && args[0] == "info") return Ok("27.1.1");
            if (file == "modprobe") return Fail("Operation not permitted");
            if (file == "pkexec") return new ExternalCommandResult(126, [], "Request dismissed");
            return Fail($"unexpected: {file}");
        });

        var deniedSvc = new RedroidEnvironmentSetupService(
            deniedRunner,
            http,
            isLinuxPredicate: () => true,
            isWindowsPredicate: () => false,
            binderExistsPredicate: () => false);

        var denied = await deniedSvc.EnsureEnvironmentReadyAsync(new RedroidProviderSettings());
        Assert.False(denied.Success);
        Assert.Contains("binder_linux", denied.Message, StringComparison.Ordinal);
        Assert.Contains("từ chối cấp quyền", denied.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task EnsureEnvironmentReadyAsync_DockerMissing_LinuxAndWindowsFlows_AndReloginPrompt()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", $"redroid-install-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            // 1. Linux missing Docker -> downloads get-docker.sh, runs pkexec, returns RequiresReloginOrRestart when docker.sock denied.
            var linuxScript = Encoding.UTF8.GetBytes("#!/bin/sh\necho install\n");
            using var linuxHttp = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(linuxScript) { Headers = { ContentLength = linuxScript.Length } },
            }));

            var linuxCalls = new List<string>();
            var linuxRunner = new FakeStreamingCommandRunner((file, args, _, _, _) =>
            {
                linuxCalls.Add($"{file} {string.Join(' ', args)}");
                if (file == "docker" && args[0] == "--version") return Fail("not found");
                if (file == "pkexec") return Ok("installed");
                if (file == "docker" && args[0] == "info") return Fail("permission denied while trying to connect to the Docker daemon socket");
                return Fail($"unexpected: {file}");
            });

            var linuxEvents = new List<RedroidSetupProgress>();
            var linuxSvc = new RedroidEnvironmentSetupService(
                linuxRunner,
                linuxHttp,
                isLinuxPredicate: () => true,
                isWindowsPredicate: () => false,
                binderExistsPredicate: () => true,
                currentUserName: "moma",
                cacheDirectoryOverride: Path.Combine(tempDir, "linux"));

            var linuxRes = await linuxSvc.EnsureEnvironmentReadyAsync(
                new RedroidProviderSettings(),
                new SyncProgress<RedroidSetupProgress>(linuxEvents.Add));

            Assert.False(linuxRes.Success);
            Assert.True(linuxRes.RequiresReloginOrRestart);
            Assert.Contains("đăng xuất", linuxRes.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(linuxCalls, c => c.StartsWith("pkexec sh -c ", StringComparison.Ordinal));
            Assert.Contains(linuxEvents, e => e.Stage == RedroidSetupStage.DownloadingDocker && e.TotalBytes == linuxScript.Length);
            Assert.Contains(linuxEvents, e => e.Stage == RedroidSetupStage.InstallingDocker);

            // 2. Windows missing Docker -> downloads DockerDesktopInstaller.exe with byte progress, runs installer, launches Desktop, succeeds.
            var winPayload = new byte[4096];
            Array.Fill(winPayload, (byte)0x4D);
            using var winHttp = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(winPayload) { Headers = { ContentLength = winPayload.Length } },
            }));

            var winCalls = new List<string>();
            var winInfoCount = 0;
            var winRunner = new FakeStreamingCommandRunner((file, args, _, _, _) =>
            {
                winCalls.Add($"{file} {string.Join(' ', args)}");
                if (file == "docker" && args[0] == "--version") return Fail("not found");
                if (file.EndsWith("DockerDesktopInstaller.exe", StringComparison.OrdinalIgnoreCase)) return Ok("installed");
                if (file == "cmd.exe") return Ok("launched");
                if (file == "docker" && args[0] == "info") return ++winInfoCount >= 2 ? Ok("27.1.1") : Fail("starting");
                if (file == "docker" && args[0] == "image" && args[1] == "inspect") return Ok("sha256:win");
                return Fail($"unexpected: {file}");
            });

            var winEvents = new List<RedroidSetupProgress>();
            var winSvc = new RedroidEnvironmentSetupService(
                winRunner,
                winHttp,
                isLinuxPredicate: () => false,
                isWindowsPredicate: () => true,
                delayAsync: (_, _) => Task.CompletedTask,
                daemonPollTimeout: TimeSpan.FromSeconds(10),
                daemonPollInterval: TimeSpan.FromSeconds(1),
                dockerDesktopExePath: @"C:\Program Files\Docker\Docker\Docker Desktop.exe",
                cacheDirectoryOverride: Path.Combine(tempDir, "win"));

            var winRes = await winSvc.EnsureEnvironmentReadyAsync(
                new RedroidProviderSettings(),
                new SyncProgress<RedroidSetupProgress>(winEvents.Add));

            Assert.True(winRes.Success);
            Assert.Contains(winEvents, e => e.Stage == RedroidSetupStage.DownloadingDocker && e.TotalBytes == winPayload.Length);
            Assert.Contains(winCalls, c => c.Contains("DockerDesktopInstaller.exe install --quiet --accept-license", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(winCalls, c => c.Contains("Docker Desktop.exe", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task EnsureEnvironmentReadyAsync_CancelDuringImagePull_ReturnsWasCancelled()
    {
        using var cts = new CancellationTokenSource();
        var runner = new FakeStreamingCommandRunner((file, args, onOut, _, ct) =>
        {
            if (args[0] == "--version") return Ok("Docker version 27.1.1");
            if (args[0] == "info") return Ok("27.1.1");
            if (args[0] == "image" && args[1] == "inspect") return Fail("No such image");
            if (args[0] == "pull")
            {
                onOut?.Invoke("aaaaaaaaaaaa: Downloading [==> ]  10MB/100MB");
                cts.Cancel();
                ct.ThrowIfCancellationRequested();
            }

            return Ok("ok");
        });

        using var http = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var svc = new RedroidEnvironmentSetupService(
            runner,
            http,
            isLinuxPredicate: () => true,
            isWindowsPredicate: () => false,
            binderExistsPredicate: () => true);

        var res = await svc.EnsureEnvironmentReadyAsync(new RedroidProviderSettings(), progress: null, cancellationToken: cts.Token);
        Assert.False(res.Success);
        Assert.True(res.WasCancelled);
    }

    [Fact]
    public async Task ProcessCommandRunner_RunStreamingAsync_EmitsCarriageReturnAndNewlineLines_AndKillsOnCancel()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var runner = new ProcessCommandRunner();
        var lines = new List<string>();
        var res = await runner.RunStreamingAsync(
            "/bin/sh",
            ["-c", "printf 'first\\rsecond\\nthird\\n'"],
            onOutputLine: lines.Add,
            timeout: TimeSpan.FromSeconds(5));

        Assert.True(res.IsSuccess);
        Assert.Equal(["first", "second", "third"], lines);

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.RunStreamingAsync(
                "/bin/sh",
                ["-c", "sleep 10"],
                timeout: TimeSpan.FromSeconds(15),
                cancellationToken: cts.Token));
    }

    private static ExternalCommandResult Ok(string text) =>
        new(0, Encoding.UTF8.GetBytes(text), string.Empty);

    private static ExternalCommandResult Fail(string err) =>
        new(1, [], err);

    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private sealed class FakeStreamingCommandRunner(
        Func<string, IReadOnlyList<string>, Action<string>?, Action<string>?, CancellationToken, ExternalCommandResult> handler)
        : IExternalCommandRunner
    {
        public Task<ExternalCommandResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(handler(fileName, arguments, null, null, cancellationToken));

        public Task<ExternalCommandResult> RunStreamingAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            Action<string>? onOutputLine = null,
            Action<string>? onErrorLine = null,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(handler(fileName, arguments, onOutputLine, onErrorLine, cancellationToken));
    }

    private sealed class FakeDockerPullClient(
        Func<string, IProgress<RedroidSetupProgress>?, CancellationToken, Task<DockerImagePullResult>> handler)
        : IDockerImagePullClient
    {
        public Task<DockerImagePullResult> PullImageAsync(
            string imageName,
            IProgress<RedroidSetupProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            handler(imageName, progress, cancellationToken);
    }

    private sealed class FakeAsyncStreamingCommandRunner(
        Func<string, IReadOnlyList<string>, Action<string>?, Action<string>?, CancellationToken, Task<ExternalCommandResult>> handler)
        : IExternalCommandRunner
    {
        public Task<ExternalCommandResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default) =>
            handler(fileName, arguments, null, null, cancellationToken);

        public Task<ExternalCommandResult> RunStreamingAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            Action<string>? onOutputLine = null,
            Action<string>? onErrorLine = null,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default) =>
            handler(fileName, arguments, onOutputLine, onErrorLine, cancellationToken);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }
}
