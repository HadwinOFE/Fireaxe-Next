using System.Net;

namespace FireAxe;

public enum ProxyMode { System, Direct, Custom }
public readonly record struct ProxyGenerationId(long Value);
public sealed record ProxyRoute(ProxyMode Mode, Uri? Endpoint)
{
    public static bool TryParse(string? address, out Uri? endpoint)
    {
        endpoint = null;
        if (address is null || !address.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || address.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) return false;
        string authority = address[7..];
        if (authority.EndsWith('/')) authority = authority[..^1];
        if (authority.IndexOfAny(['/', '\\', '?', '#', '@', '%']) >= 0 || authority.EndsWith(':')
            || !Uri.TryCreate(address, UriKind.Absolute, out var uri)
            || uri.Port is < 1 or > 65535
            || uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6))
            return false;
        endpoint = uri;
        return true;
    }
}

public readonly record struct PreviewFlightKey(ProxyGenerationId GenerationId, string AbsoluteUrl);

public interface IProxyGenerationProvider
{
    IProxyLease Acquire();
}

/// <summary>Borrow Http until the response body is closed. Do not dispose or mutate Http.</summary>
public interface IProxyLease : IDisposable
{
    ProxyGenerationId GenerationId { get; }
    ProxyRoute Route { get; }
    HttpClient Http { get; }
    IProxyLease Retain();
}

internal interface ISteamKitHttpClientFactoryLease
{
    HttpClient CreateSteamKitHttpClient();
}

internal interface INoRedirectLease
{
    HttpMessageInvoker NoRedirect { get; }
}

public sealed class ProxyGenerationProvider : IProxyGenerationProvider, IDisposable
{
    private readonly object _gate = new();
    private readonly object _writer = new();
    private readonly string _userAgent;
    private Generation? _current;
    private static long s_nextId;

    public ProxyGenerationProvider(ProxyRoute route, string userAgent, string user = "", string password = "")
    {
        _userAgent = userAgent;
        _current = new Generation(route, userAgent, user, password);
    }

    public IProxyLease Acquire()
    {
        lock (_gate)
            return new Lease(_current ?? throw new ObjectDisposedException(nameof(ProxyGenerationProvider)));
    }

    // The old generation stays available throughout disk IO. Only the pointer swap blocks readers.
    public void PublishAfterSave(ProxyRoute route, string user, string password, Action save)
    {
        lock (_writer)
        {
            ObjectDisposedException.ThrowIf(_current is null, this);
            var next = new Generation(route, _userAgent, user, password);
            try { save(); }
            catch { next.Release(); throw; }
            Generation old;
            lock (_gate)
            {
                old = _current;
                _current = next;
            }
            old.Release();
        }
    }

    public void Dispose()
    {
        lock (_writer)
        {
            Generation? old;
            lock (_gate)
            {
                old = _current;
                _current = null;
            }
            old?.Release();
        }
    }

    internal static HttpMessageInvoker Files(IProxyLease lease) => ((Lease)lease).Active.Files;
    internal static HttpMessageInvoker NoRedirect(IProxyLease lease) => ((INoRedirectLease)lease).NoRedirect;

    private sealed class Lease(Generation generation) : IProxyLease, INoRedirectLease, ISteamKitHttpClientFactoryLease
    {
        private readonly object _gate = new();
        private Generation? _owner = generation.AddRef();
        public Generation Active => Volatile.Read(ref _owner) ?? throw new ObjectDisposedException(nameof(IProxyLease));
        public ProxyGenerationId GenerationId => Active.Id;
        public ProxyRoute Route => Active.Route;
        public HttpClient Http => Active.Http;
        public HttpClient CreateSteamKitHttpClient() => Active.CreateSteamKitHttpClient();
        public HttpMessageInvoker NoRedirect => Active.NoRedirect;

        public IProxyLease Retain()
        {
            lock (_gate) return new Lease(Active);
        }

        public void Dispose()
        {
            Generation? old;
            lock (_gate)
            {
                old = _owner;
                _owner = null;
            }
            old?.Release();
        }
    }

    private sealed class Generation
    {
        private int _references = 1;
        internal ProxyGenerationId Id { get; } = new(Interlocked.Increment(ref s_nextId));
        internal ProxyRoute Route { get; }
        internal HttpClient Http { get; }
        internal HttpMessageInvoker Files { get; }
        internal HttpMessageInvoker NoRedirect { get; }

        internal Func<HttpClient> CreateSteamKitHttpClient { get; }

        internal Generation(ProxyRoute route, string userAgent, string user, string password)
        {
            Route = route;
            // A null custom endpoint is the fail-closed state for invalid or undecryptable settings.
            HttpMessageHandler Create(bool redirect, bool file = false, bool steamKit = false)
            {
                if (route.Mode == ProxyMode.Custom && route.Endpoint is null) return new InvalidProxyHandler();
                IWebProxy? proxy = null;
                if (route.Mode == ProxyMode.Custom)
                {
                    if (!ProxyRoute.TryParse(route.Endpoint!.OriginalString, out _))
                        throw new ArgumentException("Invalid HTTP proxy.");
                    proxy = new WebProxy(route.Endpoint, false)
                    {
                        Credentials = user.Length == 0 && password.Length == 0 ? null : new NetworkCredential(user, password)
                    };
                }
                else if (route.Mode is not (ProxyMode.System or ProxyMode.Direct) || route.Endpoint != null)
                    throw new ArgumentException("Invalid proxy mode.");

                var sockets = new SocketsHttpHandler
                {
                    UseProxy = route.Mode != ProxyMode.Direct,
                    Proxy = proxy,
                    AllowAutoRedirect = redirect,
                    UseCookies = false,
                    ConnectTimeout = steamKit ? TimeSpan.FromSeconds(8) : Timeout.InfiniteTimeSpan,
                    AutomaticDecompression = steamKit ? DecompressionMethods.GZip | DecompressionMethods.Deflate
                        : file ? DecompressionMethods.None : DecompressionMethods.All,
                    MaxConnectionsPerServer = 16,
                    PooledConnectionLifetime = TimeSpan.FromMinutes(10),
                    MaxResponseDrainSize = file ? 0 : 1024 * 1024
                };
                return proxy == null ? sockets : new CustomProxyHandler(sockets);
            }

            CreateSteamKitHttpClient = () =>
            {
                var owned = new HttpClient(Create(true, steamKit: true)) { Timeout = TimeSpan.FromSeconds(20) };
                owned.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
                return owned;
            };
            Http = new HttpClient(new SteamRequestHandler(Create(true), Create(false)))
            {
                Timeout = TimeSpan.FromSeconds(30)
            };
            Http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
            Files = new HttpMessageInvoker(Create(false, file: true));
            NoRedirect = new HttpMessageInvoker(Create(false));
        }

        public Generation AddRef()
        {
            Interlocked.Increment(ref _references);
            return this;
        }

        public void Release()
        {
            if (Interlocked.Decrement(ref _references) != 0) return;
            Http.Dispose();
            Files.Dispose();
            NoRedirect.Dispose();
        }
    }

    private sealed class CustomProxyHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            try { return await base.SendAsync(request, ct).ConfigureAwait(false); }
            catch (HttpRequestException ex) when (ex.HttpRequestError is HttpRequestError.ConnectionError
                or HttpRequestError.NameResolutionError && ex.StatusCode == null)
            {
                // This route has no bypass list: the first hop is always the custom proxy.
                throw new NetworkFailure(NetworkError.ProxyConnection);
            }
        }
    }

    private sealed class InvalidProxyHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => throw new NetworkFailure(NetworkError.Configuration);
    }
}
