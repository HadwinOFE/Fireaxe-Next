using System.Net;
using System.Text;
using Xunit;

namespace FireAxe.Core.Tests;

internal sealed class UpdateRoutes(HttpClient http) : IProxyGenerationProvider, IProxyLease, INoRedirectLease
{
    public IProxyLease Acquire() => this;
    public IProxyLease Retain() => this;
    public ProxyGenerationId GenerationId => new(1);
    public ProxyRoute Route => new(ProxyMode.Direct, null);
    public HttpClient Http => http;
    public HttpMessageInvoker NoRedirect => http;
    public void Dispose() { }
}

public class AppUpdateCheckerTests
{
    private sealed class ReplyHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(reply(request));
    }

    [Theory]
    [InlineData(403, null, AppUpdateFailure.Http)]
    [InlineData(403, "1", AppUpdateFailure.Http)]
    [InlineData(403, " 0 ", AppUpdateFailure.RateLimited)]
    [InlineData(429, null, AppUpdateFailure.RateLimited)]
    public async Task PrereleaseClassifiesWithoutRedirect(int status, string? remaining, AppUpdateFailure failure)
    {
        int count = 0;
        using var client = new HttpClient(new ReplyHandler(_ =>
        {
            count++;
            var response = new HttpResponseMessage((HttpStatusCode)status);
            if (remaining != null) response.Headers.Add("X-RateLimit-Remaining", remaining);
            return response;
        }));
        var result = await AppUpdateChecker.CheckAsync(client, "https://api.github.com/repos/org/app", default, true, default);
        Assert.Equal(failure, result.Failure);
        Assert.Equal(1, count);
    }

    [Theory]
    [InlineData("/org/app/releases/tag/v2.0", AppUpdateCheckStatus.UpdateAvailable)]
    [InlineData("/org/app/releases/tag/v1.0", AppUpdateCheckStatus.UpToDate)]
    [InlineData("/org/other/releases/tag/v2.0", AppUpdateCheckStatus.Failed)]
    [InlineData("https://evil.invalid/org/app/releases/tag/v2.0", AppUpdateCheckStatus.Failed)]
    [InlineData("/org/app/releases/tag/v2.0?x", AppUpdateCheckStatus.Failed)]
    [InlineData("/org/app/releases/tag/bad", AppUpdateCheckStatus.Failed)]
    [InlineData(null, AppUpdateCheckStatus.Failed)]
    public async Task StableRedirectPreservesLimitOnFailure(string? location, AppUpdateCheckStatus status)
    {
        var urls = new List<string>();
        using var client = new HttpClient(new ReplyHandler(request =>
        {
            urls.Add(request.RequestUri!.AbsoluteUri);
            if (urls.Count == 1) return new(HttpStatusCode.Forbidden) { Headers = { { "X-RateLimit-Remaining", "0" } } };
            if (location == null) throw new HttpRequestException();
            return new(HttpStatusCode.Found) { Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) } };
        }));
        var result = await AppUpdateChecker.CheckAsync(client, "https://api.github.com/repos/org/app", V("1.0"), false, default);
        Assert.Equal(2, urls.Count);
        Assert.Equal("https://github.com/org/app/releases/latest", urls[1]);
        Assert.Equal(status, result.Status);
        if (status == AppUpdateCheckStatus.Failed) Assert.Equal(AppUpdateFailure.RateLimited, result.Failure);
    }

    [Fact]
    public async Task OfficialNotModifiedReevaluatesCachedJsonForCurrentVersion()
    {
        string api = $"https://api.github.com/repos/org/{Guid.NewGuid():N}";
        var conditions = new List<string>();
        using var client = new HttpClient(new ReplyHandler(request =>
        {
            conditions.Add(request.Headers.IfNoneMatch.ToString());
            return conditions.Count == 1 ? new(HttpStatusCode.OK)
            {
                Headers = { ETag = new("\"release\"") },
                Content = new StringContent("""{"tag_name":"v2.0"}""")
            } : new(HttpStatusCode.NotModified);
        }));
        Assert.Equal(AppUpdateCheckStatus.UpdateAvailable, (await AppUpdateChecker.CheckAsync(client, api, default, false, default)).Status);
        var result = await AppUpdateChecker.CheckAsync(client, api, V("2.0"), false, default);
        Assert.Equal(AppUpdateCheckStatus.UpToDate, result.Status);
        Assert.True(result.IsMetadataFromOfficialSource);
        Assert.Equal(["", "\"release\""], conditions);
        Assert.Empty(client.DefaultRequestHeaders.IfNoneMatch);
    }

    private static AppVersion V(string s)
    {
        Assert.True(AppVersion.TryParse(s, out var v), s);
        return v;
    }

    [Fact]
    public void AppVersion_TryParse_And_Compare()
    {
        Assert.Equal(V("0.7.3"), V("v0.7.3"));
        Assert.Equal(V("0.7.3"), V("V0.7.3"));
        Assert.Equal(V("0.7.3"), V("0.7.3.0"));
        Assert.Equal(V("0.7.3"), V("0.7.3+abc123"));
        Assert.True(V("0.8.0") > V("0.8.0-pre.25"));
        Assert.True(V("0.8.0-pre.20") > V("0.8.0-pre.9"));
        Assert.True(V("v0.7.2") < V("0.7.3"));
        Assert.True(V("0.8.0-pre.1") > V("0.7.3"));
        Assert.True(V("0.8.0-alpha") < V("0.8.0-alpha.1"));
        Assert.True(V("0.8.0-1") < V("0.8.0-alpha"));

        Assert.False(AppVersion.TryParse("", out _));
        Assert.False(AppVersion.TryParse(null, out _));
        Assert.False(AppVersion.TryParse("garbage", out _));
        Assert.False(AppVersion.TryParse("1", out _));
        Assert.False(AppVersion.TryParse("1.2.3.4", out _));
        Assert.False(AppVersion.TryParse("1.2.x", out _));
        Assert.False(AppVersion.TryParse("1.2.3-", out _));
    }

    [Theory]
    [InlineData("{\"tag_name\":\"v0.7.3\",\"html_url\":\"https://github.com/x/y/releases/tag/v0.7.3\"}", AppUpdateCheckStatus.UpToDate)]
    [InlineData("{\"tag_name\":\"v0.7.2\"}", AppUpdateCheckStatus.UpToDate)]
    [InlineData("{\"tag_name\":\"v0.8.0\",\"prerelease\":true}", AppUpdateCheckStatus.UpToDate)]
    [InlineData("{\"tag_name\":\"v0.8.0\",\"draft\":true}", AppUpdateCheckStatus.UpToDate)]
    [InlineData("{\"tag_name\":\"v0.8.0\"}", AppUpdateCheckStatus.UpdateAvailable)]
    [InlineData("{\"tag_name\":\"nonsense\"}", AppUpdateCheckStatus.Failed)]
    [InlineData("not json", AppUpdateCheckStatus.Failed)]
    public void SelectFromLatestReleaseJson_Cases(string json, AppUpdateCheckStatus expected)
    {
        var result = AppUpdateChecker.SelectFromLatestReleaseJson(json, V("0.7.3"));
        Assert.Equal(expected, result.Status);
    }

    [Fact]
    public void SelectFromLatestReleaseJson_FiltersForeignUrl()
    {
        var good = AppUpdateChecker.SelectFromLatestReleaseJson(
            "{\"tag_name\":\"v0.8.0\",\"html_url\":\"https://github.com/HadwinOFE/Fireaxe-Next/releases/tag/v0.8.0\"}", V("0.7.3"));
        Assert.Equal("https://github.com/HadwinOFE/Fireaxe-Next/releases/tag/v0.8.0", good.ReleaseHtmlUrl);

        var bad = AppUpdateChecker.SelectFromLatestReleaseJson(
            "{\"tag_name\":\"v0.8.0\",\"html_url\":\"https://evil.example.com/x\"}", V("0.7.3"));
        Assert.Equal(AppUpdateCheckStatus.UpdateAvailable, bad.Status);
        Assert.Null(bad.ReleaseHtmlUrl);
    }

    private const string ListJson = """
        [
          {"tag_name":"v0.8.0-pre.3","prerelease":true},
          {"tag_name":"v0.8.0-pre.10","prerelease":true},
          {"tag_name":"v0.9.0","draft":true},
          {"tag_name":"v0.7.3"}
        ]
        """;

    [Fact]
    public void SelectFromReleasesListJson_Cases()
    {
        var stableOnly = AppUpdateChecker.SelectFromReleasesListJson(ListJson, V("0.7.3"), includePrerelease: false);
        Assert.Equal(AppUpdateCheckStatus.UpToDate, stableOnly.Status);

        var withPre = AppUpdateChecker.SelectFromReleasesListJson(ListJson, V("0.7.3"), includePrerelease: true);
        Assert.Equal(AppUpdateCheckStatus.UpdateAvailable, withPre.Status);
        Assert.Equal("v0.8.0-pre.10", withPre.LatestTagName);

        var alreadyNewest = AppUpdateChecker.SelectFromReleasesListJson(ListJson, V("0.8.0"), includePrerelease: true);
        Assert.Equal(AppUpdateCheckStatus.UpToDate, alreadyNewest.Status);
    }

    private sealed class StatusHandler(HttpStatusCode code, string body = "") : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) });
    }

    private const string AnnouncementFeed = """
        {"schemaVersion":1,"announcements":[{"id":"id1","enabled":true,"titleZh":"公告","titleEn":"News"}]}
        """;

    private static async Task<AppAnnouncementFetchResult> FetchAnnouncements(HttpMessageHandler handler,
        GitHubMirrorMode mode = GitHubMirrorMode.Official, CancellationToken token = default, string? url = null)
    {
        using var client = new HttpClient(handler);
        return await AppAnnouncementService.FetchDetailedAsync(new UpdateRoutes(client), V("0.8.6"),
            true, mode, null, token, url);
    }

    [Fact]
    public async Task AnnouncementFetchReturnsLocalizedItems()
    {
        var result = await FetchAnnouncements(new StatusHandler(HttpStatusCode.OK, AnnouncementFeed));
        Assert.True(result.Succeeded);
        Assert.Null(result.Failure);
        Assert.Equal(new AppAnnouncement("id1", "info", "公告", "", null, null), Assert.Single(result.Announcements));
    }

    [Theory]
    [InlineData("""{"schemaVersion":1,"announcements":[]}""")]
    [InlineData("""{"schemaVersion":1,"announcements":[{"id":"x","enabled":false,"titleEn":"Disabled"}]}""")]
    [InlineData("""{"schemaVersion":1,"announcements":[{"id":"x","enabled":true,"titleEn":"New","minVersion":"1.0"}]}""")]
    public async Task ValidEmptyAnnouncementFeedDoesNotRetry(string json)
    {
        var handler = new StubHttpMessageHandler().MapThrow("ghfast.top").Map("gist.githubusercontent.com", HttpStatusCode.OK, json);
        var result = await FetchAnnouncements(handler, GitHubMirrorMode.GhFastTop);
        Assert.True(result.Succeeded);
        Assert.Null(result.Failure);
        Assert.Empty(result.Announcements);
        Assert.Equal(0, handler.Hits("ghfast.top"));
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("[]")]
    [InlineData("""{"announcements":[]}""")]
    [InlineData("""{"schemaVersion":"1","announcements":[]}""")]
    [InlineData("""{"schemaVersion":2,"announcements":[]}""")]
    [InlineData("""{"schemaVersion":1}""")]
    [InlineData("""{"schemaVersion":1,"announcements":{}}""")]
    public async Task MalformedAnnouncementFeedIsNotASuccessfulEmptyResult(string json)
    {
        var result = await FetchAnnouncements(new StatusHandler(HttpStatusCode.OK, json));
        Assert.False(result.Succeeded);
        Assert.Equal(AppUpdateFailure.InvalidResponse, result.Failure);
        Assert.Empty(result.Announcements);
    }

    [Fact]
    public async Task AnnouncementFailurePreservesHttpStatus()
    {
        var result = await FetchAnnouncements(new StatusHandler(HttpStatusCode.InternalServerError, "private body"));
        Assert.False(result.Succeeded);
        Assert.Equal(AppUpdateFailure.Http, result.Failure);
        Assert.Equal(HttpStatusCode.InternalServerError, result.ResponseStatus);
        Assert.DoesNotContain("private body", result.ToString());
    }

    [Fact]
    public async Task AnnouncementFailuresDistinguishTimeoutNetworkAndCancellation()
    {
        foreach (var (error, reason) in new (Exception, AppUpdateFailure)[]
        {
            (new TimeoutException(), AppUpdateFailure.Timeout),
            (new OperationCanceledException(), AppUpdateFailure.Timeout),
            (new HttpRequestException(), AppUpdateFailure.Network),
            (new IOException(), AppUpdateFailure.Network),
            (new NetworkFailure(NetworkError.InvalidContent), AppUpdateFailure.Network),
            (new InvalidOperationException(), AppUpdateFailure.Unexpected)
        })
        {
            var result = await FetchAnnouncements(new ErrorHandler(error));
            Assert.False(result.Succeeded);
            Assert.Equal(reason, result.Failure);
        }

        var handler = new StubHttpMessageHandler().Map("github", HttpStatusCode.OK, AnnouncementFeed);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            FetchAnnouncements(handler, GitHubMirrorMode.GhFastTop, new CancellationToken(true)));
        Assert.Equal(0, handler.Hits("github"));
        var invalid = await FetchAnnouncements(new ErrorHandler(new InvalidOperationException()), url: "https://example.com/");
        Assert.False(invalid.Succeeded);
        Assert.Equal(AppUpdateFailure.InvalidResponse, invalid.Failure);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task AnnouncementMirrorRecoversFromInvalidJsonOrHttpErrors(HttpStatusCode status)
    {
        var handler = new StubHttpMessageHandler()
            .Map("ghfast.top", HttpStatusCode.OK, AnnouncementFeed)
            .Map("gist.githubusercontent.com", status, "invalid");
        var result = await FetchAnnouncements(handler, GitHubMirrorMode.GhFastTop);
        Assert.True(result.Succeeded);
        Assert.Equal("id1", Assert.Single(result.Announcements).Id);
        Assert.Equal(1, handler.Hits("gist.githubusercontent.com"));
        Assert.Equal(1, handler.Hits("ghfast.top"));
    }

    [Fact]
    public async Task AnnouncementMirrorFailureCannotBecomeSuccess()
    {
        var handler = new StubHttpMessageHandler().MapThrow("ghfast.top").MapThrow("gist.githubusercontent.com");
        var result = await FetchAnnouncements(handler, GitHubMirrorMode.GhFastTop);
        Assert.False(result.Succeeded);
        Assert.Equal(AppUpdateFailure.Network, result.Failure);
        Assert.Equal(1, handler.Hits("ghfast.top"));
    }

    [Fact]
    public async Task CheckAsync_Http404_TreatedAsUpToDate_And_500_AsFailed()
    {
        using var notFound = new HttpClient(new StatusHandler(HttpStatusCode.NotFound));
        var r404 = await AppUpdateChecker.CheckAsync(notFound, "https://api.github.com/repos/x/y", V("0.7.3"), false, CancellationToken.None);
        Assert.Equal(AppUpdateCheckStatus.UpToDate, r404.Status);

        using var error = new HttpClient(new StatusHandler(HttpStatusCode.InternalServerError));
        var r500 = await AppUpdateChecker.CheckAsync(error, "https://api.github.com/repos/x/y", V("0.7.3"), false, CancellationToken.None);
        Assert.Equal(AppUpdateCheckStatus.Failed, r500.Status);
        Assert.Equal(AppUpdateFailure.Http, r500.Failure);
        Assert.Equal(HttpStatusCode.InternalServerError, r500.ResponseStatus);

        using var ok = new HttpClient(new StatusHandler(HttpStatusCode.OK, "{\"tag_name\":\"v0.8.0\"}"));
        var rOk = await AppUpdateChecker.CheckAsync(ok, "https://api.github.com/repos/x/y", V("0.7.3"), false, CancellationToken.None);
        Assert.Equal(AppUpdateCheckStatus.UpdateAvailable, rOk.Status);
    }

    [Fact]
    public async Task MalformedResponseDoesNotLeakItsBody()
    {
        using var client = new HttpClient(new StatusHandler(HttpStatusCode.OK, "unexpected response body"));
        var result = await AppUpdateChecker.CheckAsync(client, "https://api.github.com/repos/x/y", V("0.8.2"), false, default);
        Assert.Equal(AppUpdateFailure.InvalidResponse, result.Failure);
        Assert.DoesNotContain("unexpected response body", result.ToString());
    }

    private sealed class ErrorHandler(Exception error) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromException<HttpResponseMessage>(error);
    }

    [Theory]
    [InlineData(AppUpdateFailure.Network)]
    [InlineData(AppUpdateFailure.Timeout)]
    public async Task TransportFailuresAreClassifiedWithoutExposingExceptionText(AppUpdateFailure expected)
    {
        using var client = new HttpClient(new ErrorHandler(expected == AppUpdateFailure.Timeout
            ? new TaskCanceledException("transport detail")
            : new HttpRequestException("transport detail")));
        var result = await AppUpdateChecker.CheckAsync(client, "https://api.github.com/repos/x/y", V("0.8.2"), false, default);
        Assert.Equal(AppUpdateCheckStatus.Failed, result.Status);
        Assert.Equal(expected, result.Failure);
        Assert.DoesNotContain("transport detail", result.ToString());
    }

    [Fact]
    public void IsVersionSuppressed_NormalizesPrefix()
    {
        Assert.True(AppUpdateChecker.IsVersionSuppressed("v0.8.0", "0.8.0"));
        Assert.True(AppUpdateChecker.IsVersionSuppressed("0.8.0", "v0.8.0"));
        Assert.False(AppUpdateChecker.IsVersionSuppressed("v0.8.1", "0.8.0"));
        Assert.False(AppUpdateChecker.IsVersionSuppressed("v0.8.1", null));
    }

    private const string PackageName = "FireAxe-Next-0.8.7-win-x64.zip";
    private const string Url = "https://github.com/HadwinOFE/Fireaxe-Next/releases/download/v0.8.7/" + PackageName;
    private static readonly string Digest = new('A', 64);

    [Fact]
    public void ReleaseAndListSelectTheMatchingWindowsAssetAndNotes()
    {
        string json = $$"""
            {
              "tag_name":"v0.8.7.0",
              "body":"## 简体中文\r\n中文说明 ![demo](a.png)\n\n## English\n<img src=\"test\"> English notes",
              "assets":[
                {"name":"FireAxe-Next-0.8.6-win-x64.zip","browser_download_url":"https://github.com/old.zip"},
                {"name":"{{PackageName}}","browser_download_url":"https://outside.example/file.zip"},
                {"name":"{{PackageName}}.sha256","browser_download_url":"{{Url}}.sha256"},
                {"name":"{{PackageName}}","browser_download_url":"{{Url}}","size":12345,"digest":"sha256:{{Digest}}"}
              ]
            }
            """;
        var update = AppUpdateChecker.SelectFromLatestReleaseJson(json, V("0.8.6"));
        var list = AppUpdateChecker.SelectFromReleasesListJson("[" + json + ",{\"tag_name\":\"v0.8.5\"}]", default, true);
        Assert.Equal(update, list);
        Assert.True(update.IsMetadataFromOfficialSource);
        Assert.Equal(Url, update.PackageDownloadUrl);
        Assert.Equal(12345, update.PackageSizeBytes);
        Assert.Equal(Url + ".sha256", update.Sha256AssetUrl);
        Assert.Equal(Digest.ToLowerInvariant(), update.PackageSha256);
        Assert.Contains("![demo]", update.ReleaseBody);
        Assert.Equal("中文说明", AppUpdateChecker.ExtractLocalizedReleaseNotes(update.ReleaseBody, true));
        Assert.Equal("English notes", AppUpdateChecker.ExtractLocalizedReleaseNotes(update.ReleaseBody, false));
    }

    [Theory]
    [InlineData("http://github.com/a.zip")]
    [InlineData("https://github.com.evil.test/a.zip")]
    [InlineData("https://user@github.com/a.zip")]
    public void RejectsUnofficialAssetsAndMalformedDigests(string foreign)
    {
        string json = $$"""
            {"tag_name":"v0.8.7","assets":[
                {"name":"FireAxe-Next-0.8.7-win-arm64.zip","browser_download_url":"{{Url}}"},
                {"name":"{{PackageName}}","browser_download_url":"{{foreign}}","digest":"sha256:{{Digest}}x"},
                {"name":"{{PackageName}}.sha256","browser_download_url":"{{foreign}}"}
            ]}
            """;
        Assert.Null(AppUpdateChecker.SelectFromLatestReleaseJson(json, default).PackageDownloadUrl);
        var result = AppUpdateChecker.SelectFromLatestReleaseJson(json.Replace(foreign, Url), default);
        Assert.Equal(Url, result.PackageDownloadUrl);
        Assert.Null(result.PackageSha256);
    }

    [Theory]
    [InlineData("中文", "English")]
    [InlineData("更新亮点", "Highlights")]
    [InlineData("更新内容", "What's Changed")]
    [InlineData("变更", "Changelog")]
    public void NotesSelectLanguageInEitherOrder(string chinese, string english)
    {
        string raw = $"intro\n## {english}\nEN\n\n## {chinese}\nZH\n";
        Assert.Equal("EN", AppUpdateChecker.ExtractLocalizedReleaseNotes(raw, false));
        Assert.Equal("ZH", AppUpdateChecker.ExtractLocalizedReleaseNotes(raw, true));
        Assert.Equal("正文", AppUpdateChecker.ExtractLocalizedReleaseNotes(" ## 中文\n正文 ![img](x(y).png) <IMG />", false));
    }

    [Fact]
    public void DownloadTablePreservesLocalizedHighlights()
    {
        const string table = """
            ## 📥 下载 / Download

            | 文件 / Package | 下载 / Download | SHA-256 | 大小 / Size |
            |---|---|---|---:|
            | **Windows x64 便携版 / Portable（推荐 / Recommended）** | [立即下载 / Download](app.zip) | [校验文件 / Checksum](app.zip.sha256) | 89.3 MB |
            | LGPL 重新链接材料 / Relinking materials | [下载 / Download](lgpl.zip) | [校验文件 / Checksum](lgpl.zip.sha256) | 4.2 MB |

            > 解压并运行 `FireAxeNext.exe`。
            >
            > Extract and run `FireAxeNext.exe`.
            """;
        const string stable = """
            FireAxe Next 用来管理《求生之路 2》的创意工坊模组和本地 VPK。

            ## 本版亮点
            - **更新。** 支持后台下载。
            ## 下载与校验
            Get-FileHash
            ## 系统要求与已知限制
            Windows
            **English · What's new, installation and known limitations**
            FireAxe Next manages Workshop mods and local VPKs.
            ## Highlights
            - **Updates.** Download in the background.
            ## Download & Verify
            Get-FileHash
            ## System requirements & known limitations
            Windows
            ## Feedback & Security
            **Full Changelog**: https://example.org/compare
            """;
        const string prerelease = """
            ## 本版亮点
            测试构建，基于提交 abc123。
            ## Highlights
            Test build from commit abc123.

            ---

            SteamKit2 3.5.0 (LGPL 2.1 §6)
            """;

        foreach (string notes in new[] { stable, prerelease })
        foreach (bool chinese in new[] { true, false })
        {
            string combined = $"{table}\n\n{notes}";
            var expected = AppUpdateChecker.ExtractLocalizedReleaseNoteEntries(notes, chinese);
            Assert.Single(expected);
            Assert.Equal(expected, AppUpdateChecker.ExtractLocalizedReleaseNoteEntries(combined, chinese));
            Assert.Equal(AppUpdateChecker.ExtractLocalizedReleaseNotes(notes, chinese),
                AppUpdateChecker.ExtractLocalizedReleaseNotes(combined, chinese));
        }
    }

    [Fact]
    public void OnlyLocalizedHighlightsBecomePlainEntries()
    {
        const string raw = """
            # 中文
            ## 本版亮点
            - **切换代理无需重启。** 支持 `time_updated` 和 [指南](https://example.com)
              续行
            + *新功能* ![截图](x.png) <img src="test"/>
            ## 下载与校验
            ```powershell
            Get-FileHash foo
            ```
            ## 系统要求
            Windows
            ---
            # English
            ### Highlights
            * **Title:** Read [docs](url) and ~~old~~ __new__ `code`
            ### Download & Verify
            hash
            ## Feedback & Security
            **Full Changelog**
            """;
        Assert.Equal("• 切换代理无需重启。 支持 time_updated 和 指南 续行\n\n• 新功能",
            AppUpdateChecker.ExtractLocalizedReleaseNotes(raw, true));
        Assert.Equal("• Title: Read docs and old new code", AppUpdateChecker.ExtractLocalizedReleaseNotes(raw, false));
        Assert.Equal(new ReleaseNoteEntry("Title:", "Read docs and old new code", true),
            Assert.Single(AppUpdateChecker.ExtractLocalizedReleaseNoteEntries(raw, false)));
        Assert.Equal(new ReleaseNoteEntry("切换代理无需重启。", "支持 time_updated 和 指南 续行", true),
            AppUpdateChecker.ExtractLocalizedReleaseNoteEntries(raw, true)[0]);
    }

    [Theory]
    [InlineData("## 中文\n简介\n### 本版亮点 ###\n- 新功能\n### 下载", "• 新功能")]
    [InlineData("# 中文\n正文\n**English**\nother", "正文")]
    [InlineData("## Highlights\n- Fallback\n---\nother", "• Fallback")]
    [InlineData("## English\n> Paragraph\n**Full Changelog** link", "Paragraph")]
    [InlineData("Intro\ntext\n\n- first\n  continued\n\n  second", "Intro text\n\n• first continued\n\nsecond")]
    public void NotesRespectFallbackAndBoundaries(string raw, string expected)
        => Assert.Equal(expected, AppUpdateChecker.ExtractLocalizedReleaseNotes(raw, true));

    [Fact]
    public void NotesAreBoundedWithoutSplittingUtf8Characters()
    {
        var result = AppUpdateChecker.SelectFromLatestReleaseJson(
            "{\"tag_name\":\"v1.0\",\"body\":\"" + new string('中', 70000) + "\"}", default);
        Assert.InRange(Encoding.UTF8.GetByteCount(result.ReleaseBody!), 65534, 65536);
        string notes = AppUpdateChecker.ExtractLocalizedReleaseNotes(result.ReleaseBody, true)!;
        Assert.InRange(Encoding.UTF8.GetByteCount(notes), 16382, 16384);
        Assert.DoesNotContain('\uFFFD', notes);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("  package.zip\r\n", true)]
    [InlineData(" *bin/PACKAGE.ZIP", true)]
    [InlineData("    C:\\tmp\\Package.zip", true)]
    [InlineData("  another.zip", false)]
    [InlineData("package.zip", false)]
    [InlineData("\n  package.zip", false)]
    [InlineData("g  package.zip", false)]
    public void ChecksumFileMustMatchNameWhenPresent(string suffix, bool valid)
    {
        Assert.Equal(valid, AppUpdateChecker.TryParseSha256File(Digest + suffix, "package.zip", out string parsed));
        Assert.Equal(valid ? Digest.ToLowerInvariant() : "", parsed);
    }

    [Theory]
    [InlineData("http://mirror.example/")]
    [InlineData("https://me:password@mirror.example/")]
    [InlineData("https://@mirror.example/")]
    [InlineData("https://mirror.example:0/")]
    [InlineData("https://mirror.example?q=1")]
    [InlineData("https://mirror.example/#")]
    [InlineData("mirror.example")]
    [InlineData("https://localhost/")]
    [InlineData("https://127.1/")]
    [InlineData("https://192.168.0.1/")]
    [InlineData("https://169.254.0.10/")]
    [InlineData("https://[::1]/")]
    [InlineData("https://[::ffff:10.0.0.1]/")]
    [InlineData("https://[fe80::1]/")]
    public void InvalidMirrorDoesNotRewriteOfficialUrl(string prefix)
    {
        Assert.False(AppUpdateChannel.TryNormalizeCustomPrefix(prefix, out var normalized));
        Assert.Null(normalized);
        var official = new Uri(Url);
        Assert.Same(official, AppUpdateChannel.RewriteDownloadUrl(official, GitHubMirrorMode.Custom, prefix));
    }

    [Theory]
    [InlineData("https://GITHUB.COM/test", true)]
    [InlineData("https://objects.githubusercontent.com/test", true)]
    [InlineData("https://release-assets.githubusercontent.com/test", true)]
    [InlineData("https://raw.githubusercontent.com/test", true)]
    [InlineData("https://gist.githubusercontent.com/test", true)]
    [InlineData("https://api.github.com/test", false)]
    [InlineData("https://github.com.example/test", false)]
    [InlineData("https://github.com@evil.example/test", false)]
    [InlineData("http://github.com/test", false)]
    public void OnlyOfficialDownloadHostsAreRewritten(string url, bool allowed)
    {
        var uri = new Uri(url);
        Assert.Equal(allowed, AppUpdateChannel.IsAllowedGitHubHost(uri));
        Assert.Equal("https://gh-proxy.com/", AppUpdateChannel.GetPresetPrefix(GitHubMirrorMode.GhProxyCom));
        Assert.Equal("https://ghfast.top/", AppUpdateChannel.GetPresetPrefix(GitHubMirrorMode.GhFastTop));
        Assert.True(AppUpdateChannel.TryNormalizeCustomPrefix("  https://Mirror.example/path ", out var prefix));
        Assert.Equal("https://mirror.example/path/", prefix);
        var result = AppUpdateChannel.RewriteDownloadUrl(uri, GitHubMirrorMode.Custom, prefix);
        Assert.Equal(allowed ? prefix + uri.AbsoluteUri : uri.AbsoluteUri, result.AbsoluteUri);
    }

    private sealed class FallbackHandler(HttpStatusCode first, HttpStatusCode second = HttpStatusCode.OK) : HttpMessageHandler
    {
        internal List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(Requests.Count == 1 ? first : second)
            {
                Content = new StringContent("{\"tag_name\":\"v0.8.7\"}")
            });
        }
    }

    [Theory]
    [InlineData("api.github.com", HttpStatusCode.OK, AppUpdateCheckStatus.UpdateAvailable, false)]
    [InlineData("api.github.com", HttpStatusCode.BadGateway, AppUpdateCheckStatus.Failed, false)]
    [InlineData("github.com", HttpStatusCode.NotFound, AppUpdateCheckStatus.UpToDate, false)]
    [InlineData("github.com", HttpStatusCode.BadGateway, AppUpdateCheckStatus.UpdateAvailable, true)]
    public async Task MirrorMetadataIsExplicitAndOnlyUsedOnSupportedFailures(
        string domain, HttpStatusCode code, AppUpdateCheckStatus status, bool mirrored)
    {
        var handler = new FallbackHandler(code);
        using var client = new HttpClient(handler);
        var result = await AppUpdateChecker.CheckAsync(client, $"https://{domain}/repos/x/y", default, false,
            GitHubMirrorMode.GhFastTop, null, default);
        Assert.Equal(status, result.Status);
        Assert.Equal(!mirrored, result.IsMetadataFromOfficialSource);
        Assert.Equal(mirrored ? 2 : 1, handler.Requests.Count);
        if (mirrored) Assert.Equal("https://ghfast.top/https://github.com/repos/x/y/releases/latest", handler.Requests[1].AbsoluteUri);
    }

    [Fact]
    public async Task MissingMirrorEndpointDoesNotHideOfficialFailure()
    {
        var handler = new FallbackHandler(HttpStatusCode.ServiceUnavailable, HttpStatusCode.NotFound);
        using var client = new HttpClient(handler);
        var result = await AppUpdateChecker.CheckAsync(client, "https://github.com/repos/x/y", default, true,
            GitHubMirrorMode.GhFastTop, null, default);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(AppUpdateFailure.Http, result.Failure);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, result.ResponseStatus);
    }

    [Fact]
    public async Task ApiResponseIsBounded()
    {
        using var client = new HttpClient(new StatusHandler(HttpStatusCode.OK,
            "{\"tag_name\":\"v1.0\"}" + new string(' ', 2 * 1024 * 1024)));
        var result = await AppUpdateChecker.CheckAsync(client, "https://api.github.com/repos/x/y", default, false, default);
        Assert.Equal(AppUpdateCheckStatus.Failed, result.Status);
    }
}
