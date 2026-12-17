using System.Net;
using Xunit;

namespace FireAxe.Tests;

public class ProxyGenerationTests
{
    private static readonly ProxyRoute Direct = new(ProxyMode.Direct, null);

    [Fact]
    public async Task ReadersKeepOldPoolUntilLastLeaseAndFailedSaveDoesNotPublish()
    {
        using var provider = new ProxyGenerationProvider(Direct, "Tests/1");
        var lease = provider.Acquire();
        var client = lease.Http;
        var leases = await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => Task.Run(lease.Retain)));
        Assert.Throws<IOException>(() => provider.PublishAfterSave(new(ProxyMode.System, null), "", "", () => throw new IOException()));
        using (var unchanged = provider.Acquire()) Assert.Equal(lease.GenerationId, unchanged.GenerationId);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var publish = Task.Run(() => provider.PublishAfterSave(new(ProxyMode.System, null), "", "", () =>
        {
            entered.Set();
            Assert.True(release.Wait(5000));
        }));
        Assert.True(entered.Wait(5000));
        using (var during = provider.Acquire()) Assert.Same(client, during.Http);
        release.Set();
        await publish;
        using var next = provider.Acquire();
        Assert.NotEqual(lease.GenerationId, next.GenerationId);
        Assert.NotSame(next.Http, client);
        using var retained = lease.Retain();
        lease.Dispose();
        Parallel.ForEach(leases, item => { item.Dispose(); item.Dispose(); });
        client.CancelPendingRequests();
        retained.Dispose();
        Assert.Throws<ObjectDisposedException>(client.CancelPendingRequests);
        Assert.Throws<ObjectDisposedException>(() => lease.Retain());
    }

    [Theory]
    [InlineData("http://localhost:8080", true)]
    [InlineData("http://[::1]:8080/", true)]
    [InlineData("http://127.0.0.1", true)]
    [InlineData("http://a:65536", false)]
    [InlineData("http://a:0", false)]
    [InlineData("http://a:", false)]
    [InlineData("http://a/b/..", false)]
    [InlineData("http://a?", false)]
    [InlineData("http://u:p@host", false)]
    [InlineData("http://a/#value", false)]
    [InlineData("socks5://a", false)]
    [InlineData("https://a", false)]
    public void OnlyHttpProxyEndpoints(string address, bool expected)
        => Assert.Equal(expected, ProxyRoute.TryParse(address, out _));
}
