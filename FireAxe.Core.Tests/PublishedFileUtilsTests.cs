using System.Net;
using Xunit;

namespace FireAxe.Core.Tests;

public class PublishedFileUtilsTests
{
    // ---- ParseDetailsResponse: the two Steam dialects ----

    [Fact]
    public void DescriptionAcceptsFileDescriptionWithoutOverridingDescription()
    {
        const string fields = "\"result\":1,\"file_description\":\"alternate\"";
        Assert.Equal("alternate", PublishedFileUtils.ParseDetailsResponse(Fixtures.DetailsJson(fields)).Content?.Description);
        Assert.Equal("primary", PublishedFileUtils.ParseDetailsResponse(
            Fixtures.DetailsJson(fields + ",\"description\":\"primary\"")).Content?.Description);
    }

    [Fact]
    public void Parse_LegacyDialect_Succeeds()
    {
        var (content, invalid) = PublishedFileUtils.ParseDetailsResponse(Fixtures.LegacyOk);
        Assert.False(invalid);
        Assert.NotNull(content);
        Assert.Equal("https://example.com/a.vpk", content.FileUrl);
        Assert.Equal("Legacy Title", content.Title);
        Assert.Equal(12345UL, content.TimeUpdated);
    }

    [Fact]
    public void Parse_GetDetailsDialect_Succeeds()
    {
        // pre.12 regression shape: consumer_appid + url-only download link.
        var (content, invalid) = PublishedFileUtils.ParseDetailsResponse(Fixtures.GetDetailsOk);
        Assert.False(invalid);
        Assert.NotNull(content);
        Assert.Equal("https://example.com/b.vpk", content.FileUrl);
        Assert.Equal("GetDetails Title", content.Title);
    }

    [Fact]
    public void Parse_GetDetailsDialect_OtherAppId_Invalid()
    {
        string json = Fixtures.DetailsJson("\"result\":1,\"consumer_appid\":730,\"url\":\"https://example.com/x.vpk\"");
        var (content, invalid) = PublishedFileUtils.ParseDetailsResponse(json);
        Assert.Null(content);
        Assert.True(invalid);
    }

    [Fact]
    public void Parse_Legacy_Result9_Invalid()
    {
        var (content, invalid) = PublishedFileUtils.ParseDetailsResponse(Fixtures.Result9);
        Assert.Null(content);
        Assert.True(invalid);
    }

    [Fact]
    public void Parse_MissingConsumerAppId_StillSucceeds()
    {
        string json = Fixtures.DetailsJson("\"result\":1,\"file_url\":\"https://example.com/c.vpk\",\"title\":\"No App\"");
        var (content, invalid) = PublishedFileUtils.ParseDetailsResponse(json);
        Assert.False(invalid);
        Assert.NotNull(content);
        Assert.Equal("https://example.com/c.vpk", content.FileUrl);
    }

    [Fact]
    public void Parse_EmptyFileUrl_FallsBackToUrl()
    {
        string json = Fixtures.DetailsJson("\"result\":1,\"consumer_appid\":550,\"file_url\":\"\",\"url\":\"https://example.com/d.vpk\"");
        var (content, _) = PublishedFileUtils.ParseDetailsResponse(json);
        Assert.NotNull(content);
        Assert.Equal("https://example.com/d.vpk", content.FileUrl);
    }

    [Fact]
    public void Parse_FileUrlPresent_NotOverwrittenByUrl()
    {
        string json = Fixtures.DetailsJson("\"result\":1,\"consumer_appid\":550,\"file_url\":\"https://example.com/e.vpk\",\"url\":\"https://example.com/other\"");
        var (content, _) = PublishedFileUtils.ParseDetailsResponse(json);
        Assert.NotNull(content);
        Assert.Equal("https://example.com/e.vpk", content.FileUrl);
    }

    // ---- Collections (upstream issue #4) ----

    [Fact]
    public void Parse_CollectionFileType_NoFileUrl()
    {
        string json = Fixtures.DetailsJson("\"result\":1,\"consumer_appid\":550,\"file_type\":2,\"file_url\":\"https://images.example.com/preview.png\",\"url\":\"https://images.example.com/preview.png\",\"title\":\"A Collection\"");
        var (content, invalid) = PublishedFileUtils.ParseDetailsResponse(json);
        Assert.False(invalid);
        Assert.NotNull(content);
        Assert.True(content.IsCollection);
        Assert.Equal("", content.FileUrl);
    }

