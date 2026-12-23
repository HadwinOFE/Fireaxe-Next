using System.Net;
using System.Text;
using Xunit;

namespace FireAxe.Core.Tests;

public sealed class OptionalThirdPartyMetadataTests
{
    private sealed class RecordingRoutes(Func<HttpRequestMessage, string?, HttpResponseMessage> respond)
        : HttpMessageHandler, IProxyGenerationProvider
    {
        public RecordingRoutes(Func<HttpRequestMessage, HttpResponseMessage> respond) : this((request, _) => respond(request)) { }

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
            return respond(request, request.Content is null ? null : LastBody);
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
    [InlineData("[{\"result\":1,\"publishedfileid\":\"2121557118\",\"consumer_appid\":550,\"visibility\":1}]")]
    [InlineData("[{\"result\":1,\"publishedfileid\":\"2121557118\",\"consumer_appid\":550,\"visibility\":2}]")]
    [InlineData("[{\"result\":1,\"publishedfileid\":\"2121557118\",\"consumer_appid\":550}]")]
    [InlineData("[{\"result\":1,\"publishedfileid\":\"2121557118\",\"consumer_appid\":550,\"visibility\":null}]")]
    [InlineData("[{\"result\":1,\"publishedfileid\":\"2121557118\",\"consumer_appid\":550,\"visibility\":\"bad\"}]")]
    [InlineData("[{\"result\":1,\"publishedfileid\":\"2121557118\",\"consumer_appid\":550,\"visibility\":4}]")]
    public void ParseResponse_RejectsRestrictedWrongAppCollectionsOrMissing(string json)
    {
        var res = SteamWorkshopDownloaderMetadataSource.ParseResponse(json, 2121557118UL, WorkshopRouteDiagnostics.IsSteamPreviewImage);
        Assert.Equal(OptionalMetadataFetchStatus.NotFoundOrRestricted, res.Status);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("3")]
    [InlineData("\"0\"")]
    [InlineData("\"3\"")]
    public async Task Visibility_PublicAndUnlisted_AcceptedInBothPaths(string visibilityJson)
    {
        string displayJson = $$"""
        [{"result":1,"publishedfileid":"2419345608","consumer_appid":550,"visibility":{{visibilityJson}},"banned":false,
          "title":"The Undead Zone (Remastered)","preview_url":"https://images.steamusercontent.com/ugc/1/cover.jpg"}]
        """;
        var display = SteamWorkshopDownloaderMetadataSource.ParseResponse(
            displayJson, 2419345608UL, WorkshopRouteDiagnostics.IsSteamPreviewImage);
        Assert.Equal(OptionalMetadataFetchStatus.Succeeded, display.Status);
        Assert.Equal("The Undead Zone (Remastered)", display.Metadata!.Title);

        string detailsJson = $$"""
        [{"result":1,"publishedfileid":"2419345608","consumer_appid":550,"visibility":{{visibilityJson}},"banned":false,
          "title":"The Undead Zone (Remastered)","file_url":"https://cdn.steamusercontent.com/ugc/1/mod.vpk",
          "preview_url":"https://images.steamusercontent.com/ugc/1/cover.jpg","file_size":"381084317",
          "time_updated":1781019932,"num_children":1,"children":[{"publishedfileid":"2618683747","sortorder":1,"file_type":0}]}]
        """;
        using var handler = new RecordingRoutes(request =>
        {
            Assert.Equal("steamworkshopdownloader.io", request.RequestUri!.Host);
            return new(HttpStatusCode.OK) { Content = new StringContent(detailsJson) };
        });
        using var client = new HttpClient(handler);
        var results = await PublishedFileUtils.GetPublishedFileDetailsAsync(
            [2419345608UL], client, null, default, useThirdParty: true);
        Assert.Equal(1, handler.Hits);
        Assert.True(results[2419345608UL].IsSucceeded);
        Assert.Equal([2618683747UL], results[2419345608UL].Content.ChildIds);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("2")]
    [InlineData("missing")]
    [InlineData("null")]
    [InlineData("\"bad\"")]
    [InlineData("4")]
    [InlineData("true")]
    public async Task FetchThirdParty_RejectsRestrictedMissingOrInvalidVisibility(string visibility)
    {
        string visibilityField = visibility == "missing" ? "" : $"\"visibility\":{visibility},";
        string rejectedItem = $$"""
            {"publishedfileid":"2","result":1,"consumer_appid":550,{{visibilityField}}"banned":false,
             "file_url":"https://cdn.steamusercontent.com/mod.vpk","preview_url":"https://images.steamusercontent.com/a.jpg",
             "file_size":"456","time_updated":123,"file_description":"thirdparty"}
            """;
        using var handler = new RecordingRoutes((request, body) =>
        {
            if (request.RequestUri!.Host == "steamworkshopdownloader.io")
                return new(HttpStatusCode.OK) { Content = new StringContent("[" + Item(1) + "," + rejectedItem + "]") };
            Assert.Equal("api.steampowered.com", request.RequestUri.Host);
            Assert.NotNull(body);
            Assert.Contains("itemcount=1", body);
            return new(HttpStatusCode.OK) { Content = new StringContent(
                "{\"response\":{\"publishedfiledetails\":[" + Item(2).Replace("\"description\"", "\"official\"") + "]}}") };
        });
        using var client = new HttpClient(handler);
        var results = await PublishedFileUtils.GetPublishedFileDetailsAsync(
            [1UL, 2UL], client, null, default, useThirdParty: true);
        Assert.Equal("description", results[1UL].Content.Description);
        Assert.Equal("official", results[2UL].Content.Description);
    }

    [Theory]
    [InlineData("https://thirdparty.invalid/evil.jpg")]
    [InlineData("http://images.steamusercontent.com/ugc/2/cover.jpg")]
    [InlineData("https://user:pass@images.steamusercontent.com/ugc/2/cover.jpg")]
    public void ParseResponse_DropsUntrustedPreviewUrls(string previewUrl)
    {
        string json = $$"""
        [{"result":1,"publishedfileid":"2121557118","consumer_appid":550,"visibility":0,"title":"X","preview_url":"{{previewUrl}}"}]
        """;
        var res = SteamWorkshopDownloaderMetadataSource.ParseResponse(json, 2121557118UL, WorkshopRouteDiagnostics.IsSteamPreviewImage);
        Assert.Equal(OptionalMetadataFetchStatus.Succeeded, res.Status);
        Assert.Null(res.Metadata!.ValidatedSteamPreviewUrl);
    }

    private static string Item(ulong id) => $$"""
        {"publishedfileid":"{{id}}","result":1,"consumer_appid":550,"visibility":0,"banned":false,
         "file_url":"https://cdn.steamusercontent.com/mod.vpk","preview_url":"https://images.steamusercontent.com/a.jpg",
         "file_size":"456","time_updated":123,"file_description":"description","tags":[{"tag":"map"}]}
        """;

    [Fact]
    public async Task ThirdPartyBatchesCompleteDetailsWithoutCredentials()
    {
        var bodies = new List<string>();
        using var handler = new RecordingRoutes((request, body) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(SteamWorkshopDownloaderMetadataSource.DefaultEndpoint, request.RequestUri!.AbsoluteUri);
            Assert.NotNull(body);
            bodies.Add(body);
            var ids = System.Text.Json.JsonSerializer.Deserialize<ulong[]>(body)!;
            return new(HttpStatusCode.OK) { Content = new StringContent("[" + string.Join(",", ids.Select(Item)) + "]") };
        });
        using var client = new HttpClient(handler);
        var results = await PublishedFileUtils.GetPublishedFileDetailsAsync(
            Enumerable.Range(1, 51).Select(i => (ulong)i), client, "secret", default, useThirdParty: true);
        Assert.Equal(2, bodies.Count);
        Assert.Equal("[51]", bodies[1]);
        Assert.False(handler.SawApiKeyHeader);
        Assert.False(handler.SawCookieHeader);
        Assert.Equal(51, results.Count);
        Assert.All(results.Values, result =>
        {
            var details = Assert.IsType<PublishedFileDetails>(result.Content);
            Assert.Equal("https://cdn.steamusercontent.com/mod.vpk", details.FileUrl);
            Assert.Equal("https://images.steamusercontent.com/a.jpg", details.PreviewUrl);
            Assert.Equal(456UL, details.FileSize);
            Assert.Equal(123UL, details.TimeUpdated);
            Assert.Equal("description", details.Description);
            Assert.Equal("map", Assert.Single(details.Tags!)!.Tag);
        });
    }

