using System.Net;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Xunit;

namespace FireAxe.Core.Tests;

public class WorkshopDependenciesTests
{
    private const string Key = "1234567890ABCDEF1234567890ABCDEF";

    private sealed class Handler(Func<HttpRequestMessage, string> reply) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        public List<string?> Keys { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add(request.RequestUri!);
                Keys.Add(request.Headers.TryGetValues("x-webapi-key", out var keys) ? keys.Single() : null);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply(request)) });
        }
    }

    private static Handler Graph(Func<ulong, ulong[]> edges) => new(request =>
    {
        var ids = Regex.Matches(Uri.UnescapeDataString(request.RequestUri!.Query), @"publishedfileids\[\d+\]=(\d+)")
            .Select(match => ulong.Parse(match.Groups[1].Value));
        return JsonConvert.SerializeObject(new
        {
            response = new
            {
                publishedfiledetails = ids.Select(id => new
                {
                    publishedfileid = id, consumer_appid = 550, result = 1, file_type = 0,
                    url = "https://example.invalid/a.vpk", file_size = 50, time_updated = 20, num_children = edges(id).Length,
                    children = edges(id).Select((child, i) => new { publishedfileid = child.ToString(), sortorder = i, file_type = 0 }).Reverse()
                }).ToArray()
            }
        });
    });

    private sealed class Capture : IProgress<WorkshopDependencyProgressSnapshot>
    {
        public WorkshopDependencyProgressSnapshot Last { get; private set; } = null!;
        public void Report(WorkshopDependencyProgressSnapshot value) => Last = value;
    }

    [Theory]
    [InlineData(NetworkError.Timeout, WorkshopDependencyVerificationReason.PageTimeout)]
    [InlineData(NetworkError.Network, WorkshopDependencyVerificationReason.NetworkUnreachable)]
    [InlineData(NetworkError.Tls, WorkshopDependencyVerificationReason.NetworkUnreachable)]
    [InlineData(null, WorkshopDependencyVerificationReason.PageUnparseable)]
    public async Task MissingChildrenRequirePageConfirmation(NetworkError? error, WorkshopDependencyVerificationReason reason)
    {
        using var client = new HttpClient(new Handler(request => request.Method == HttpMethod.Post
            ? Fixtures.LegacyOk : error.HasValue ? throw new NetworkFailure(error.Value) : "<html></html>"));
        var capture = new Capture();
        var result = await WorkshopDependencies.ResolveAsync(1645404411, client, null, default, progress: capture);
        var item = Assert.Single(result.Items);
        Assert.True(item.Available);
        Assert.False(item.Verified);
        Assert.True(result.Incomplete);
        Assert.Equal(reason, item.VerificationReason);
        Assert.Equal([WorkshopDependencyStage.ReadingWorkshopPage], capture.Last.FailedStages);
    }

    [Fact]
    public async Task EmptyArrayWithoutCountCannotConfirmAbsence()
    {
        using var client = new HttpClient(new Handler(request => request.Method == HttpMethod.Post
            ? Fixtures.DetailsJson("""
                "result":1,"consumer_appid":550,"file_url":"https://example.com/mod.vpk",
                "file_size":77996,"time_updated":12345,"children":[]
                """) : "<html></html>"));
        var result = await WorkshopDependencies.ResolveAsync(1, client, null, default);
        Assert.False(Assert.Single(result.Items).Verified);
        Assert.True(result.Incomplete);
    }

    [Theory]
    [InlineData(0, 42)]
    [InlineData(10, 0)]
    public async Task PartialVersionStaysPending(int time, int size)
    {
        using var client = new HttpClient(new Handler(_ => Fixtures.DetailsJson($$"""
            "consumer_appid":550,"result":1,"file_url":"https://example.com/mod.vpk",
            "time_updated":{{time}},"file_size":{{size}},"num_children":0,"children":[]
            """)));
        var result = await WorkshopDependencies.ResolveAsync(1, client, null, default);
        var item = Assert.Single(result.Items);
        Assert.False(item.Available);
        Assert.True(item.CanAdd);
        Assert.True(result.Incomplete);
        Assert.Equal(WorkshopDependencyLookupStatus.Unverified, item.LookupStatus);
        Assert.Equal(WorkshopMetadataFailureKind.PendingDetails, item.FailureKind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Key)]
    public async Task ExplicitEmptyChildrenAreVerified(string? key)
    {
        var handler = new Handler(_ => Fixtures.DetailsJson("""
            "result":1,"consumer_appid":550,"file_url":"https://example.com/mod.vpk",
            "file_size":77996,"time_updated":12345,"num_children":0,"children":[]
            """));
        using var client = new HttpClient(handler);
        var capture = new Capture();
        var result = await WorkshopDependencies.ResolveAsync(1, client, key, default, progress: capture);
        Assert.False(result.Incomplete);
        var item = Assert.Single(result.Items);
        Assert.True(item.Verified);
        Assert.Equal(WorkshopDependencyVerificationReason.Verified, item.VerificationReason);
        Assert.Empty(capture.Last.FailedStages!);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task OrdinaryLibraryChecksDoNotFetchDependencyPagesOrChildLists()
    {
        var handler = Graph(_ => [999]);
        using var client = new HttpClient(handler);
        var results = await PublishedFileUtils.GetPublishedFileDetailsAsync(
            Enumerable.Range(1, 900).Select(i => (ulong)i), client, Key, default);
        Assert.Equal(900, results.Count);
        Assert.Equal(18, handler.Requests.Count);
        Assert.All(handler.Requests, uri =>
        {
            Assert.Equal("api.steampowered.com", uri.Host);
            Assert.DoesNotContain("includechildren", uri.Query);
        });
    }

    [Fact]
    public async Task ExplicitZeroWithoutChildArrayIsDefinitive()
    {
        var handler = new Handler(_ => Fixtures.DetailsJson("""
            "consumer_appid":550,"result":1,"file_type":0,"file_size":50,"time_updated":20,"num_children":0,"url":"https://example.invalid/a"
            """));
        using var client = new HttpClient(handler);
        var result = await WorkshopDependencies.ResolveAsync(1, client, Key, default);
        Assert.False(result.Incomplete);
        Assert.True(Assert.Single(result.Items).Verified);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task TruncatedPageCannotConfirmAbsenceOfDependencies()
    {
        var handler = new Handler(request => request.Method == HttpMethod.Post ? Fixtures.LegacyOk :
            new string(' ', 512 * 1024) + Section);
        using var client = new HttpClient(handler);
        var result = await WorkshopDependencies.ResolveAsync(1, client, null, default);
        Assert.True(result.Incomplete);
        Assert.False(Assert.Single(result.Items).Verified);
    }

    [Fact]
    public async Task KeyStaysOnDirectSteamRequestsAndNormalChecksDoNotExpand()
    {
        var direct = Graph(_ => []);
        var regular = new Handler(_ => Fixtures.LegacyOk);
        using var client = new HttpClient(new SteamRequestHandler(regular, direct));
        await PublishedFileUtils.TestSteamApiKeyAsync(Key, client, default);
        await PublishedFileUtils.GetPublishedFileDetailsAsync(4, client, Key, default);
        await PublishedFileUtils.GetPublishedFileDetailsAsync(4, client, default);
        var result = await WorkshopDependencies.ResolveAsync(4, client, Key, default);
        Assert.False(result.Incomplete);
        Assert.Equal(3, direct.Requests.Count);
        Assert.All(direct.Requests, uri => Assert.DoesNotContain(Key, uri.AbsoluteUri));
        Assert.All(direct.Keys, value => Assert.Equal(Key, value));
        Assert.Null(Assert.Single(regular.Keys));
        Assert.Single(direct.Requests, uri => uri.Query.Contains("includechildren=true"));
        Assert.False(client.DefaultRequestHeaders.Contains("x-webapi-key"));
        using var invalid = new HttpRequestMessage(HttpMethod.Get, "https://steamcommunity.com/");
        invalid.Headers.Add("x-webapi-key", Key);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync(invalid));
    }

    [Theory]
    [InlineData(767999000)]
    [InlineData(169801737)]
    [InlineData(1127584577)]
    public async Task MutualPartsAreStableAndQueriedOncePerLevel(ulong start)
    {
        ulong[] ids = [767999000, 170360252, 169801737, 1127584577];
        var handler = Graph(id => ids.Where(other => other != id).ToArray());
        using var client = new HttpClient(handler);
        var result = await WorkshopDependencies.ResolveAsync(start, client, Key, default);
        Assert.False(result.Incomplete);
        Assert.Equal(ids.Where(id => id != start).Prepend(start), result.Items.Select(item => item.Id));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task DiamondAndSelfReferenceDoNotDuplicate()
    {
        var handler = Graph(id => id switch { 1 => [1, 2, 3], 2 or 3 => [4], _ => [1] });
        using var client = new HttpClient(handler);
        var result = await WorkshopDependencies.ResolveAsync(1, client, Key, default);
        Assert.Equal(new ulong[] { 1, 2, 3, 4 }, result.Items.Select(item => item.Id));
        Assert.False(result.Incomplete);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task DepthAndBatchCapsReturnExplicitlyIncompleteResults()
    {
        var handler = Graph(id => [id + 1]);
        using var deep = new HttpClient(handler);
        var result = await WorkshopDependencies.ResolveAsync(1, deep, Key, default);
        Assert.True(result.Truncated);
        Assert.Equal(WorkshopDependencyVerificationReason.Truncated, result.Items[^1].VerificationReason);
        Assert.Equal(6, result.Items.Count);

        var wideHandler = Graph(id => id == 1 ? Enumerable.Range(2, 110).Select(x => (ulong)x).ToArray() : []);
        using var wide = new HttpClient(wideHandler);
        result = await WorkshopDependencies.ResolveAsync(1, wide, Key, default);
        Assert.True(result.Truncated);
        Assert.Equal(100, result.Items.Count);
        Assert.Equal(3, wideHandler.Requests.Count);
    }

    private const string Section = """
        <a href="https://steamcommunity.com/sharedfiles/filedetails/?id=987">unrelated</a>
        <div class="requiredItemsContainer" id="RequiredItems">
          <a href="https://steamcommunity.com/workshop/filedetails/?id=25" target="_blank">
            <div class="requiredItem"><div>Part 2</div></div></a>
          <a href="https://steamcommunity.com/sharedfiles/filedetails/?id=25">Part 2</a>
        </div><a href="https://steamcommunity.com/workshop/filedetails/?id=666">collection</a>
        """;
    private const string NoDependencies = """<div class="workshopItemTitle"></div><div class="creatorsBlock"></div></html>""";

    [Fact]
    public async Task KeylessPageBeyond64KiBUsesOnlyRequiredItems()
    {
        var handler = new Handler(request => request.Method == HttpMethod.Post ? Fixtures.LegacyOk :
            request.RequestUri!.Query.Contains("id=25&") ? NoDependencies : new string(' ', 99000) + Section);
        using var client = new HttpClient(handler);
        var result = await WorkshopDependencies.ResolveAsync(1, client, null, default);
        Assert.False(result.Incomplete);
        Assert.Equal(new ulong[] { 1, 25 }, result.Items.Select(item => item.Id));
        Assert.Equal(4, handler.Requests.Count);
        Assert.All(handler.Keys, Assert.Null);
    }

    [Fact]
    public void MalformedOrBlockedPagesAreUnknown()
    {
        Assert.Null(WorkshopDependencies.ParsePage(Fixtures.HtmlError));
        Assert.Null(WorkshopDependencies.ParsePage(Section[..Section.LastIndexOf("</div>", StringComparison.Ordinal)]));
        Assert.Null(WorkshopDependencies.ParsePage(Section.Replace("steamcommunity.com", "example.invalid")));
        Assert.Null(WorkshopDependencies.ParsePage(NoDependencies.Replace("</html>", "")));
        Assert.Empty(WorkshopDependencies.ParsePage(NoDependencies)!);
    }

    [Fact]
    public async Task InconsistentChildCountDoesNotLoseKnownChildrenOrClaimSuccess()
    {
        var handler = new Handler(request => request.RequestUri!.Host == "steamcommunity.com" ? NoDependencies :
            Fixtures.DetailsJson("""
                "consumer_appid":550,"result":1,"file_type":0,"file_size":50,"time_updated":20,"num_children":2,"children":[{"publishedfileid":7}],"url":"https://example.invalid/a"
                """));
        using var client = new HttpClient(handler);
        var result = await WorkshopDependencies.ResolveAsync(1, client, Key, default);
        Assert.True(result.Incomplete);
        Assert.Equal(WorkshopDependencyVerificationReason.ChildCountMismatch, result.Items[0].VerificationReason);
        Assert.Equal(new ulong[] { 1, 7 }, result.Items.Select(item => item.Id));
        Assert.All(handler.Requests.Zip(handler.Keys), pair =>
        {
            if (pair.First.Host == "steamcommunity.com") Assert.Null(pair.Second);
        });
    }

    [Fact]
    public async Task CollectionDoesNotExpandOrOfferDownload()
    {
        var handler = new Handler(_ => Fixtures.DetailsJson("""
            "consumer_appid":550,"result":1,"file_type":2,"file_size":50,"time_updated":20,"num_children":1,"children":[{"publishedfileid":7}],"url":"https://example.invalid/a"
            """));
        using var client = new HttpClient(handler);
        var result = await WorkshopDependencies.ResolveAsync(1, client, Key, default);
        var collection = Assert.Single(result.Items);
        Assert.True(collection.Details!.IsCollection);
        Assert.False(collection.Available);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task UnknownChildRetainsOtherValidItems()
    {
        var handler = new Handler(request => request.Method == HttpMethod.Post ? Fixtures.Result9 :
            request.RequestUri!.Host == "steamcommunity.com" ? Fixtures.HtmlError : """
            {"response":{"publishedfiledetails":[
              {"result":1,"publishedfileid":"1","consumer_appid":550,"url":"https://example.invalid/a","file_size":50,"time_updated":20,"num_children":2,"children":[{"publishedfileid":"2"},{"publishedfileid":"3"}]},
              {"result":1,"publishedfileid":"2","consumer_appid":550,"url":"https://example.invalid/b","file_size":50,"time_updated":20,"num_children":0},
              {"result":9,"publishedfileid":"3"}]}}
            """);
        using var client = new HttpClient(handler);
        var result = await WorkshopDependencies.ResolveAsync(1, client, Key, default);
        Assert.True(result.Incomplete);
        Assert.Equal(new[] { true, true, false }, result.Items.Select(item => item.Available));
    }

    [Fact]
    public async Task CancelBeforeLookupMakesNoRequest()
    {
        var handler = Graph(_ => []);
        using var client = new HttpClient(handler);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            WorkshopDependencies.ResolveAsync(1, client, Key, new CancellationToken(true)));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task KeylessResult9_DiscoversRequiredItemsFromPageAndKeepsRootUnverified()
    {
        const ulong rootId = 2419345608;
        const ulong packId = 2618683747;
        const string rootPage = """
            <html><head><title>The Undead Zone</title></head><body>
            <div class="workshopItemTitle">The Undead Zone (Remastered)</div>
            <div class="requiredItemsContainer" id="RequiredItems">
              <a href="https://steamcommunity.com/workshop/filedetails/?id=2618683747">
                <div class="requiredItem">[Content Pack]</div></a>
            </div>
            <div class="creatorsBlock"></div></body></html>
            """;
        var handler = new Handler(request =>
        {
            if (request.RequestUri!.Host == "steamcommunity.com")
                return request.RequestUri.Query.Contains($"id={rootId}") ? rootPage : NoDependencies;
            string body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            if (body.Contains($"={rootId}")) return Fixtures.Result9;
            return JsonConvert.SerializeObject(new
            {
                response = new
                {
                    publishedfiledetails = new[]
                    {
                        new
                        {
                            publishedfileid = packId.ToString(), consumer_app_id = 550, result = 1, file_type = 0,
                            title = "[Content Pack]", file_url = "https://example.invalid/pack.vpk", file_size = 50, time_updated = 20, num_children = 0
                        }
                    }
                }
            });
        });
        using var client = new HttpClient(handler);
        var result = await WorkshopDependencies.ResolveAsync(rootId, client, null, default);
        Assert.True(result.Incomplete);
        Assert.Equal([rootId, packId], result.Items.Select(i => i.Id));
        var rootItem = result.Items[0];
        var packItem = result.Items[1];
        Assert.False(rootItem.Available);
        Assert.False(rootItem.Verified);
        Assert.Equal(WorkshopDependencyLookupStatus.Unverified, rootItem.LookupStatus);
        Assert.True(packItem.Available);
        Assert.True(packItem.Verified);
        Assert.Equal(WorkshopDependencyLookupStatus.Succeeded, packItem.LookupStatus);
    }

    [Fact]
    public async Task KeyedEmptyGetDetails_WithLegacyResult9_StillDiscoversRequiredItems()
    {
        const ulong rootId = 2419345608;
        const ulong packId = 2618683747;
        const string rootPage = """
            <html><body>
            <div class="workshopItemTitle">Campaign</div>
            <div class="requiredItemsContainer" id="RequiredItems">
              <a href="https://steamcommunity.com/sharedfiles/filedetails/?id=2618683747">
                <div class="requiredItem">Content Pack</div></a>
            </div>
            <div class="creatorsBlock"></div></body></html>
            """;
        var handler = new Handler(request =>
        {
            if (request.RequestUri!.Host == "steamcommunity.com")
                return request.RequestUri.Query.Contains($"id={rootId}") ? rootPage : NoDependencies;
            if (request.RequestUri.AbsoluteUri.Contains("IPublishedFileService/GetDetails"))
                return """{"response":{"publishedfiledetails":[]}}""";
            string body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            if (body.Contains($"={rootId}")) return Fixtures.Result9;
            return JsonConvert.SerializeObject(new
            {
                response = new
                {
                    publishedfiledetails = new[]
                    {
                        new
                        {
                            publishedfileid = packId.ToString(), consumer_app_id = 550, result = 1, file_type = 0,
                            title = "Content Pack", file_url = "https://example.invalid/pack.vpk", file_size = 50, time_updated = 20, num_children = 0
                        }
                    }
                }
            });
        });
        using var client = new HttpClient(handler);
        var result = await WorkshopDependencies.ResolveAsync(rootId, client, Key, default);
        Assert.True(result.Incomplete);
        Assert.Equal([rootId, packId], result.Items.Select(i => i.Id));
        Assert.Equal(WorkshopDependencyLookupStatus.Unverified, result.Items[0].LookupStatus);
        Assert.True(result.Items[1].Available);
    }

    [Fact]
    public async Task TrulyMissingItem_WithErrorCtn_IsUnavailableWithoutFakeDependencies()
    {
        var handler = new Handler(request =>
            request.RequestUri!.Host == "steamcommunity.com"
                ? """<html><div class="error_ctn">Not found</div></html>"""
                : Fixtures.Result9);
        using var client = new HttpClient(handler);
        var result = await WorkshopDependencies.ResolveAsync(9999999999, client, null, default);
        Assert.True(result.Incomplete);
        var item = Assert.Single(result.Items);
        Assert.False(item.Available);
        Assert.Equal(WorkshopDependencyLookupStatus.Unavailable, item.LookupStatus);
    }

    [Fact]
    public async Task FailedRoot_WithDescriptionAndCollectionLinksButNoRequiredItems_AddsNoFakeDependencies()
    {
        const string pageWithNoiseOnly = """
            <html><body>
            <div class="workshopItemTitle">Mod</div>
            <div class="workshopItemDescription">
              <a href="https://steamcommunity.com/sharedfiles/filedetails/?id=111">related mod</a>
              <a href="https://steamcommunity.com/workshop/filedetails/?id=222">related collection</a>
            </div>
            <div class="creatorsBlock"></div></body></html>
            """;
        var handler = new Handler(request =>
            request.RequestUri!.Host == "steamcommunity.com" ? pageWithNoiseOnly : Fixtures.Result9);
        using var client = new HttpClient(handler);
        var result = await WorkshopDependencies.ResolveAsync(333, client, null, default);
        Assert.True(result.Incomplete);
        var item = Assert.Single(result.Items);
        Assert.Equal(333UL, item.Id);
        Assert.False(item.Available);
        Assert.Equal(WorkshopDependencyLookupStatus.Unverified, item.LookupStatus);
    }

    [Fact]
    public async Task BothResult9_FetchEachPageOnce_AndExtractSanitizedTitles()
    {
        const ulong rootId = 2419345608;
        const ulong packId = 2618683747;
        const string rootPage = """
            <html><body>
            <div class="workshopItemTitle">The Undead Zone &amp; &#39;Remastered&#39;</div>
            <div class="requiredItemsContainer" id="RequiredItems">
              <a href="https://steamcommunity.com/workshop/filedetails/?id=2618683747">
                <div class="requiredItem">The Undead Zone [Content Pack]</div></a>
            </div>
            <div class="creatorsBlock"></div></body></html>
            """;
        const string packPage = """
            <html><body>
            <div class="workshopItemTitle">The Undead Zone (Remastered) [Content Pack]&#10;</div>
            <div class="creatorsBlock"></div></body></html>
            """;
        var handler = new Handler(request =>
        {
            if (request.RequestUri!.Host == "steamcommunity.com")
                return request.RequestUri.Query.Contains($"id={rootId}") ? rootPage : packPage;
            return Fixtures.Result9;
        });
        using var client = new HttpClient(handler);
        var result = await WorkshopDependencies.ResolveAsync(rootId, client, null, default);
        Assert.True(result.Incomplete);
        Assert.Equal([rootId, packId], result.Items.Select(i => i.Id));
        Assert.Equal(2, handler.Requests.Count(uri => uri.Host == "steamcommunity.com"));
        Assert.All(result.Items, item =>
        {
            Assert.False(item.Available);
            Assert.True(item.CanAdd);
            Assert.Equal(WorkshopDependencyLookupStatus.Unverified, item.LookupStatus);
        });
        Assert.Equal("The Undead Zone & 'Remastered'", result.Items[0].FallbackTitle);
        Assert.Equal("The Undead Zone (Remastered) [Content Pack]", result.Items[1].FallbackTitle);
    }

    [Fact]
    public async Task ChildPageFailure_FallsBackToParentRequiredItemTitle()
    {
        const ulong rootId = 2419345608;
        const ulong packId = 2618683747;
        const string rootPage = """
            <html><body>
            <div class="workshopItemTitle">Main Campaign</div>
            <div class="requiredItemsContainer" id="RequiredItems">
              <a href="https://steamcommunity.com/workshop/filedetails/?id=2618683747">
                <div class="requiredItem">Fallback Pack Title</div></a>
            </div>
            <div class="creatorsBlock"></div></body></html>
            """;
        var handler = new Handler(request =>
        {
            if (request.RequestUri!.Host == "steamcommunity.com")
                return request.RequestUri.Query.Contains($"id={rootId}") ? rootPage : Fixtures.HtmlError;
            return Fixtures.Result9;
        });
        using var client = new HttpClient(handler);
        var result = await WorkshopDependencies.ResolveAsync(rootId, client, null, default);
        Assert.Equal([rootId, packId], result.Items.Select(i => i.Id));
        Assert.Equal("Main Campaign", result.Items[0].FallbackTitle);
        Assert.Equal("Fallback Pack Title", result.Items[1].FallbackTitle);
    }

    [Fact]
    public void SanitizeTitle_StripsTagsDecodesEntitiesRemovesControlsAndCapsLength()
    {
        Assert.Equal("A & B 'C'", WorkshopDependencies.SanitizeTitle("  <span>A</span>\t&amp;\r\n B &#39;C&#39;\0  "));
        Assert.Null(WorkshopDependencies.SanitizeTitle("   \r\n\t  "));
        string longTitle = new string('X', 200);
        Assert.Equal(WorkshopDependencies.MaxFallbackTitleLength, WorkshopDependencies.SanitizeTitle(longTitle)!.Length);
    }
}