    [Fact]
    public void Parse_LegacyCollectionFilename_NoFileUrl()
    {
        // Legacy endpoint: no file_type. Real shape (collection
        // 549542901): filename is the preview image and file_url is
        // that image on images.steamusercontent.com.
        string json = Fixtures.DetailsJson("\"result\":1,\"consumer_app_id\":550,\"filename\":\"1446884172_preview_abc.png\",\"file_url\":\"https://images.steamusercontent.com/ugc/123/ABC/\",\"preview_url\":\"https://images.steamusercontent.com/ugc/123/ABC/\",\"title\":\"A Collection\"");
        var (content, _) = PublishedFileUtils.ParseDetailsResponse(json);
        Assert.NotNull(content);
        Assert.True(content.IsCollection);
        Assert.Equal("", content.FileUrl);
    }

    [Fact]
    public void Parse_CollectionObservedShape_NoFileUrl()
    {
        // Observed failure (2026-12-09): a collection whose details
        // carried no usable file_type/filename signal, but whose
        // file_url was the preview image itself.
        string json = Fixtures.DetailsJson("\"result\":1,\"consumer_appid\":550,\"filename\":\"\",\"file_url\":\"https://images.steamusercontent.com/ugc/123/ABC/\",\"preview_url\":\"https://images.steamusercontent.com/ugc/123/ABC/\",\"title\":\"furry\",\"num_children\":42");
        var (content, _) = PublishedFileUtils.ParseDetailsResponse(json);
        Assert.NotNull(content);
        Assert.True(content.IsCollection);
        Assert.Equal("", content.FileUrl);
    }

    [Fact]
    public void Parse_RegularItem_NotCollection()
    {
        string json = Fixtures.DetailsJson("\"result\":1,\"consumer_app_id\":550,\"filename\":\"myl4d2addons/root.vpk\",\"file_url\":\"https://example.com/f.vpk\"");
        var (content, _) = PublishedFileUtils.ParseDetailsResponse(json);
        Assert.NotNull(content);
        Assert.False(content.IsCollection);
        Assert.Equal("https://example.com/f.vpk", content.FileUrl);
    }

    [Fact]
    public void Parse_RegularItemWithDependencies_NotCollection()
    {
        // Observed false positive (2026-12-09): GetDetails returns an
        // empty filename for regular items, and num_children counts
        // required-item dependencies, so a regular mod with
        // dependencies was flagged as a collection. Its file_url is
        // the VPK on the CDN host, distinct from the preview image.
        string json = Fixtures.DetailsJson("\"result\":1,\"consumer_appid\":550,\"file_type\":0,\"filename\":\"\",\"num_children\":3,\"file_url\":\"https://cdn.steamusercontent.com/ugc/456/DEF/\",\"preview_url\":\"https://images.steamusercontent.com/ugc/789/GHI/\",\"title\":\"A Mod\"");
        var (content, _) = PublishedFileUtils.ParseDetailsResponse(json);
        Assert.NotNull(content);
        Assert.False(content.IsCollection);
        Assert.Equal("https://cdn.steamusercontent.com/ugc/456/DEF/", content.FileUrl);
    }

    // ---- GetPublishedFileDetailsAsync end-to-end (stub HTTP) ----

    [Fact]
    public async Task GetDetails_BadKeyHtml_FallsBackAndRejectsKey()
    {
        // Unique valid-format key: rejected-key state is process-wide static.
        const string key = "0123456789abcdef0123456789abcdef";
        var handler = new StubHttpMessageHandler()
            .Map(Fixtures.GetDetailsFragment, HttpStatusCode.Forbidden, Fixtures.HtmlError)
            .Map(Fixtures.LegacyFragment, HttpStatusCode.OK, Fixtures.LegacyOk);
        using var client = new HttpClient(handler);

        var first = await PublishedFileUtils.GetPublishedFileDetailsAsync(111, client, key, CancellationToken.None);
        Assert.True(first.IsSucceeded);
        Assert.Equal(1, handler.Hits(Fixtures.GetDetailsFragment));

        var second = await PublishedFileUtils.GetPublishedFileDetailsAsync(111, client, key, CancellationToken.None);
        Assert.True(second.IsSucceeded);
        // Circuit breaker: the rejected key route is not retried.
        Assert.Equal(1, handler.Hits(Fixtures.GetDetailsFragment));
        Assert.Equal(2, handler.Hits(Fixtures.LegacyFragment));
    }

