using System.Net;
using Xunit;

namespace FireAxe.Core.Tests;

public class ConnectionDiagnosticsTests
{
    private sealed class Responses : HttpMessageHandler
    {
        public bool Limited;
        public bool Stall;
        public bool HasKey;
        public bool Invalid;
        public readonly List<string> Requests = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Limited) return new(HttpStatusCode.Forbidden) { Headers = { { "X-RateLimit-Remaining", "0" } } };
            HasKey |= request.Headers.Contains("x-webapi-key");
            Requests.Add(request.RequestUri!.AbsolutePath);
            if (Stall) await Task.Delay(Timeout.Infinite, ct);
            string json = request.Method == HttpMethod.Post
                ? """{"response":{"publishedfiledetails":[{"publishedfileid":"2121557118","result":1,"consumer_app_id":550,"file_url":"https://cdn.steamusercontent.com/test"}]}}"""
                : """{"tag_name":"v1.0.0"}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Invalid ? "invalid" : json) };
        }
    }

    private sealed class IsolatedLease(Responses responses) : IProxyLease
    {
        public ProxyGenerationId GenerationId => new(1);
        public ProxyRoute Route => new(ProxyMode.Direct, null);
        public HttpClient Http { get; } = new(responses);
        public IProxyLease Retain() => throw new NotSupportedException();
        public void Dispose() => Http.Dispose();
    }

    private sealed class Sample : IVpkTransport
    {
        public int Bytes;
        public Task<int> ReadSampleAsync(IProxyLease lease, Uri url, int maxBytes, CancellationToken ct)
        {
            Assert.Equal("cdn.steamusercontent.com", url.Host);
            return Task.FromResult(Bytes += maxBytes);
        }
        public Task<long?> ProbeLengthAsync(IProxyLease lease, Uri url, CancellationToken ct)
            => throw new NotSupportedException();
        public Task TransferAsync(IProxyLease lease, Uri url, string path, long? length, IProgress<TransferProgress> progress,
            ITransferControl control, CancellationToken ct) => throw new NotSupportedException();
        public void Dispose() { }
    }

    [Fact]
    public async Task GitHubLimitIsDistinctFromServiceFailure()
    {
        using var lease = new IsolatedLease(new Responses { Limited = true });
        using var sample = new Sample();
        var result = await ConnectionDiagnostics.TestAsync(ConnectionTarget.GitHub, lease, "https://github.invalid",
            false, sample, TimeSpan.FromSeconds(2), default);
        Assert.Equal(NetworkError.RateLimited, result.Error);
    }

    [Fact]
    public async Task ThreeRowsUseAnonymousApiBoundedSampleAndRealUpdateEndpoint()
    {
        var responses = new Responses();
        using var lease = new IsolatedLease(responses);
        using var sample = new Sample();
        foreach (var target in Enum.GetValues<ConnectionTarget>())
        {
            var result = await ConnectionDiagnostics.TestAsync(target, lease, "https://github.invalid", false, sample,
                TimeSpan.FromSeconds(2), default);
            Assert.Null(result.Error);
            Assert.False(result.Cancelled);
            Assert.True(result.Milliseconds >= 0);
        }
        Assert.Equal(65536, sample.Bytes);
        Assert.False(responses.HasKey);
        Assert.Equal(2, responses.Requests.Count(p => p.Contains("GetPublishedFileDetails")));
        Assert.Contains("/releases/latest", responses.Requests);
    }

    [Theory]
    [InlineData(ConnectionTarget.Steam)]
    [InlineData(ConnectionTarget.Workshop)]
    [InlineData(ConnectionTarget.GitHub)]
    public async Task EachRowDistinguishesTimeoutCancelAndBadContent(ConnectionTarget target)
    {
        var responses = new Responses { Stall = true };
        using var lease = new IsolatedLease(responses);
        using var sample = new Sample();
        Task<ConnectionResult> Run(CancellationToken ct) => ConnectionDiagnostics.TestAsync(target, lease,
            "https://github.invalid", false, sample, TimeSpan.FromMilliseconds(50), ct);
        Assert.Equal(NetworkError.Timeout, (await Run(default)).Error);
        Assert.True((await Run(new CancellationToken(true))).Cancelled);
        responses.Stall = false;
        responses.Invalid = true;
        Assert.Equal(NetworkError.InvalidContent, (await Run(default)).Error);
        Assert.Equal(0, sample.Bytes);
    }
}
