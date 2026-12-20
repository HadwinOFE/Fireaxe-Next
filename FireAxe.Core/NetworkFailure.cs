using System.Net;
using System.Security.Authentication;

namespace FireAxe;

public enum NetworkError
{
    Configuration, ProxyAuthentication, ProxyConnection, Tls, Timeout, Service, Network, InvalidContent, Resume, RateLimited
}

public enum WorkshopFailureStage
{
    DetailsApi,
    WorkshopPage,
    PreviewCdn,
    VpkCdn
}

// Deliberately not an IOException or HttpRequestException. Downloader retries these,
// including their inner exceptions, even during its initial Range capability probe.
public sealed class NetworkFailure(NetworkError reason, HttpStatusCode? status = null) : Exception(reason.ToString())
{
    public NetworkError Reason { get; } = reason;
    public HttpStatusCode? Status { get; } = status;

    public static NetworkFailure Classify(Exception ex) => ex switch
    {
        NetworkFailure known => known,
        HttpRequestException { StatusCode: HttpStatusCode.ProxyAuthenticationRequired } => new(NetworkError.ProxyAuthentication),
        HttpRequestException { HttpRequestError: HttpRequestError.ProxyTunnelError } => new(NetworkError.ProxyConnection),
        HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } or AuthenticationException => new(NetworkError.Tls),
        HttpRequestException { StatusCode: { } code } => new(NetworkError.Service, code),
        OperationCanceledException or TimeoutException => new(NetworkError.Timeout),
        _ => new(NetworkError.Network)
    };
}
