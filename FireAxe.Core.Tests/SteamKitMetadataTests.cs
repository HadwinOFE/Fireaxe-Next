extern alias Gui;

using Xunit;
using Raw = SteamKit2.Internal.PublishedFileDetails;
using Priority = FireAxe.WorkshopMetadataSourcePriority;
using Kind = FireAxe.WorkshopMetadataFailureKind;
using Results = System.Collections.Generic.IReadOnlyDictionary<ulong, FireAxe.GetPublishedFileDetailsResult>;

namespace FireAxe.Core.Tests;

public sealed class SteamKitMetadataTests
{
    private const ulong Id = 2419345608;
    private static Raw Item() => new()
    {
        publishedfileid = Id, result = 1, consumer_appid = 550, file_type = 0, time_updated = 100,
        file_url = "https://cdn.steamusercontent.com/item.vpk", title = "Example\n"
    };

    private static GetPublishedFileDetailsResult Validate(Raw raw, bool children = true) =>
        SteamKitAnonymousMetadataSource.ValidateAndConvertDetails(Id, raw, children, DateTimeOffset.FromUnixTimeSeconds(200));

    [Fact]
    public void MissingVisibilityIsNotPublic()
    {
        var raw = Item();
        Assert.False(Validate(raw).IsSucceeded);
        raw.visibility = 0;
        Assert.True(Validate(raw).IsSucceeded);
        Assert.Null(Validate(raw, false).Content.ChildCount);
        Assert.Equal(0, Validate(raw).Content.ChildCount);
        raw.children.Add(new() { publishedfileid = 5 });
        raw.children.Add(new() { publishedfileid = 5 });
        raw.children.Add(new());
        raw.visibility = 3;
        raw.preview_url = "https://example.invalid/x";
        var details = Validate(raw).Content;
        Assert.Equal("Example", details.Title);
        Assert.Empty(details.PreviewUrl);
        Assert.Equal([5UL], details.ChildIds);
        Assert.Equal(1, details.ChildCount);
    }

    [Theory]
    [InlineData(1, 1, false)]
    [InlineData(1, 2, false)]
    [InlineData(1, 3, true)]
    [InlineData(15, 0, false)]
    [InlineData(17, 0, false)]
    [InlineData(24, 0, false)]
    public void Restricted(int result, int visibility, bool banned)
    {
        var raw = Item();
        raw.result = (uint)result;
        raw.visibility = (uint)visibility;
        raw.banned = banned;
        Assert.Equal(Kind.AccessRestricted, Validate(raw).FailureKind);
    }

    [Fact]
    public void InvalidFieldsNeverProduceDownloads()
    {
        var raw = Item();
        raw.visibility = 0;
        raw.result = 9;
        Assert.Equal(GetPublishedFileDetailsResultStatus.InvalidPublishedFileId, Validate(raw).Status);
        raw.result = 1;
        raw.publishedfileid++;
        Assert.False(Validate(raw).IsSucceeded);
        raw.publishedfileid = Id;
        raw.consumer_appid = 551;
        Assert.False(Validate(raw).IsSucceeded);
        raw.consumer_appid = 550;
        raw.time_updated = 0;
        Assert.False(Validate(raw).IsSucceeded);
        raw.time_updated = 86601;
        Assert.False(Validate(raw).IsSucceeded);
        raw.time_updated = 100;
        raw.file_size = ulong.MaxValue;
        Assert.False(Validate(raw).IsSucceeded);
        raw.file_size = 123;
        raw.file_url = "https://example.invalid/mod.vpk";
        Assert.False(Validate(raw).IsSucceeded);
        raw.file_url = "bad";
        Assert.False(Validate(raw).IsSucceeded);
        raw.Resetfile_url();
        Assert.Equal(Kind.PendingDetails, Validate(raw).FailureKind);
        raw.file_type = 2;
        Assert.True(Validate(raw).Content.IsCollection);
    }

    private sealed class Anonymous(List<string> calls, GetPublishedFileDetailsResult result) : ISteamAnonymousWorkshopMetadataClient
    {
        public Task<Results> GetPublishedFileDetailsAsync(IEnumerable<ulong> publishedFileIds, IProxyLease lease,
            bool includeChildren, CancellationToken cancellationToken)
        {
            calls.Add("anonymous");
            return Task.FromResult<Results>(publishedFileIds.ToDictionary(id => id, _ => result));
        }