    [Fact]
    public async Task GetDetails_HtmlWith200_NoException()
    {
        const string key = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var handler = new StubHttpMessageHandler()
            .Map(Fixtures.GetDetailsFragment, HttpStatusCode.OK, Fixtures.HtmlError)
            .Map(Fixtures.LegacyFragment, HttpStatusCode.OK, Fixtures.LegacyOk);
        using var client = new HttpClient(handler);

        var result = await PublishedFileUtils.GetPublishedFileDetailsAsync(222, client, key, CancellationToken.None);
        Assert.True(result.IsSucceeded);
    }

    [Fact]
    public async Task Legacy_HtmlResponse_Fails()
    {
        var handler = new StubHttpMessageHandler()
            .Map(Fixtures.LegacyFragment, HttpStatusCode.OK, Fixtures.HtmlError);
        using var client = new HttpClient(handler);

        var result = await PublishedFileUtils.GetPublishedFileDetailsAsync(333, client, null, CancellationToken.None);
        Assert.Equal(GetPublishedFileDetailsResultStatus.Failed, result.Status);
    }

    [Fact]
    public async Task Legacy_Result9_PageExists_DowngradesToFailed()
    {
        var handler = new StubHttpMessageHandler()
            .Map(Fixtures.LegacyFragment, HttpStatusCode.OK, Fixtures.Result9)
            .Map(Fixtures.PageFragment, HttpStatusCode.OK,
                "<html><a href=\"https://steamcommunity.com/sharedfiles/filedetails/?id=444\">item</a></html>");
        using var client = new HttpClient(handler);

        var result = await PublishedFileUtils.GetPublishedFileDetailsAsync(444, client, null, CancellationToken.None);
        Assert.Equal(GetPublishedFileDetailsResultStatus.Failed, result.Status);
    }

    [Fact]
    public async Task Legacy_Result9_Page404_StaysInvalid()
    {
        var handler = new StubHttpMessageHandler()
            .Map(Fixtures.LegacyFragment, HttpStatusCode.OK, Fixtures.Result9)
            .Map(Fixtures.PageFragment, HttpStatusCode.NotFound, "not found");
        using var client = new HttpClient(handler);

        var result = await PublishedFileUtils.GetPublishedFileDetailsAsync(555, client, null, CancellationToken.None);
        Assert.Equal(GetPublishedFileDetailsResultStatus.InvalidPublishedFileId, result.Status);
    }

    [Fact]
    public async Task PageProbe_FindsSignalsBeyond64KbAndClassifiesStrictly()
    {
        string padded = new string(' ', 90 * 1024) + "<html><a href=\"https://steamcommunity.com/sharedfiles/filedetails/?id=701\">item</a></html>";
        using (var client = new HttpClient(new StubHttpMessageHandler().Map(Fixtures.PageFragment, HttpStatusCode.OK, padded)))
        {
            var (exists, failure) = await PublishedFileUtils.CheckWorkshopPageExistsAsync(701, client, CancellationToken.None);
            Assert.True(exists);
            Assert.Null(failure);
        }

        foreach (string page in new[]
        {
            "<html><div class=\"workshopItemTitle\">Campaign</div></html>",
            "<html><div class=\"requiredItemsContainer\" id=\"RequiredItems\"></div></html>",
            "<html><a href=\"https://steamcommunity.com/workshop/filedetails/?id=702\">item</a></html>"
        })
        {
            using var client = new HttpClient(new StubHttpMessageHandler().Map(Fixtures.PageFragment, HttpStatusCode.OK, page));
            var (exists, failure) = await PublishedFileUtils.CheckWorkshopPageExistsAsync(702, client, CancellationToken.None);
            Assert.True(exists);
            Assert.Null(failure);
        }

        using (var client = new HttpClient(new StubHttpMessageHandler().Map(Fixtures.PageFragment, HttpStatusCode.OK,
            "<html><div class=\"error_ctn\">That item does not exist</div></html>")))
        {
            var (exists, failure) = await PublishedFileUtils.CheckWorkshopPageExistsAsync(703, client, CancellationToken.None);
            Assert.False(exists);
            Assert.Null(failure);
        }

        // Prefix ID collision (7010 must not confirm 701).
        using (var client = new HttpClient(new StubHttpMessageHandler().Map(Fixtures.PageFragment, HttpStatusCode.OK,
            "<html><a href=\"https://steamcommunity.com/sharedfiles/filedetails/?id=7010\">other</a></html>")))
        {
            var (exists, _) = await PublishedFileUtils.CheckWorkshopPageExistsAsync(701, client, CancellationToken.None);
            Assert.Null(exists);
        }
    }

