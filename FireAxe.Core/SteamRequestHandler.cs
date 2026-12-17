namespace FireAxe;

// Automatic redirects can forward custom headers to another host.
public sealed class SteamRequestHandler(HttpMessageHandler regular, HttpMessageHandler keyedNoRedirect)
    : DelegatingHandler(regular)
{
    private readonly HttpMessageInvoker _keyed = new(keyedNoRedirect);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!request.Headers.Contains("x-webapi-key"))
            return base.SendAsync(request, cancellationToken);

        if (request.RequestUri is not { Scheme: "https", Host: "api.steampowered.com", IsDefaultPort: true, UserInfo.Length: 0 }
            || request.Headers.Host is not null)
            throw new InvalidOperationException("Invalid Steam API destination.");

        return _keyed.SendAsync(request, cancellationToken);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _keyed.Dispose();
        base.Dispose(disposing);
    }
}