        public Task<SteamAnonymousTestResult> TestConnectionAsync(IProxyGenerationProvider isolatedRoutes, CancellationToken cancellationToken)
            => throw new NotSupportedException();
        public void Dispose() { }
    }

    private sealed class Handler(List<string> calls, int legacy) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var source = request.RequestUri!.Host switch
            {
                "api.steampowered.com" => request.Method == HttpMethod.Get ? "key" : "legacy",
                "steamworkshopdownloader.io" => "third",
                _ => "page"
            };
            calls.Add(source);
            string json = source switch
            {
                "third" => "[]",
                "key" => """{"response":{"publishedfiledetails":[]}}""",
                "legacy" => $$$"""{"response":{"publishedfiledetails":[{"publishedfileid":"2419345608","result":{{{legacy}}},"consumer_app_id":550,"file_url":"https://cdn.steamusercontent.com/mod.vpk"}]}}""",
                _ => ""
            };
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) });
        }
    }

    private static ProxyGenerationProvider Routes() => new(new(ProxyMode.Direct, null), "Test/1");

    [Theory]
    [InlineData(Priority.OfficialThenAnonymousThenThirdParty, "key legacy anonymous third")]
    [InlineData(Priority.ThirdPartyFirst, "third key legacy anonymous")]
    [InlineData(Priority.AnonymousBeforeKeylessHttp, "key anonymous legacy third")]
    public async Task SourceOrder(Priority priority, string expected)
    {
        List<string> calls = [];
        using var routes = Routes();
        using var lease = routes.Acquire();
        using var http = new HttpClient(new Handler(calls, 2));
        using var anonymous = new Anonymous(calls, new(null, GetPublishedFileDetailsResultStatus.Failed));
        await PublishedFileUtils.GetPublishedFileDetailsAsync(Id, http, "order-test", default,
            metadataOptions: new(true, true, priority, anonymous, lease));
        Assert.Equal(expected, string.Join(" ", calls));
    }

    [Theory]
    [InlineData(1, true, "legacy", true)]
    [InlineData(2, false, "legacy", false)]
    [InlineData(9, true, "legacy anonymous", true)]
    [InlineData(15, true, "legacy", false)]
    public async Task OnlyUnresolvedItemsReachAnonymous(int legacy, bool enabled, string expected, bool success)
    {
        List<string> calls = [];
        using var routes = Routes();
        using var lease = routes.Acquire();
        using var http = new HttpClient(new Handler(calls, legacy));
        var raw = Item();
        raw.visibility = 3;
        using var anonymous = new Anonymous(calls, Validate(raw));
        var result = await PublishedFileUtils.GetPublishedFileDetailsAsync(Id, http, null, default,
            metadataOptions: new(enabled, enabled, AnonymousClient: anonymous, Lease: lease));
        Assert.Equal(expected, string.Join(" ", calls));
        Assert.Equal(success, result.IsSucceeded);
        if (legacy == 15) Assert.Equal(Kind.AccessRestricted, result.FailureKind);
    }

    [Fact]
    public async Task RestrictedDependencyStopsBeforeThirdPartyAndPage()
    {
        List<string> calls = [];
        using var routes = Routes();
        using var lease = routes.Acquire();
        using var http = new HttpClient(new Handler(calls, 9));
        using var anonymous = new Anonymous(calls, new(null, GetPublishedFileDetailsResultStatus.Failed, failureKind: Kind.AccessRestricted));
        var result = await WorkshopDependencies.ResolveAsync(Id, http, null, default,
            metadataOptions: new(true, true, AnonymousClient: anonymous, Lease: lease));
        Assert.False(Assert.Single(result.Items).CanAdd);
        Assert.Equal(["legacy", "anonymous"], calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SharedRpcStopsOnlyAfterLastWaiterCancels(bool cancelBoth)
    {
        using var routes = Routes();
        using var lease = routes.Acquire();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        using var client = new SteamKitAnonymousMetadataSource(async (_, ids, _, token) =>
        {
            Interlocked.Increment(ref calls);
            using var registration = token.Register(() => cancelled.TrySetResult());
            await release.Task.WaitAsync(token);
            return ids.ToDictionary(id => id, _ => new GetPublishedFileDetailsResult(new(), GetPublishedFileDetailsResultStatus.Succeeded));
        });
        using var a = new CancellationTokenSource();
        using var b = new CancellationTokenSource();
        var first = client.GetPublishedFileDetailsAsync([Id], lease, true, a.Token);
        var second = client.GetPublishedFileDetailsAsync([Id], lease, true, b.Token);
        a.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.False(cancelled.Task.IsCompleted);
        Assert.Equal(1, calls);
        if (cancelBoth)
        {
            b.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));
        }
        else
        {
            release.SetResult();
            Assert.True((await second)[Id].IsSucceeded);
        }
    }

    [Fact]
    public async Task GenerationsDoNotShareFlightsAndBatchSizeIsBounded()
    {
        using var routes = Routes();
        using var old = routes.Acquire();
        List<ProxyGenerationId> seen = [];
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new SteamKitAnonymousMetadataSource(async (lease, ids, _, token) =>
        {
            seen.Add(lease.GenerationId);
            Assert.InRange(ids.Length, 1, 50);
            if (lease.GenerationId == old.GenerationId) await release.Task.WaitAsync(token);
            return new Dictionary<ulong, GetPublishedFileDetailsResult>();
        });
        var first = client.GetPublishedFileDetailsAsync([1], old, false, default);
        routes.PublishAfterSave(new(ProxyMode.Custom, null), "", "", () => { });
        using var current = routes.Acquire();
        await client.GetPublishedFileDetailsAsync(Enumerable.Range(1, 51).Select(i => (ulong)i), current, false, default)
            .WaitAsync(TimeSpan.FromSeconds(3));
        release.SetResult();
        await first;
        Assert.Equal([old.GenerationId, current.GenerationId, current.GenerationId], seen);
    }

    [Fact]
    public async Task OwnedClientsAndIsolatedTestFailClosedOnInvalidCustomRoute()
    {
        using var routes = new ProxyGenerationProvider(new(ProxyMode.Custom, null), "Test/1");
        using var lease = routes.Acquire();
        var factory = Assert.IsAssignableFrom<ISteamKitHttpClientFactoryLease>(lease);
        using var first = factory.CreateSteamKitHttpClient();
        using var second = factory.CreateSteamKitHttpClient();
        Assert.NotSame(first, second);
        Assert.Equal(TimeSpan.FromSeconds(20), second.Timeout);
        first.Dispose();
        foreach (var http in new[] { second, lease.Http })
            Assert.Equal(NetworkError.Configuration, (await Assert.ThrowsAsync<NetworkFailure>(
                () => http.GetAsync("https://example.invalid"))).Reason);
        using var client = new SteamKitAnonymousMetadataSource();
        Assert.Equal(NetworkError.Configuration, (await client.TestConnectionAsync(routes, default)).NetworkError);
    }

    [Fact]
    public void NewAndLegacySettings()
    {
        using var temp = new TempDirectory();
        using var fresh = DocumentDirectoryMigrationTests.Open(temp.Path);
        Assert.False(fresh.IsSteamAnonymousWorkshopMetadataEnabled);
        Assert.False(fresh.IsThirdPartyWorkshopMetadataEnabled);
        Assert.Equal(Priority.OfficialThenAnonymousThenThirdParty, fresh.WorkshopMetadataSourcePriority);
        var file = Path.Join(temp.Path, Gui::FireAxe.AppSettings.SettingsFileName);
        File.WriteAllText(file, """{"IsThirdPartyWorkshopMetadataEnabled":true}""");
        using var old = DocumentDirectoryMigrationTests.Open(temp.Path);
        Assert.Equal(Priority.ThirdPartyFirst, old.WorkshopMetadataSourcePriority);
        File.WriteAllText(file, """{"IsThirdPartyWorkshopMetadataEnabled":true,"WorkshopMetadataSourcePriority":0}""");
        using var explicitOrder = DocumentDirectoryMigrationTests.Open(temp.Path);
        Assert.Equal(Priority.OfficialThenAnonymousThenThirdParty, explicitOrder.WorkshopMetadataSourcePriority);
        explicitOrder.SaveWorkshopMetadata(true, false, Priority.AnonymousBeforeKeylessHttp);
        using var saved = DocumentDirectoryMigrationTests.Open(temp.Path);
        Assert.True(saved.IsSteamAnonymousWorkshopMetadataEnabled);
        Assert.False(saved.IsThirdPartyWorkshopMetadataEnabled);
        Assert.Equal(Priority.AnonymousBeforeKeylessHttp, saved.WorkshopMetadataSourcePriority);
    }
}
