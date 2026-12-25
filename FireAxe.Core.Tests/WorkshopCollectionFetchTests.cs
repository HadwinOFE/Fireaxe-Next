using System.Net;
using Xunit;
using Status = FireAxe.WorkshopCollectionFetchStatus;

namespace FireAxe.Core.Tests;

public class WorkshopCollectionFetchTests
{
    internal const string Empty = """{"response":{"result":1,"collectiondetails":[{"result":1}]}}""";
    internal const string Private = """{"response":{"result":1,"collectiondetails":[{"result":9}]}}""";

    [Theory]
    [InlineData(Empty, Status.Empty)]
    [InlineData("""{"response":{"result":1,"collectiondetails":[{"result":1,"children":[]}]}}""", Status.Empty)]
    [InlineData(Private, Status.NotFoundOrPrivate)]
    [InlineData("""{"response":{"result":9}}""", Status.NotFoundOrPrivate)]
    [InlineData("{}", Status.InvalidResponse)]
    [InlineData("bad", Status.InvalidResponse)]
    [InlineData("""{"response":{"result":1,"collectiondetails":[{"result":1,"children":[{"filetype":0,"publishedfileid":"42"}]}]}}""", Status.Succeeded)]
    public async Task ParsesSteamResponse(string body, Status expected)
    {
        using var http = new HttpClient(new StubHttpMessageHandler().Map("GetCollectionDetails", HttpStatusCode.OK, body));
        var result = await WorkshopCollectionUtils.GetWorkshopCollectionContentDetailedAsync(1, true, http, default);
        Assert.Equal(expected, result.Status);
        if (expected == Status.NotFoundOrPrivate) Assert.Equal(9, result.SteamResult);
        if (expected == Status.Succeeded) Assert.Equal(42UL, Assert.Single(result.ItemIds));
        else Assert.Empty(result.ItemIds);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyReturnsClassifiedFailure(bool offline)
    {
        var handler = new StubHttpMessageHandler();
        if (offline) handler.MapThrow("GetCollectionDetails");
        else handler.Map("GetCollectionDetails", HttpStatusCode.BadGateway, "private");
        using var client = new HttpClient(handler);
        var result = await WorkshopCollectionUtils.GetWorkshopCollectionContentDetailedAsync(1, false, client, default);
        Assert.Equal(Status.NetworkError, result.Status);
        Assert.Equal(offline ? NetworkError.Network : NetworkError.Service, result.FailureReason);
        Assert.Equal(offline ? null : HttpStatusCode.BadGateway, result.FailureStatus);
        Assert.DoesNotContain("private", result.ToString());
    }
}
