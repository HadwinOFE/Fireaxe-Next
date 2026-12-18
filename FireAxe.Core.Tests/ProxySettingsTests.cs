using System.Net;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using Xunit;

namespace FireAxe.Core.Tests;

public class ProxySettingsTests
{
    private static ProtectedSecretStore Secret() => new("test", bytes => bytes, bytes => bytes);

    [Theory]
    [InlineData(ProxyMode.System, "")]
    [InlineData(ProxyMode.Direct, "")]
    [InlineData(ProxyMode.Custom, "http://localhost:7890")]
    [InlineData(ProxyMode.Custom, "http://user:secret@localhost:7890?token")]
    public void DraftTracksEditsAndInvalidatesTests(ProxyMode mode, string address)
    {
        var saved = ProxySettings.Extract(new JObject { ["WebProxyMode"] = mode.ToString(), ["WebProxyAddress"] = address }, Secret);
        var draft = new ProxyDraftState();
        var displayed = ProxyDraftState.DisplayAddress(saved);
        if (address.Contains('@')) Assert.Empty(displayed);
        void Reset() => draft.Update(saved, saved.Mode, displayed, saved.User, "", false);

        Reset();
        Assert.False(draft.HasChanges);
        Assert.False(draft.HasTestResults);
        draft.StartTests();
        Assert.True(draft.HasTestResults);
        draft.Update(saved, ProxyMode.Custom, "http://other", "", "", false);
        Assert.True(draft.HasChanges);
        Assert.False(draft.HasTestResults);
        draft.Update(saved, mode, displayed, "edited", "", false);
        Assert.Equal(mode == ProxyMode.Custom, draft.HasChanges);
        draft.Update(saved, mode, displayed, saved.User, "new", false);
        Assert.Equal(mode == ProxyMode.Custom, draft.HasChanges);
        draft.Update(saved, mode, displayed, saved.User, "", true);
        Assert.Equal(mode == ProxyMode.Custom, draft.HasChanges);
        Reset();
        Assert.False(draft.HasChanges);
        draft.StartTests();
        draft.CancelTests();
        Assert.False(draft.HasTestResults);
    }

    [Theory]
    [InlineData("", ProxyMode.System, false)]
    [InlineData("http://[::1]:3128", ProxyMode.Custom, false)]
    [InlineData("socks5://localhost:1080", ProxyMode.Custom, true)]
    [InlineData("http://a:0", ProxyMode.Custom, true)]
    public async Task MigrationKeepsOriginalAddressAndBlocksInvalidRoute(string address, ProxyMode mode, bool invalid)
    {
        var json = new JObject { ["WebProxyAddress"] = address };
        var saved = ProxySettings.Extract(json, Secret);
        Assert.Equal(mode, saved.Mode);
        Assert.Equal(invalid, saved.Invalid);
        saved.WriteTo(json);
        Assert.Equal(address, (string?)json["WebProxyAddress"]);
        if (!invalid) return;
        using var provider = saved.Open("Tests/1");
        using var lease = provider.Acquire();
        var ex = await Assert.ThrowsAsync<NetworkFailure>(() => lease.Http.GetAsync("https://example.invalid/"));
        Assert.Equal(NetworkError.Configuration, ex.Reason);
    }

    [Fact]
    public void FailedEncryptionAndEndpointChangesCannotOverwriteOrReuseCredentials()
    {
        bool broken = false;
        ProtectedSecretStore Make() => new("test", data => broken ? throw new CryptographicException() : data, data => data);
        var json = new JObject { ["WebProxyAddress"] = "http://a", ["WebProxyCredentialUserName"] = "user",
            ["WebProxyCredentialPassword"] = " old-password " };
        var saved = ProxySettings.Extract(json, Make);
        saved.WriteTo(json);
        var original = json.ToString();
        Assert.DoesNotContain("old-password", original);
        Assert.True(saved.SameServer("http://A:80/"));
        Assert.Throws<NetworkFailure>(() => saved.Edit(ProxyMode.Custom, "http://b", "user", "", false));
        Assert.Throws<NetworkFailure>(() => saved.Edit(ProxyMode.Custom, "http://a", "other", "", false));
        broken = true;
        var next = saved.Edit(ProxyMode.Custom, "http://a", "user", "replacement", false);
        Assert.Throws<CryptographicException>(() => next.WriteTo(json));
        saved.WriteTo(json);
        Assert.Equal(original, json.ToString());
        saved.Edit(ProxyMode.Custom, "http://b", "", "", true).WriteTo(json);
        Assert.Equal("", (string?)json["WebProxyCredentialPassword"]);
    }

    [Fact]
    public void ForeignCiphertextIsRetainedUntilExplicitClear()
    {
        var json = new JObject { ["WebProxyAddress"] = "http://a", ["WebProxyCredentialPassword"] = "dpapi:invalid" };
        var saved = ProxySettings.Extract(json, Secret);
        Assert.True(saved.DecryptionFailed);
        Assert.True(saved.Invalid);
        saved.WriteTo(json);
        Assert.Equal("dpapi:invalid", (string?)json["WebProxyCredentialPassword"]);
        Assert.Throws<NetworkFailure>(() => saved.Edit(ProxyMode.Custom, "http://a", "", "", false));
        var clear = saved.Edit(ProxyMode.Custom, "http://a", "", "", true);
        Assert.False(clear.Invalid);
        clear.WriteTo(json);
        Assert.Equal("", (string?)json["WebProxyCredentialPassword"]);
    }

    [Fact]
    public async Task LateSnapshotCannotUndoCommittedModeAndFailedWriteKeepsLiveGeneration()
    {
        var queue = new SettingsWriteQueue();
        var saved = ProxySettings.Extract(new(), Secret);
        using var provider = saved.Open("Tests/1");
        long stale = queue.Capture();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string disk = "before";
        var old = Task.Run(async () =>
        {
            await gate.Task;
            return queue.Write(stale, () => disk = "stale");
        });
        var next = saved.Edit(ProxyMode.Direct, "", "", "", false);
        Assert.True(queue.Write(queue.Capture(), () => next.Publish(provider, () => disk = "direct")));
        gate.SetResult();
        Assert.False(await old);
        using var live = provider.Acquire();
        Assert.Equal(ProxyMode.Direct, live.Route.Mode);
        Assert.Throws<IOException>(() => queue.Write(queue.Capture(), () =>
            saved.Publish(provider, () => throw new IOException("disk full"))));
        using var after = provider.Acquire();
        Assert.Equal(live.GenerationId, after.GenerationId);
        Assert.Equal("direct", disk);
    }

    [Fact]
    public async Task SteamKeyRequiresExactHttpsAuthorityAndNeverFollowsRedirects()
    {
        var calls = 0;
        using var client = new HttpClient(new SteamRequestHandler(new Stub(_ => throw new Exception("regular")),
            new Stub(_ =>
            {
                calls++;
                return new(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://example.invalid/") } };
            })));
        foreach (string url in new[] { "http://api.steampowered.com", "https://api.steampowered.com:444",
                     "https://api.steampowered.com.example.invalid", "https://user@api.steampowered.com" })
        {
            using var bad = new HttpRequestMessage(HttpMethod.Get, url);
            bad.Headers.Add("x-webapi-key", "fake");
            await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync(bad));
        }
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.steampowered.com:443/");
        request.Headers.Add("x-webapi-key", "fake");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(1, calls);
    }

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(respond(request));
    }
}
