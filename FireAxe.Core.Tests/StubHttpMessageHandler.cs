using System.Net;
using System.Text;

namespace FireAxe.Core.Tests;

/// <summary>Routes requests by URL fragment and counts hits per route.</summary>
internal sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private readonly List<(string Fragment, Func<HttpRequestMessage, HttpResponseMessage> Respond)> _routes = new();
    private readonly Dictionary<string, int> _hits = new();

    public StubHttpMessageHandler Map(string fragment, HttpStatusCode status, string body)
    {
        _routes.Add((fragment, _ => new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        }));
        return this;
    }

    public StubHttpMessageHandler MapThrow(string fragment)
    {
        _routes.Add((fragment, _ => throw new HttpRequestException("stub network error")));
        return this;
    }

    public int Hits(string fragment) => _hits.GetValueOrDefault(fragment);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string url = request.RequestUri?.ToString() ?? "";
        foreach (var (fragment, respond) in _routes)
        {
            if (url.Contains(fragment, StringComparison.Ordinal))
            {
                _hits[fragment] = Hits(fragment) + 1;
                return Task.FromResult(respond(request));
            }
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}

internal static class Fixtures
{
    public const string GetDetailsFragment = "IPublishedFileService/GetDetails";
    public const string LegacyFragment = "ISteamRemoteStorage/GetPublishedFileDetails";
    public const string PageFragment = "steamcommunity.com/sharedfiles/filedetails";

    public static string DetailsJson(string elementFields) =>
        "{\"response\":{\"publishedfiledetails\":[{" + elementFields + "}]}}";

    public const string LegacyOk = """
        {"response":{"publishedfiledetails":[{"result":1,"consumer_app_id":550,"file_url":"https://example.com/a.vpk","preview_url":"https://example.com/a.jpg","title":"Legacy Title","time_updated":12345,"file_size":77996}]}}
        """;

    // The exact pre.12 regression shape: consumer_appid (no second
    // underscore) and the download URL only in "url".
    public const string GetDetailsOk = """
        {"response":{"publishedfiledetails":[{"result":1,"consumer_appid":550,"url":"https://example.com/b.vpk","preview_url":"https://example.com/b.jpg","title":"GetDetails Title","time_updated":67890}]}}
        """;

    public const string Result9 = """
        {"response":{"publishedfiledetails":[{"result":9}]}}
        """;

    public const string HtmlError = "<html><head><title>Forbidden</title></head><body>Access denied</body></html>";
}
