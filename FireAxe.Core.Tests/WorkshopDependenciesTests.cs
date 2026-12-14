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
                    url = "https://example.invalid/a.vpk", num_children = edges(id).Length,
                    children = edges(id).Select((child, i) => new { publishedfileid = child.ToString(), sortorder = i, file_type = 0 }).Reverse()
                }).ToArray()
            }
        });
    });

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
            "consumer_appid":550,"result":1,"file_type":0,"num_children":0,"url":"https://example.invalid/a"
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
                "consumer_appid":550,"result":1,"file_type":0,"num_children":2,"children":[{"publishedfileid":7}],"url":"https://example.invalid/a"
                """));
        using var client = new HttpClient(handler);
        var result = await WorkshopDependencies.ResolveAsync(1, client, Key, default);
        Assert.True(result.Incomplete);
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
            "consumer_appid":550,"result":1,"file_type":2,"num_children":1,"children":[{"publishedfileid":7}],"url":"https://example.invalid/a"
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
              {"result":1,"publishedfileid":"1","consumer_appid":550,"url":"https://example.invalid/a","num_children":2,"children":[{"publishedfileid":"2"},{"publishedfileid":"3"}]},
              {"result":1,"publishedfileid":"2","consumer_appid":550,"url":"https://example.invalid/b","num_children":0},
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
}