    [Fact]
    public async Task KeyRoute_Success_SkipsLegacy()
    {
        const string key = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        var handler = new StubHttpMessageHandler()
            .Map(Fixtures.GetDetailsFragment, HttpStatusCode.OK, Fixtures.GetDetailsOk)
            .Map(Fixtures.LegacyFragment, HttpStatusCode.OK, Fixtures.LegacyOk);
        using var client = new HttpClient(handler);

        var result = await PublishedFileUtils.GetPublishedFileDetailsAsync(666, client, key, CancellationToken.None);
        Assert.True(result.IsSucceeded);
        Assert.Equal(0, handler.Hits(Fixtures.LegacyFragment));
    }

    // ---- Key format + key test classification ----

    [Theory]
    [InlineData("0123456789abcdef0123456789ABCDEF", true)]
    [InlineData("0123456789abcdef0123456789abcde", false)]   // 31
    [InlineData("0123456789abcdef0123456789abcdef0", false)] // 33
    [InlineData("0123456789abcdef0123456789abcdeg", false)]  // non-hex
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValidSteamApiKeyFormat_Cases(string? key, bool expected)
    {
        Assert.Equal(expected, PublishedFileUtils.IsValidSteamApiKeyFormat(key));
    }

    [Fact]
    public async Task TestKey_InvalidFormat_NoHttp()
    {
        var handler = new StubHttpMessageHandler()
            .Map(Fixtures.GetDetailsFragment, HttpStatusCode.OK, Fixtures.GetDetailsOk);
        using var client = new HttpClient(handler);

        var result = await PublishedFileUtils.TestSteamApiKeyAsync("not-a-key", client, CancellationToken.None);
        Assert.Equal(SteamApiKeyTestResult.InvalidFormat, result);
        Assert.Equal(0, handler.Hits(Fixtures.GetDetailsFragment));
    }

    [Fact]
    public async Task TestKey_Rejected()
    {
        var handler = new StubHttpMessageHandler()
            .Map(Fixtures.GetDetailsFragment, HttpStatusCode.Forbidden, Fixtures.HtmlError);
        using var client = new HttpClient(handler);

        var result = await PublishedFileUtils.TestSteamApiKeyAsync(
            "cccccccccccccccccccccccccccccccc", client, CancellationToken.None);
        Assert.Equal(SteamApiKeyTestResult.Rejected, result);
    }

    [Fact]
    public async Task TestKey_Valid()
    {
        var handler = new StubHttpMessageHandler()
            .Map(Fixtures.GetDetailsFragment, HttpStatusCode.OK, Fixtures.GetDetailsOk);
        using var client = new HttpClient(handler);

        var result = await PublishedFileUtils.TestSteamApiKeyAsync(
            "dddddddddddddddddddddddddddddddd", client, CancellationToken.None);
        Assert.Equal(SteamApiKeyTestResult.Valid, result);
    }

    [Fact]
    public async Task TestKey_GarbageBody_Inconclusive()
    {
        var handler = new StubHttpMessageHandler()
            .Map(Fixtures.GetDetailsFragment, HttpStatusCode.OK, Fixtures.HtmlError);
        using var client = new HttpClient(handler);

        var result = await PublishedFileUtils.TestSteamApiKeyAsync(
            "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee", client, CancellationToken.None);
        Assert.Equal(SteamApiKeyTestResult.Inconclusive, result);
    }

    [Fact]
    public async Task TestKey_NetworkError()
    {
        var handler = new StubHttpMessageHandler().MapThrow(Fixtures.GetDetailsFragment);
        using var client = new HttpClient(handler);

        var result = await PublishedFileUtils.TestSteamApiKeyAsync(
            "ffffffffffffffffffffffffffffffff", client, CancellationToken.None);
        Assert.Equal(SteamApiKeyTestResult.NetworkError, result);
    }

    // ---- Published-file ID parsing ----

    [Theory]
    [InlineData("https://steamcommunity.com/sharedfiles/filedetails/?id=123456", true, 123456UL)]
    [InlineData("https://steamcommunity.com/workshop/filedetails/?id=789", true, 789UL)]
    [InlineData("123456", true, 123456UL)]
    [InlineData("not a link", false, 0UL)]
    public void TryParsePublishedFileId_Cases(string input, bool expected, ulong expectedId)
    {
        bool ok = PublishedFileUtils.TryParsePublishedFileId(input, out ulong id);
        Assert.Equal(expected, ok);
        Assert.Equal(expectedId, id);
    }
}