    [Fact]
    public async Task KeyedFallbackOnlySendsKeyAndMissingIdToSteam()
    {
        using var handler = new RecordingRoutes(request =>
        {
            if (request.RequestUri!.Host == "steamworkshopdownloader.io")
            {
                Assert.False(request.Headers.Contains("x-webapi-key"));
                return new(HttpStatusCode.OK) { Content = new StringContent("[" + Item(1) + "]") };
            }
            Assert.Equal("api.steampowered.com", request.RequestUri.Host);
            Assert.Equal("test-key", Assert.Single(request.Headers.GetValues("x-webapi-key")));
            Assert.EndsWith("publishedfileids[0]=2", Uri.UnescapeDataString(request.RequestUri.Query));
            return new(HttpStatusCode.OK) { Content = new StringContent(
                "{\"response\":{\"publishedfiledetails\":[" + Item(2) + "]}}") };
        });
        using var client = new HttpClient(handler);
        var results = await PublishedFileUtils.GetPublishedFileDetailsAsync(
            [1UL, 2UL], client, "test-key", default, useThirdParty: true);
        Assert.Equal(2, handler.Hits);
        Assert.All(results.Values, result => Assert.True(result.IsSucceeded));
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("failure")]
    [InlineData("not-array")]
    [InlineData("missing")]
    [InlineData("cdn.steamusercontent.com")]
    [InlineData("images.steamusercontent.com")]
    [InlineData("banned")]
    [InlineData("visibility")]
    [InlineData("wrong-game")]
    [InlineData("not-found")]
    [InlineData("future")]
    [InlineData("zero")]
    [InlineData("negative")]
    [InlineData("missing-time")]
    public async Task OnlyMissesFallBackToSteam(string scenario)
    {
        bool partial = scenario is not ("disabled" or "failure" or "not-array");
        int thirdParty = 0;
        using var handler = new RecordingRoutes((request, body) =>
        {
            if (request.RequestUri!.Host == "steamworkshopdownloader.io")
            {
                thirdParty++;
                if (scenario == "failure") throw new HttpRequestException();
                string second = scenario switch
                {
                    "missing" => "",
                    "banned" => "," + Item(2).Replace("false", "true"),
                    "visibility" => "," + Item(2).Replace(":0,", ":1,"),
                    "wrong-game" => "," + Item(2).Replace("550", "730"),
                    "not-found" => "," + Item(2).Replace(":1,", ":9,"),
                    "future" => "," + Item(2).Replace(":123,", $":{DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 90000},"),
                    "zero" => "," + Item(2).Replace(":123,", ":0,"),
                    "negative" => "," + Item(2).Replace(":123,", ":-1,"),
                    "missing-time" => "," + Item(2).Replace("\"time_updated\":123,", ""),
                    _ => "," + Item(2).Replace(scenario, "evil.invalid")
                };
                return new(HttpStatusCode.OK) { Content = new StringContent(scenario == "not-array" ? "{}" : "[" + Item(1) + second + "]") };
            }
            Assert.Equal("api.steampowered.com", request.RequestUri.Host);
            Assert.NotNull(body);
            Assert.Contains(partial ? "itemcount=1" : "itemcount=2", body);
            var items = (partial ? "" : Item(1) + ",") + Item(2);
            return new(HttpStatusCode.OK) { Content = new StringContent(
                "{\"response\":{\"publishedfiledetails\":[" + items.Replace("\"description\"", "\"official\"") + "]}}") };
        });
        using var client = new HttpClient(handler);
        var results = await PublishedFileUtils.GetPublishedFileDetailsAsync(
            [1UL, 2UL], client, null, default, useThirdParty: scenario != "disabled");
        Assert.Equal(scenario == "disabled" ? 0 : 1, thirdParty);
        Assert.Equal(partial ? "description" : "official", results[1].Content?.Description);
        Assert.Equal("official", results[2].Content?.Description);
    }

    [Fact]
    public async Task DisplayMetadataRejectsOversizedBodyBeforeParsing()
    {
        using var routes = new RecordingRoutes(_ =>
        {
            var content = new StringContent("[" + Item(1) + "]");
            content.Headers.ContentLength = 8 * 1024 * 1024 + 1;
            return new(HttpStatusCode.OK) { Content = content };
        });
        var source = new SteamWorkshopDownloaderMetadataSource();
        var result = await source.FetchDisplayMetadataAsync(1, true, false, routes, default);
        Assert.Equal(OptionalMetadataFetchStatus.Failed, result.Status);
        Assert.Null(result.Metadata);
        Assert.Equal(1, routes.Hits);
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
                    Content = new StringContent("""[{"result":1,"publishedfileid":"2121557118","consumer_appid":550,"visibility":0,"title":"X"}]""")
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
