namespace FireAxe;

// Automatic redirects can forward custom headers to another host.
public sealed class SteamRequestHandler(HttpMessageHandler regular, HttpMessageHandler direct)
    : DelegatingHandler(regular)
{
    private readonly HttpMessageInvoker _direct = new(direct);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!request.Headers.Contains("x-webapi-key"))
            return base.SendAsync(request, cancellationToken);

        if (request.RequestUri is not { Scheme: "https", Host: "api.steampowered.com", IsDefaultPort: true })
            throw new InvalidOperationException("Invalid Steam API destination.");

        return _direct.SendAsync(request, cancellationToken);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _direct.Dispose();
        base.Dispose(disposing);
    }
}
