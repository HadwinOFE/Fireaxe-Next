using System.Net;
using System.Text;
using Xunit;

namespace FireAxe.Core.Tests;

public sealed class OptionalThirdPartyMetadataTests
{
    private sealed class RecordingRoutes(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler, IProxyGenerationProvider
    {
        public int Hits;
        public string? LastBody;
        public bool SawApiKeyHeader;
        public bool SawCookieHeader;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Hits);
            SawApiKeyHeader |= request.Headers.Contains("x-webapi-key");
            SawCookieHeader |= request.Headers.Contains("Cookie");
            if (request.Content != null)
            {
                LastBody = await request.Content.ReadAsStringAsync(ct);
            }
            return respond(request);
        }

        public IProxyLease Acquire() => new Lease(this);

        private sealed class Lease(RecordingRoutes owner) : IProxyLease
        {
            public ProxyGenerationId GenerationId => new(1);
            public ProxyRoute Route => new(ProxyMode.Direct, null);
            public HttpClient Http { get; } = new(owner, false);
            public IProxyLease Retain() => new Lease(owner);
            public void Dispose() => Http.Dispose();
        }
    }

    private sealed class NoopTransport : IVpkTransport
    {
        public Task<long?> ProbeLengthAsync(IProxyLease lease, Uri url, CancellationToken ct) => Task.FromResult<long?>(null);
        public Task<int> ReadSampleAsync(IProxyLease lease, Uri url, int maxBytes, CancellationToken ct) => Task.FromResult(maxBytes);
        public Task TransferAsync(IProxyLease lease, Uri url, string path, long? length,
            IProgress<TransferProgress> progress, ITransferControl control, CancellationToken ct) => Task.CompletedTask;
        public void Dispose() { }
    }

    [Fact]
    public async Task DisabledOrOfficialBlocked_MakesZeroRequests()
    {
        using var routes = new RecordingRoutes(_ => throw new InvalidOperationException("Must not make HTTP call."));
        var source = new SteamWorkshopDownloaderMetadataSource("https://example.invalid/api", _ => true);

        var disabled = await source.FetchDisplayMetadataAsync(2121557118UL, isEnabled: false,
            officialConfirmedInvalidOrRestricted: false, routes, CancellationToken.None);
        Assert.Equal(OptionalMetadataFetchStatus.Disabled, disabled.Status);
        Assert.Equal(0, routes.Hits);

        var blocked = await source.FetchDisplayMetadataAsync(2121557118UL, isEnabled: true,
            officialConfirmedInvalidOrRestricted: true, routes, CancellationToken.None);
        Assert.Equal(OptionalMetadataFetchStatus.BypassBlocked, blocked.Status);
        Assert.Equal(0, routes.Hits);
    }

    [Fact]
    public async Task EnabledManualFetch_SendsOnlySelectedId_StripsUntrustedPreview_AndZeroRetry()
    {
        const string validJson = """
        [
          {
            "result": 1,
            "publishedfileid": "2121557118",
            "creator": "76561198048089766",
            "consumer_appid": 550,
            "file_type": 0,
            "visibility": 0,
            "banned": false,
            "title": "Test Mod Title",
            "file_description": "Test description",
            "file_url": "https://cdn.steamusercontent.com/ugc/1/mod.vpk",
            "preview_url": "https://images.steamusercontent.com/ugc/2/cover.jpg",
            "tags": [{"tag": "Survivors"}, {"tag": "Models"}]
          }
        ]
        """;

        using var routes = new RecordingRoutes(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(validJson, Encoding.UTF8, "application/json")
        });
        var source = new SteamWorkshopDownloaderMetadataSource(
            "https://example.invalid/api",
            WorkshopRouteDiagnostics.IsSteamPreviewImage);

        var res = await source.FetchDisplayMetadataAsync(2121557118UL, isEnabled: true,
            officialConfirmedInvalidOrRestricted: false, routes, CancellationToken.None);

        Assert.Equal(OptionalMetadataFetchStatus.Succeeded, res.Status);
        Assert.NotNull(res.Metadata);
        Assert.Equal(1, routes.Hits);
        Assert.Equal("[2121557118]", routes.LastBody);
        Assert.False(routes.SawApiKeyHeader);
        Assert.False(routes.SawCookieHeader);
        Assert.Equal("Test Mod Title", res.Metadata.Title);
        Assert.Equal("76561198048089766", res.Metadata.CreatorId);
        Assert.Equal("Test description", res.Metadata.Description);
        Assert.Equal(["Survivors", "Models"], res.Metadata.Tags);
        Assert.Equal("https://images.steamusercontent.com/ugc/2/cover.jpg", res.Metadata.ValidatedSteamPreviewUrl);

        // Verify failure makes strictly one single-shot request (no auto retry).
        using var failRoutes = new RecordingRoutes(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var failSource = new SteamWorkshopDownloaderMetadataSource(
            "https://example.invalid/api",
            WorkshopRouteDiagnostics.IsSteamPreviewImage);
        var failRes = await failSource.FetchDisplayMetadataAsync(2121557118UL, isEnabled: true,
            officialConfirmedInvalidOrRestricted: false, failRoutes, CancellationToken.None);
        Assert.Equal(OptionalMetadataFetchStatus.Failed, failRes.Status);
        Assert.Equal(NetworkError.Service, failRes.Error);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failRes.HttpStatus);
        Assert.Equal(1, failRoutes.Hits);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[{\"result\":9,\"publishedfileid\":\"2121557118\"}]")]
    [InlineData("[{\"result\":1,\"publishedfileid\":\"2121557118\",\"consumer_appid\":4000}]")]
    [InlineData("[{\"result\":1,\"publishedfileid\":\"2121557118\",\"consumer_appid\":550,\"file_type\":2}]")]
    [InlineData("[{\"result\":1,\"publishedfileid\":\"2121557118\",\"consumer_appid\":550,\"banned\":true}]")]
    [InlineData("[{\"result\":1,\"publishedfileid\":\"2121557118\",\"consumer_appid\":550,\"visibility\":2}]")]
    public void ParseResponse_RejectsRestrictedWrongAppCollectionsOrMissing(string json)
    {
        var res = SteamWorkshopDownloaderMetadataSource.ParseResponse(json, 2121557118UL, WorkshopRouteDiagnostics.IsSteamPreviewImage);
        Assert.Equal(OptionalMetadataFetchStatus.NotFoundOrRestricted, res.Status);
    }

    [Theory]
    [InlineData("https://thirdparty.invalid/evil.jpg")]
    [InlineData("http://images.steamusercontent.com/ugc/2/cover.jpg")]
    [InlineData("https://user:pass@images.steamusercontent.com/ugc/2/cover.jpg")]
    public void ParseResponse_DropsUntrustedPreviewUrls(string previewUrl)
    {
        string json = $$"""
        [{"result":1,"publishedfileid":"2121557118","consumer_appid":550,"title":"X","preview_url":"{{previewUrl}}"}]
        """;
        var res = SteamWorkshopDownloaderMetadataSource.ParseResponse(json, 2121557118UL, WorkshopRouteDiagnostics.IsSteamPreviewImage);
        Assert.Equal(OptionalMetadataFetchStatus.Succeeded, res.Status);
        Assert.Null(res.Metadata!.ValidatedSteamPreviewUrl);
    }

    [Fact]
    public async Task WorkshopVpkAddon_TrySetOptionalDisplayPreviewSource_NeverOverridesExistingOrTriggersSave()
    {
        using var temp = new TempDirectory();
        var root = new AddonRoot
        {
            TaskScheduler = TaskScheduler.Default,
            DirectoryPath = temp.Path,
        };
        using var block = root.BlockAutoCheck();
        var addon = AddonNode.Create<WorkshopVpkAddon>(root);
        addon.Name = "MyMod";
        addon.PublishedFileId = 2121557118;
        root.RequestSave = false;

        // Untrusted URL rejected.
        Assert.False(addon.TrySetOptionalDisplayPreviewSource("https://evil.invalid/a.jpg"));
        Assert.Null(addon.PreviewSource);
        Assert.False(root.RequestSave);

        // Trusted Steam URL applied when no cover exists, without dirtying save or details cache.
        const string steamCover = "https://images.steamusercontent.com/ugc/2/cover.jpg";
        Assert.True(addon.TrySetOptionalDisplayPreviewSource(steamCover));
        Assert.Equal(steamCover, addon.PreviewSource);
        Assert.Null(addon.PublishedFileDetailsCache);
        Assert.False(root.RequestSave);

        // Does not overwrite existing PreviewSource.
        Assert.False(addon.TrySetOptionalDisplayPreviewSource("https://images.steamusercontent.com/ugc/3/other.jpg"));
        Assert.Equal(steamCover, addon.PreviewSource);

        // Does not override linked local image or CustomImagePath.
        var addon2 = AddonNode.Create<WorkshopVpkAddon>(root);
        addon2.Name = "WithCustom";
        addon2.PublishedFileId = 2121557119;
        File.WriteAllBytes(Path.Join(temp.Path, "local.png"), [1, 2, 3]);
        addon2.CustomImagePath = "local.png";
        Assert.False(addon2.TrySetOptionalDisplayPreviewSource(steamCover));
        Assert.Null(addon2.PreviewSource);

        await root.DisposeAsync();
    }

    [Fact]
    public async Task Diagnostics_IncludeThirdParty_IsOptInAndAppearsInReportOnlyWhenRequested()
    {
        Assert.True(RouteDiagnosticsCliParser.TryParse(["--include-thirdparty"], out var opts, out _, out _));
        Assert.True(opts!.IncludeThirdParty);
        Assert.True(RouteDiagnosticsCliParser.TryParse([], out var defaultOpts, out _, out _));
        Assert.False(defaultOpts!.IncludeThirdParty);

        int thirdPartyHits = 0;
        using var routes = new RecordingRoutes(req =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url.Contains("/thirdparty"))
            {
                Interlocked.Increment(ref thirdPartyHits);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""[{"result":1,"publishedfileid":"2121557118","consumer_appid":550,"title":"X"}]""")
                };
            }
            if (url.Contains("/api"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"response":{"publishedfiledetails":[{"publishedfileid":"2121557118","result":1,"consumer_app_id":550,"preview_url":"https://images.steamusercontent.com/a.jpg","file_url":"https://cdn.steamusercontent.com/a.vpk"}]}}""")
                };
            }
            if (url.Contains("sharedfiles/filedetails"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("https://steamcommunity.com/sharedfiles/filedetails/?id=2121557118")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
        });

        using var transport = new NoopTransport();
        var offProfile = await WorkshopRouteDiagnostics.RunProfileAsync(
            "直连",
            ProxyMode.Direct,
            routes,
            [2121557118UL],
            transport,
            "https://api.example.invalid/api",
            id => $"https://steamcommunity.com/sharedfiles/filedetails/?id={id}",
            WorkshopRouteDiagnostics.IsSteamPreviewImage,
            ConnectionDiagnostics.IsSteamFile,
            CancellationToken.None,
            includeThirdParty: false,
            thirdPartyEndpoint: "https://tp.example.invalid/thirdparty");
        Assert.Equal(0, thirdPartyHits);
        Assert.Null(Assert.Single(offProfile.Items).ThirdPartyApi);

        var onProfile = await WorkshopRouteDiagnostics.RunProfileAsync(
            "直连",
            ProxyMode.Direct,
            routes,
            [2121557118UL],
            transport,
            "https://api.example.invalid/api",
            id => $"https://steamcommunity.com/sharedfiles/filedetails/?id={id}",
            WorkshopRouteDiagnostics.IsSteamPreviewImage,
            ConnectionDiagnostics.IsSteamFile,
            CancellationToken.None,
            includeThirdParty: true,
            thirdPartyEndpoint: "https://tp.example.invalid/thirdparty");
        Assert.Equal(1, thirdPartyHits);
        Assert.Equal(RouteProbeOutcomeKind.Succeeded, Assert.Single(onProfile.Items).ThirdPartyApi!.Kind);

        string md = WorkshopRouteDiagnostics.FormatMarkdownReport(
            new WorkshopRouteDiagnosticReport(DateTimeOffset.UtcNow, "电信", [2121557118UL], [onProfile]));
        Assert.Contains("第三方 API", md);
        Assert.DoesNotContain("tp.example.invalid", md);
    }
}
