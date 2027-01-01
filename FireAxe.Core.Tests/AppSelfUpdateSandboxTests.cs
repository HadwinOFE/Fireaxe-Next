using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace FireAxe.Core.Tests;

public sealed class AppSelfUpdateSandboxTests : IDisposable
{
    private const string PackageName = "FireAxe-Next-0.8.7-win-x64.zip";
    private const string Package = "https://github.com/HadwinOFE/Fireaxe-Next/releases/download/v0.8.7/" + PackageName;
    private const string Checksum = Package + ".sha256";
    private const string Mirror = "https://gh-proxy.com/";
    private static readonly byte[] Payload = "new executable bytes"u8.ToArray();
    private readonly string _root = Directory.CreateTempSubdirectory("FireAxe test & [sandbox] '").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static AppUpdateCheckResult Update(string? digest = null) =>
        new(AppUpdateCheckStatus.UpdateAvailable, "v0.8.7", new(0, 8, 7),
            PackageDownloadUrl: Package, PackageSha256: digest, Sha256AssetUrl: Checksum);

    private static byte[] Zip(string target = "FireAxeNext.exe", string? extra = null, bool link = false, byte[]? bytes = null)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry(target);
            if (link) entry.ExternalAttributes = unchecked((int)0xA0000000);
            using (var stream = entry.Open()) stream.Write(bytes ?? Payload);
            if (extra != null) archive.CreateEntry(extra);
        }
        return memory.ToArray();
    }

    private sealed class OnProgress(Action<AppSelfUpdateProgress> report) : IProgress<AppSelfUpdateProgress>
    {
        public void Report(AppSelfUpdateProgress value) => report(value);
    }

    // Preserve the production URL and redirect checks. Only the final transport sees loopback.
    private sealed class Sandbox : IProxyGenerationProvider, IAsyncDisposable
    {
        private sealed record Reply(int Status, byte[] Body, string? Location, bool Chunked);
        private readonly ConcurrentQueue<Reply> _replies = new();
        private readonly HttpListener _server = new();
        private readonly Task _loop;
        public Uri Address { get; }
        public List<string> Requests { get; } = [];

        public Sandbox()
        {
            using var socket = new TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            Address = new Uri($"http://127.0.0.1:{((IPEndPoint)socket.LocalEndpoint).Port}/");
            socket.Stop();
            _server.Prefixes.Add(Address.AbsoluteUri);
            _server.Start();
            _loop = ServeAsync();
        }

        public void Respond(byte[] bytes, bool chunked = false) => _replies.Enqueue(new(200, bytes, null, chunked));
        public void Respond(string text) => Respond(Encoding.UTF8.GetBytes(text));
        public void Limit() => _replies.Enqueue(new(429, [], null, false));
        public void Fail() => _replies.Enqueue(new(503, [], null, false));
        public void Redirect(string location) => _replies.Enqueue(new(302, [], location, false));

        private async Task ServeAsync()
        {
            while (_server.IsListening)
            {
                HttpListenerContext context;
                try { context = await _server.GetContextAsync(); }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException) { break; }
                using var response = context.Response;
                if (!_replies.TryDequeue(out var reply))
                {
                    response.StatusCode = 500;
                    continue;
                }
                response.StatusCode = reply.Status;
                if (reply.Location != null) response.RedirectLocation = reply.Location;
                if (reply.Chunked) response.SendChunked = true;
                else response.ContentLength64 = reply.Body.Length;
                try { await response.OutputStream.WriteAsync(reply.Body); }
                catch (HttpListenerException) { } // The client can reject the length before reading.
                // On Windows the rejected write can complete after DisposeAsync closes the request queue.
                catch (ObjectDisposedException) when (!_server.IsListening) { break; }
            }
        }

        private sealed class LocalTransport(Sandbox sandbox) : DelegatingHandler(
            new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false })
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                sandbox.Requests.Add(request.RequestUri!.AbsoluteUri);
                request.RequestUri = sandbox.Address;
                return base.SendAsync(request, cancellationToken);
            }
        }

        private sealed class Lease(Sandbox sandbox) : IProxyLease, INoRedirectLease
        {
            public ProxyGenerationId GenerationId => default;
            public ProxyRoute Route => new(ProxyMode.Direct, null);
            public HttpClient Http { get; } = new(new LocalTransport(sandbox));
            public HttpMessageInvoker NoRedirect { get; } = new(new LocalTransport(sandbox));
            public IProxyLease Retain() => new Lease(sandbox);
            public void Dispose()
            {
                Http.Dispose();
                NoRedirect.Dispose();
            }
        }

        public IProxyLease Acquire() => new Lease(this);
        public async ValueTask DisposeAsync()
        {
            _server.Close();
            await _loop;
        }
    }

    private Task<AppSelfUpdatePrepareResult> Prepare(Sandbox sandbox, AppUpdateCheckResult update,
        bool allowFallback = false, IProgress<AppSelfUpdateProgress>? progress = null, CancellationToken token = default,
        GitHubMirrorMode mode = GitHubMirrorMode.GhProxyCom, long maxBytes = 1024 * 1024)
        => AppSelfUpdater.PrepareUpdateAsync(sandbox, update, mode, null, allowFallback, progress, token, null, maxBytes, _root);

    [Fact]
    public async Task StableRedirectUsesOfficialChecksum()
    {
        await using var server = new Sandbox();
        server.Limit();
        server.Redirect("https://github.com/HadwinOFE/Fireaxe-Next/releases/tag/v0.8.7");
        using var lease = server.Acquire();
        var update = await AppUpdateChecker.CheckAsync(lease, "https://api.github.com/repos/HadwinOFE/Fireaxe-Next",
            default, false, GitHubMirrorMode.Official, null, default);
        Assert.True(update.IsNotesUnavailableDueToRateLimit);
        Assert.Equal(Package, update.PackageDownloadUrl);
        Assert.Equal(Checksum, update.Sha256AssetUrl);
        Assert.Null(update.PackageSha256);
        var zip = Zip();
        server.Respond($"{Digest(zip)}  {PackageName}");
        server.Respond(zip);
        var ready = await Prepare(server, update, mode: GitHubMirrorMode.Official);
        Assert.Equal(AppSelfUpdatePrepareStatus.Ready, ready.Status);
        Assert.True(ready.IsIntegrityFromOfficialSource);
        Assert.Equal(Digest(zip), ready.ExpectedSha256);
        Assert.Equal(Checksum, server.Requests[2]);
    }

    [Fact]
    public async Task MirroredZipUsesOfficialChecksumAndOnlyStagesTheExecutable()
    {
        await using var server = new Sandbox();
        var zip = Zip("release/FireAxeNext.exe", "release/README.md");
        server.Redirect("https://release-assets.githubusercontent.com/content/hash");
        server.Respond($"{Digest(zip)}  {PackageName}\n");
        server.Redirect(Mirror + "cdn/zip");
        server.Respond(zip);
        var reports = new List<AppSelfUpdateProgress>();
        var ready = await Prepare(server, Update(), progress: new OnProgress(reports.Add));
        Assert.Equal(AppSelfUpdatePrepareStatus.Ready, ready.Status);
        Assert.True(ready.IsIntegrityFromOfficialSource);
        Assert.Equal(Digest(zip), ready.ExpectedSha256);
        Assert.Equal([Checksum, "https://release-assets.githubusercontent.com/content/hash", Mirror + Package, Mirror + "cdn/zip"],
            server.Requests);
        Assert.Equal(ready.StagedExecutablePath, Assert.Single(Directory.GetFileSystemEntries(ready.StagingDirectory!)));
        Assert.Equal("FireAxeNext.exe", Path.GetFileName(ready.StagedExecutablePath));
        Assert.Equal(Payload, await File.ReadAllBytesAsync(ready.StagedExecutablePath!));
        Assert.Equal(zip.Length, reports[^1].ReceivedBytes);
        Assert.Equal(zip.Length, reports[^1].TotalBytes);
        Assert.True(reports[^1].BytesPerSecond > 0);
    }

    [Fact]
    public async Task OfficialDigestSkipsSidecarAndMirrorFailureRetriesDirectly()
    {
        await using var server = new Sandbox();
        var zip = Zip();
        server.Fail();
        server.Respond(zip);
        var result = await Prepare(server, Update(Digest(zip).ToUpperInvariant()));
        Assert.Equal(AppSelfUpdatePrepareStatus.Ready, result.Status);
        Assert.True(result.IsIntegrityFromOfficialSource);
        Assert.Equal([Mirror + Package, Package], server.Requests);
    }

    [Fact]
    public async Task MirrorIntegrityRequiresConsentAndNeverInheritsOfficialTrust()
    {
        await using var server = new Sandbox();
        var zip = Zip();
        var untrusted = Update(Digest(zip)) with { IsMetadataFromOfficialSource = false };
        server.Fail();
        var first = await Prepare(server, untrusted);
        Assert.Equal(AppSelfUpdatePrepareStatus.RequiresMirrorIntegrityConfirmation, first.Status);
        Assert.Equal([Checksum], server.Requests);
        Assert.Empty(Directory.GetFileSystemEntries(_root));

        server.Fail();
        server.Respond(Digest(zip));
        server.Respond(zip);
        var second = await Prepare(server, untrusted, allowFallback: true);
        Assert.Equal(AppSelfUpdatePrepareStatus.Ready, second.Status);
        Assert.False(second.IsIntegrityFromOfficialSource);
        Assert.Equal([Checksum, Checksum, Mirror + Checksum, Mirror + Package], server.Requests);
    }

    [Fact]
    public async Task MirrorCannotSubstituteAnotherRepositoryAsAnOfficialSource()
    {
        await using var server = new Sandbox();
        var update = Update(Digest(Zip())) with
        {
            IsMetadataFromOfficialSource = false,
            Sha256AssetUrl = Checksum.Replace("HadwinOFE", "untrusted")
        };
        Assert.Equal(AppSelfUpdatePrepareStatus.RequiresMirrorIntegrityConfirmation, (await Prepare(server, update)).Status);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task MirrorRedirectFromOfficialChecksumAndOversizedChecksumAreNotTrusted()
    {
        await using var server = new Sandbox();
        server.Redirect(Mirror + Checksum);
        server.Respond(Digest(Zip()) + new string(' ', 4096));
        var result = await Prepare(server, Update(), allowFallback: true);
        Assert.Equal(AppSelfUpdatePrepareStatus.IntegrityCheckFailed, result.Status);
        Assert.Equal([Checksum, Mirror + Checksum], server.Requests);
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public async Task TamperingIsTerminalAndCleansUp()
    {
        await using var server = new Sandbox();
        var zip = Zip();
        string digest = Digest(zip);
        zip[10] ^= 1;
        server.Respond(zip);
        var result = await Prepare(server, Update(digest));
        Assert.Equal(AppSelfUpdatePrepareStatus.IntegrityCheckFailed, result.Status);
        Assert.Equal([Mirror + Package], server.Requests);
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Theory]
    [InlineData("FireAxeNext.exe", "../evil.exe")]
    [InlineData("FireAxeNext.exe", "dir\\..\\evil.txt")]
    [InlineData("FireAxeNext.exe", "/absolute.txt")]
    [InlineData("FireAxeNext.exe", "\\root.txt")]
    [InlineData("FireAxeNext.exe", "c:note")]
    [InlineData("FireAxeNext.exe", "helper.exe")]
    [InlineData("FireAxeNext.exe", "helper.cmd")]
    [InlineData("FireAxeNext.exe", "other/FireAxeNext.exe")]
    [InlineData("dir/sub/FireAxeNext.exe", null)]
    [InlineData("FireAxeNext.exe", null, true)]
    [InlineData("README.md", null)]
    public async Task UnsafeArchivesAreRejectedBeforeExtraction(string target, string? extra, bool link = false)
    {
        await using var server = new Sandbox();
        var zip = Zip(target, extra, link);
        server.Respond(zip);
        var result = await Prepare(server, Update(Digest(zip)));
        Assert.Equal(AppSelfUpdatePrepareStatus.InvalidPackage, result.Status);
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task LoopbackPolicyTestsDeclaredChunkedAndExpandedLimits(bool chunked, bool expand)
    {
        await using var server = new Sandbox();
        using var routes = new ProxyGenerationProvider(new(ProxyMode.Direct, null), "FireAxeTest");
        byte[] zip = Zip(bytes: new byte[8192]);
        Assert.True(zip.Length < 1024);
        server.Respond(zip, chunked);
        var update = Update(Digest(zip)) with { PackageDownloadUrl = new Uri(server.Address, PackageName).AbsoluteUri };
        var result = await AppSelfUpdater.PrepareUpdateAsync(routes, update, GitHubMirrorMode.Official, null,
            false, null, default, uri => uri.IsLoopback && uri.Port == server.Address.Port, expand ? 1024 : zip.Length - 1, _root);
        Assert.Equal(AppSelfUpdatePrepareStatus.InvalidPackage, result.Status);
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public async Task CancellationAfterDownloadCleansUp()
    {
        await using var server = new Sandbox();
        using var stop = new CancellationTokenSource();
        var zip = Zip();
        server.Respond(zip);
        var result = await Prepare(server, Update(Digest(zip)), progress: new OnProgress(_ => stop.Cancel()), token: stop.Token);
        Assert.Equal(AppSelfUpdatePrepareStatus.Cancelled, result.Status);
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Theory]
    [InlineData("http://github.com/zip")]
    [InlineData("https://user@github.com/zip")]
    [InlineData("https://127.0.0.1/zip")]
    [InlineData("https://github.com.evil.test/zip")]
    public async Task UnsafeRedirectsNeverReachTransport(string location)
    {
        await using var server = new Sandbox();
        server.Redirect(location);
        var result = await Prepare(server, Update(Digest(Zip())), mode: GitHubMirrorMode.Official);
        Assert.Equal(AppSelfUpdatePrepareStatus.DownloadFailed, result.Status);
        Assert.Equal(NetworkError.InvalidContent, result.Error);
        Assert.Equal([Package], server.Requests);
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public async Task RedirectChainsStopAfterFiveHops()
    {
        await using var server = new Sandbox();
        for (int i = 0; i < 6; i++) server.Redirect($"https://github.com/redirect/{i}");
        var result = await Prepare(server, Update(Digest(Zip())), mode: GitHubMirrorMode.Official);
        Assert.Equal(NetworkError.InvalidContent, result.Error);
        Assert.Equal(6, server.Requests.Count);
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public void OnlyInstalledExecutablesInWritableDirectoriesAreSupported()
    {
        Assert.False(AppSelfUpdater.CanSelfUpdate(null, out var missing));
        Assert.Equal(AppSelfUpdateBlockReason.MissingExecutable, missing);
        string host = Path.Join(_root, "dotnet.exe");
        File.WriteAllText(host, "host");
        Assert.False(AppSelfUpdater.CanSelfUpdate(host, out var unsupported));
        Assert.Equal(AppSelfUpdateBlockReason.UnsupportedHostProcess, unsupported);
        foreach (string name in new[] { "fireaxenext.EXE", "FireAxe.exe" })
        {
            string path = Path.Join(_root, name);
            File.WriteAllText(path, "app");
            Assert.True(AppSelfUpdater.CanSelfUpdate(path, out var reason));
            Assert.Equal(AppSelfUpdateBlockReason.None, reason);
        }
        Assert.Equal(3, Directory.GetFiles(_root).Length);
    }

    private (string Target, AppSelfUpdatePrepareResult Ready) CreateInstall()
    {
        string target = Path.Join(_root, "FireAxeNext.exe");
        string staging = Directory.CreateDirectory(Path.Join(_root, "staging area")).FullName;
        string staged = Path.Join(staging, "FireAxeNext.exe");
        File.WriteAllText(target, "old");
        File.WriteAllText(target + ".bak", "stale backup");
        File.WriteAllBytes(staged, Payload);
        return (target, new(AppSelfUpdatePrepareStatus.Ready, staging, staged));
    }

    [Fact]
    public async Task ApplyScriptWaitsForRealParentThenReplacesAndCleansUp()
    {
        var (target, ready) = CreateInstall();
        using var parent = Process.Start(new ProcessStartInfo(Path.Join(Environment.SystemDirectory,
            "ping.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _root,
            RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "-n", "3", "127.0.0.1" }
        })!;
        var start = AppSelfUpdater.CreateApplyStartInfo(parent.Id, target, ready, skipLaunch: true);
        byte[] script = await File.ReadAllBytesAsync(Path.Join(ready.StagingDirectory!, "apply-update.ps1"));
        Assert.False(script.AsSpan().StartsWith(Encoding.UTF8.Preamble));
        Assert.Contains("-SkipLaunch", start.ArgumentList);
        Assert.DoesNotContain("-Command", start.ArgumentList);
        Assert.DoesNotContain("-WindowStyle", start.ArgumentList);
        using var child = Process.Start(start)!;
        await Task.Delay(600);
        Assert.False(parent.HasExited);
        Assert.False(child.HasExited);
        Assert.Equal("old", File.ReadAllText(target));
        await Task.WhenAll(parent.WaitForExitAsync(), child.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(parent.ExitTime <= child.ExitTime);
        Assert.Equal(0, child.ExitCode);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(target));
        Assert.False(File.Exists(target + ".bak"));
        Assert.False(Directory.Exists(ready.StagingDirectory));
    }

    [Fact]
    public async Task LockedNewFileRollsBackTheBackupAndExitsThree()
    {
        var (target, ready) = CreateInstall();
        using var held = new FileStream(ready.StagedExecutablePath!, FileMode.Open, FileAccess.Read, FileShare.None);
        var start = AppSelfUpdater.CreateApplyStartInfo(0, target, ready, skipLaunch: true);
        using var child = Process.Start(start)!;
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(3, child.ExitCode);
        Assert.Equal("old", File.ReadAllText(target));
        Assert.False(File.Exists(target + ".bak"));
        Assert.True(File.Exists(ready.StagedExecutablePath));
    }

    [Theory]
    [InlineData("https://example.com/guide", true)]
    [InlineData("http://example.com/guide", true)]
    [InlineData("https://www.bilibili.com/video/BV1xx", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("file:///C:/test", false)]
    [InlineData("https://user:pass@example.com", false)]
    [InlineData("https://@example.com", false)]
    [InlineData("http://127.0.0.1/", false)]
    [InlineData("https://localhost/", false)]
    [InlineData("http://192.168.1.1/", false)]
    [InlineData("http://intranet/", false)]
    public void AnnouncementLinksRequirePublicHttp(string url, bool allowed)
        => Assert.Equal(allowed, AppUpdateChannel.IsAllowedAnnouncementLink(new Uri(url)));

    private const string Announcements = """
        {"schemaVersion":1,"announcements":[
          {"id":"off","enabled":false,"titleZh":"disabled"},
          {"id":"future","enabled":true,"minVersion":"0.8.8","titleZh":"future"},
          {"id":"old","enabled":true,"maxVersion":"0.8.6","titleZh":"old"},
          {"id":"expired","enabled":true,"expiresAt":"2026-12-19T00:00:00Z","titleZh":"expired"},
          {"id":"bad","enabled":true,"expiresAt":"bogus","titleEn":"bad"},
          {"id":"missing","enabled":true,"titleEn":" "},
          {"id":" active ","enabled":true,"minVersion":"0.8.7","maxVersion":"0.8.7","severity":"WARNING",
           "linkUrl":"https://gist.github.com/x/y","titleEn":"Title","titleZh":"标题","bodyZh":"正文","linkTextEn":"View"},
          {"id":"active","enabled":true,"titleEn":"duplicate"},
          {"id":"second","enabled":true,"severity":"critical","bodyEn":"body","linkUrl":"http://intranet/","linkTextZh":"更多"}
        ]}
        """;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnnouncementsFilterDeduplicateAndLocalize(bool chinese)
    {
        var items = AppAnnouncementService.ParseAnnouncements(Announcements, new(0, 8, 7),
            new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero), chinese);
        Assert.Equal(new AppAnnouncement("active", "warning", chinese ? "标题" : "Title", "正文",
            "https://gist.github.com/x/y", "View"), items[0]);
        Assert.Equal(new AppAnnouncement("second", "info", "", "body", null, null), items[1]);
        Assert.Equal(2, items.Count);
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("""{"schemaVersion":1,"announcements":{}}""")]
    [InlineData("""{"schemaVersion":2,"announcements":[{"id":"x","enabled":true,"titleZh":"x"}]}""")]
    [InlineData("""{"schemaVersion":1,"announcements":[{"id":"x","enabled":"true","titleZh":"x"}]}""")]
    public void InvalidAnnouncementsAreIgnored(string json)
        => Assert.Empty(AppAnnouncementService.ParseAnnouncements(json, default, DateTimeOffset.UtcNow, true));

    [Fact]
    public async Task AnnouncementsFallBackToTheSelectedMirror()
    {
        await using var server = new Sandbox();
        server.Fail();
        server.Respond("""{"schemaVersion":1,"announcements":[{"id":"x","enabled":true,"titleEn":"New"}]}""");
        var items = await AppAnnouncementService.FetchAsync(server, new(0, 8, 7), true, GitHubMirrorMode.GhProxyCom, null, default);
        Assert.Equal("New", Assert.Single(items).Title);
        const string url = AppAnnouncementService.DefaultAnnouncementsUrl;
        Assert.Equal([url, Mirror + url], server.Requests);
    }

    [Fact]
    public async Task AnnouncementsRejectUnsafeUrlsAndOversizedResponses()
    {
        await using var server = new Sandbox();
        server.Redirect("https://localhost/redirect");
        server.Respond(Announcements + new string(' ', 256 * 1024));
        foreach (string? url in new[] { "https://127.0.0.1/private", null, null })
            Assert.Empty(await AppAnnouncementService.FetchAsync(server, new(0, 8, 7), true, GitHubMirrorMode.Official, null, default, url));
        Assert.Equal(2, server.Requests.Count);
    }
}
