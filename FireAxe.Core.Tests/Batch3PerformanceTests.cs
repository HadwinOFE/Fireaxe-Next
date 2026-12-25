extern alias Gui;

using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Newtonsoft.Json.Linq;
using SteamDatabase.ValvePak;
using Xunit;

namespace FireAxe.Core.Tests;

[CollectionDefinition("Workshop source state", DisableParallelization = true)]
public sealed class WorkshopSourceStateCollection { }

[Collection("Workshop source state")]
public sealed class Batch3PerformanceTests
{
    private sealed class DynamicHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => responder(request, cancellationToken);
    }

    private sealed class TruncatedFailAfterStream(byte[] prefix, int failAfterBytes, long declaredLength) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => declaredLength;
        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_position >= failAfterBytes)
            {
                throw new InvalidOperationException("Stream read exceeded expected streaming cap.");
            }
            if (_position < prefix.Length)
            {
                int copy = Math.Min(count, prefix.Length - _position);
                Array.Copy(prefix, _position, buffer, offset, copy);
                _position += copy;
                return copy;
            }
            int remainingBeforeFail = Math.Min(count, failAfterBytes - _position);
            int filler = Math.Min(remainingBeforeFail, 8192);
            Array.Fill(buffer, (byte)' ', offset, filler);
            _position += filler;
            return filler;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => Task.FromResult(Read(buffer, offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_position >= failAfterBytes)
            {
                throw new InvalidOperationException("Stream read exceeded expected streaming cap.");
            }
            if (_position < prefix.Length)
            {
                int copy = Math.Min(buffer.Length, prefix.Length - _position);
                prefix.AsSpan(_position, copy).CopyTo(buffer.Span);
                _position += copy;
                return ValueTask.FromResult(copy);
            }
            int remainingBeforeFail = Math.Min(buffer.Length, failAfterBytes - _position);
            int filler = Math.Min(remainingBeforeFail, 8192);
            buffer.Span[..filler].Fill((byte)' ');
            _position += filler;
            return ValueTask.FromResult(filler);
        }
    }

    private static void WriteVpk(string path, params (string EntryPath, byte[] Data)[] entries)
    {
        using var pak = new Package();
        foreach (var (entryPath, data) in entries)
        {
            pak.AddFile(entryPath, data);
        }
        pak.Write(path);
    }

    [Fact]
    public async Task GetPublishedFileDetailsBatch_ChunksMapsOutOfOrderAndVerifiesResult9()
    {
        // 55 IDs -> 2 chunks (50 + 5).
        var ids = Enumerable.Range(1001, 55).Select(i => (ulong)i).ToArray();
        int legacyCalls = 0;

        var handler = new DynamicHttpHandler(async (req, ct) =>
        {
            string url = req.RequestUri?.ToString() ?? "";
            if (url.Contains(Fixtures.LegacyFragment, StringComparison.Ordinal))
            {
                Interlocked.Increment(ref legacyCalls);
                string form = await req.Content!.ReadAsStringAsync(ct);
                var batchIds = form.Split('&')
                    .Where(p => p.StartsWith("publishedfileids[", StringComparison.Ordinal))
                    .Select(p => ulong.Parse(p.Split('=')[1]))
                    .ToArray();

                var arr = new JArray();
                // Emit in reverse order, skipping 1054 completely to test missing-entry handling.
                foreach (ulong id in batchIds.Reverse())
                {
                    if (id == 1054)
                    {
                        continue;
                    }
                    if (id is 1051 or 1052)
                    {
                        arr.Add(new JObject
                        {
                            ["publishedfileid"] = id.ToString(),
                            ["result"] = 9,
                        });
                    }
                    else
                    {
                        arr.Add(new JObject
                        {
                            ["publishedfileid"] = id % 2 == 0 ? id : id.ToString(),
                            ["result"] = 1,
                            ["consumer_app_id"] = 550,
                            ["file_url"] = $"https://example.com/{id}.vpk",
                            ["title"] = $"Mod {id}",
                            ["time_updated"] = 1000UL + id,
                        });
                    }
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(new JObject { ["response"] = new JObject { ["publishedfiledetails"] = arr } }.ToString(), Encoding.UTF8, "application/json"),
                };
            }

            if (url.Contains("id=1051", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            if (url.Contains("id=1052", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<html><a href=\"https://steamcommunity.com/sharedfiles/filedetails/?id=1052\">ok</a></html>", Encoding.UTF8, "text/html"),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var client = new HttpClient(handler);
        var results = await PublishedFileUtils.GetPublishedFileDetailsAsync(ids, client, CancellationToken.None);

        Assert.Equal(2, legacyCalls);
        Assert.Equal(55, results.Count);
        Assert.True(results[1001].IsSucceeded);
        Assert.Equal("Mod 1001", results[1001].Content.Title);
        Assert.True(results[1050].IsSucceeded);
        Assert.Equal(GetPublishedFileDetailsResultStatus.InvalidPublishedFileId, results[1051].Status);
        Assert.Equal(GetPublishedFileDetailsResultStatus.Failed, results[1052].Status);
        Assert.Equal(GetPublishedFileDetailsResultStatus.Failed, results[1054].Status);
        Assert.True(results[1055].IsSucceeded);
    }

    [Fact]
    public async Task GetPublishedFileDetailsBatch_KeyRoutePartialHit_FallsBackOnlyForMissing()
    {
        const string key = "11112222333344445555666677778888";
        string? legacyPostBody = null;

        var handler = new DynamicHttpHandler(async (req, ct) =>
        {
            string url = req.RequestUri?.ToString() ?? "";
            if (url.Contains(Fixtures.GetDetailsFragment, StringComparison.Ordinal))
            {
                // Return 2001 via key route (consumer_appid + url), omit 2002 so only 2002 falls back.
                string json = """
                    {"response":{"publishedfiledetails":[{"publishedfileid":"2001","result":1,"consumer_appid":550,"url":"https://example.com/2001.vpk","title":"Key 2001","time_updated":555}]}}
                    """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                };
            }
            if (url.Contains(Fixtures.LegacyFragment, StringComparison.Ordinal))
            {
                legacyPostBody = await req.Content!.ReadAsStringAsync(ct);
                string json = """
                    {"response":{"publishedfiledetails":[{"publishedfileid":"2002","result":1,"consumer_app_id":550,"file_url":"https://example.com/2002.vpk","title":"Legacy 2002","time_updated":666}]}}
                    """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var client = new HttpClient(handler);
        var results = await PublishedFileUtils.GetPublishedFileDetailsAsync([2001UL, 2002UL], client, key, CancellationToken.None);

        Assert.True(results[2001].IsSucceeded);
        Assert.Equal("Key 2001", results[2001].Content.Title);
        Assert.True(results[2002].IsSucceeded);
        Assert.Equal("Legacy 2002", results[2002].Content.Title);
        Assert.NotNull(legacyPostBody);
        Assert.Contains("itemcount=1", legacyPostBody, StringComparison.Ordinal);
        Assert.Contains("2002", legacyPostBody, StringComparison.Ordinal);
        Assert.DoesNotContain("2001", legacyPostBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeyRoute_Transient429And503RetriesWithoutRejectingKey_While403RejectsKey()
    {
        const string transientKey = "22223333444455556666777788889999";
        const string badKey = "3333444455556666777788889999aaaa";
        var originalDelay = PublishedFileUtils.TransientRetryBaseDelay;
        PublishedFileUtils.TransientRetryBaseDelay = TimeSpan.FromMilliseconds(5);

        try
        {
            int keyAttempts = 0;
            int legacyHits = 0;
            var handler = new DynamicHttpHandler((req, _) =>
            {
                string url = req.RequestUri?.ToString() ?? "";
                if (url.Contains(Fixtures.GetDetailsFragment, StringComparison.Ordinal))
                {
                    if (req.Headers.GetValues("x-webapi-key").Single() == badKey)
                    {
                        Interlocked.Increment(ref keyAttempts);
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
                        {
                            Content = new StringContent(Fixtures.HtmlError, Encoding.UTF8, "text/html"),
                        });
                    }

                    int attempt = Interlocked.Increment(ref keyAttempts);
                    if (attempt == 1)
                    {
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
                    }
                    if (attempt == 2)
                    {
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                    }
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(Fixtures.GetDetailsOk, Encoding.UTF8, "application/json"),
                    });
                }
                if (url.Contains(Fixtures.LegacyFragment, StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref legacyHits);
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(Fixtures.LegacyOk, Encoding.UTF8, "application/json"),
                    });
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            using var client = new HttpClient(handler);
            var ok = await PublishedFileUtils.GetPublishedFileDetailsAsync(3001, client, transientKey, CancellationToken.None);
            Assert.True(ok.IsSucceeded);
            Assert.Equal("GetDetails Title", ok.Content.Title);
            Assert.Equal(3, keyAttempts);
            Assert.Equal(0, legacyHits);

            // Key must NOT be rejected after transient 429/503; next call still uses key route.
            var okAgain = await PublishedFileUtils.GetPublishedFileDetailsAsync(3002, client, transientKey, CancellationToken.None);
            Assert.True(okAgain.IsSucceeded);
            Assert.Equal(4, keyAttempts);

            // Now test 403 rejects badKey so second call skips key route.
            keyAttempts = 0;
            var firstBad = await PublishedFileUtils.GetPublishedFileDetailsAsync(3003, client, badKey, CancellationToken.None);
            var secondBad = await PublishedFileUtils.GetPublishedFileDetailsAsync(3003, client, badKey, CancellationToken.None);
            Assert.True(firstBad.IsSucceeded);
            Assert.True(secondBad.IsSucceeded);
            Assert.Equal(1, keyAttempts);
            Assert.Equal(2, legacyHits);
        }
        finally
        {
            PublishedFileUtils.TransientRetryBaseDelay = originalDelay;
        }
    }

    [Fact]
    public async Task CheckWorkshopPageExists_StreamsAtMost64Kb()
    {
        var prefix = Encoding.UTF8.GetBytes("<html><body><a href=\"https://steamcommunity.com/sharedfiles/filedetails/?id=4001\">mod</a>");
        var handler = new DynamicHttpHandler((req, _) =>
        {
            string url = req.RequestUri?.ToString() ?? "";
            if (url.Contains(Fixtures.LegacyFragment, StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(Fixtures.Result9, Encoding.UTF8, "application/json"),
                });
            }
            if (url.Contains(Fixtures.PageFragment, StringComparison.Ordinal))
            {
                // Throws if reader tries to consume past 80 KB (total declared 512 KB).
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new TruncatedFailAfterStream(prefix, 80 * 1024, 512 * 1024)),
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using var client = new HttpClient(handler);
        var result = await PublishedFileUtils.GetPublishedFileDetailsAsync(4001, client, CancellationToken.None);
        Assert.Equal(GetPublishedFileDetailsResultStatus.Failed, result.Status);
    }

    [Fact]
    public async Task OlderSourceCannotOverwriteCurrentCache()
    {
        using var temp = new TempDirectory();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int count = 0;
        using var http = new HttpClient(new DynamicHttpHandler(async (_, token) =>
        {
            bool old = Interlocked.Increment(ref count) == 1;
            if (old)
            {
                started.SetResult();
                await release.Task.WaitAsync(token);
            }
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent(old ? Fixtures.LegacyOk : Fixtures.GetDetailsOk)
            };
        }));
        await using var root = new AddonRoot
        {
            TaskScheduler = TaskScheduler.Default, HttpClient = http,
            DirectoryPath = temp.Path, DownloadService = new FakeDownloadService()
        };
        using var block = root.BlockAutoCheck();
        var addon = AddonNode.Create<WorkshopVpkAddon>(root);
        addon.Name = "generation";
        addon.PublishedFileId = 123;
        var first = addon.GetPublishedFileDetailsAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        root.UseSteamAnonymousWorkshopApi = true;
        GetPublishedFileDetailsResult current;
        try { current = await addon.GetPublishedFileDetailsAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
        finally { release.TrySetResult(); }
        Assert.Equal("Legacy Title", (await first).Content.Title);
        Assert.Equal("GetDetails Title", current.Content.Title);
        Assert.Same(current.Content, addon.PublishedFileDetailsCache);
    }

    [Theory]
    [InlineData(NetworkError.Tls, true)]
    [InlineData(NetworkError.Timeout, true)]
    [InlineData(NetworkError.Service, true)]
    [InlineData(NetworkError.Network, true)]
    [InlineData(NetworkError.RateLimited, true)]
    [InlineData(NetworkError.InvalidContent, true)]
    [InlineData(NetworkError.ProxyAuthentication, false)]
    [InlineData(NetworkError.ProxyConnection, false)]
    [InlineData(NetworkError.Configuration, false)]
    public async Task OnlySharedRouteErrorsAbortKeyedFallback(NetworkError reason, bool fallback)
    {
        int requests = 0;
        using var http = new HttpClient(new DynamicHttpHandler((req, _) =>
        {
            requests++;
            if (req.Method == HttpMethod.Get) throw new NetworkFailure(reason);
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(Fixtures.LegacyOk) });
        }));
        var result = await PublishedFileUtils.GetPublishedFileDetailsAsync(42, http, "failure-key", default);
        Assert.Equal(fallback, result.IsSucceeded);
        Assert.Equal(fallback ? 2 : 1, requests);
        if (!fallback) Assert.Equal(reason, result.FailureReason);
    }

    [Fact]
    public async Task ReverifiedKeyResumesImmediately()
    {
        const string key = "AB1234567890AB1234567890AB123456";
        int hits = 0;
        using var http = new HttpClient(new DynamicHttpHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Post) return Task.FromResult(new HttpResponseMessage { Content = new StringContent(Fixtures.LegacyOk) });
            return Task.FromResult(new HttpResponseMessage(++hits switch
            {
                1 => HttpStatusCode.Forbidden, 2 => HttpStatusCode.BadRequest, _ => HttpStatusCode.OK
            }) { Content = new StringContent(Fixtures.GetDetailsOk) });
        }));
        await PublishedFileUtils.GetPublishedFileDetailsAsync(42, http, key, default);
        await PublishedFileUtils.GetPublishedFileDetailsAsync(42, http, key, default);
        Assert.Equal(1, hits);
        Assert.Equal(SteamApiKeyTestResult.Inconclusive, await PublishedFileUtils.TestSteamApiKeyAsync(key, http, default));
        Assert.Equal(SteamApiKeyTestResult.Valid, await PublishedFileUtils.TestSteamApiKeyAsync(key, http, default));
        Assert.Equal("GetDetails Title", (await PublishedFileUtils.GetPublishedFileDetailsAsync(42, http, key, default)).Content.Title);
        Assert.Equal(4, hits);
    }

    [Fact]
    public async Task ExhaustedRateLimitIsScopedToTheCurrentSourceGeneration()
    {
        int requests = 0;
        using var http = new HttpClient(new DynamicHttpHandler((_, _) =>
        {
            requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        }));
        var prior = PublishedFileUtils.TransientRetryBaseDelay;
        PublishedFileUtils.TransientRetryBaseDelay = TimeSpan.Zero;
        try
        {
            async Task<WorkshopDependencyProgressSnapshot> Query(long generation)
            {
                var session = Guid.NewGuid();
                using var progress = new Gui::FireAxe.ViewModels.WorkshopDependencyProgressViewModel(session, post: _ => { });
                progress.BeginAttempt(1);
                await WorkshopDependencies.ResolveAsync(1, http, null, default, progress: progress, sessionId: session,
                    metadataOptions: new(SourceGeneration: new(generation, default, false, false, "hash")));
                progress.Flush();
                return progress.Snapshot!;
            }
            var first = await Query(20);
            Assert.Contains(first.ProviderEvents!, e => e.RetryAfterSeconds == 15);
            int afterFirst = requests;
            var second = await Query(20);
            Assert.Contains(second.ProviderEvents!, e => e.Outcome == WorkshopProviderOutcomeKind.CoolingDown);
            Assert.Equal(afterFirst + 1, requests); // Only the workshop page.
            await Query(21);
            Assert.Equal(2 * afterFirst + 1, requests);
        }
        finally
        {
            PublishedFileUtils.TransientRetryBaseDelay = prior;
            PublishedFileUtils.ResetSourceCooldowns();
        }
    }

    [Fact]
    public async Task LongRetryAfterSkipsFollowingBatchesUntilReset()
    {
        int requests = 0;
        using var http = new HttpClient(new DynamicHttpHandler((_, _) =>
        {
            requests++;
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new(TimeSpan.FromMinutes(1));
            return Task.FromResult(response);
        }));
        try
        {
            await PublishedFileUtils.GetPublishedFileDetailsAsync(Enumerable.Range(1, 101).Select(x => (ulong)x), http, default);
            Assert.Equal(1, requests);
            PublishedFileUtils.ResetSourceCooldowns();
            await PublishedFileUtils.GetPublishedFileDetailsAsync(1, http, default);
            Assert.Equal(2, requests);
        }
        finally { PublishedFileUtils.ResetSourceCooldowns(); }
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task RetryAfterGreaterThanTwoMinutesIsPreservedWithoutTruncatingTo120(HttpStatusCode statusCode)
    {
        int requests = 0;
        using var http = new HttpClient(new DynamicHttpHandler((_, _) =>
        {
            requests++;
            var response = new HttpResponseMessage(statusCode);
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(600));
            return Task.FromResult(response);
        }));
        try
        {
            var session = Guid.NewGuid();
            using var progress = new Gui::FireAxe.ViewModels.WorkshopDependencyProgressViewModel(session, post: _ => { });
            progress.BeginAttempt(1);
            await WorkshopDependencies.ResolveAsync(1, http, null, default, progress: progress, sessionId: session,
                metadataOptions: new(SourceGeneration: new(900 + (int)statusCode, default, false, false, "hash")));
            progress.Flush();
            Assert.Contains(progress.Snapshot!.ProviderEvents!, e => e.RetryAfterSeconds is >= 595 and <= 600);
            int afterFirst = requests;
            progress.BeginAttempt(2);
            await WorkshopDependencies.ResolveAsync(1, http, null, default, progress: progress, sessionId: session, attemptId: 2,
                metadataOptions: new(SourceGeneration: new(900 + (int)statusCode, default, false, false, "hash")));
            progress.Flush();
            Assert.Contains(progress.Snapshot!.ProviderEvents!, e => e.Outcome == WorkshopProviderOutcomeKind.CoolingDown);
            Assert.Equal(afterFirst + 1, requests); // Only the workshop page fallback runs.
        }
        finally { PublishedFileUtils.ResetSourceCooldowns(); }
    }

    [Fact]
    public async Task AddonRootCheck_CoalescesMultipleWorkshopAddonsIntoSingleBatchPost()
    {
        using var temp = new TempDirectory();
        int legacyHits = 0;

        var handler = new DynamicHttpHandler(async (req, ct) =>
        {
            string url = req.RequestUri?.ToString() ?? "";
            if (url.Contains(Fixtures.LegacyFragment, StringComparison.Ordinal))
            {
                Interlocked.Increment(ref legacyHits);
                string form = await req.Content!.ReadAsStringAsync(ct);
                var batchIds = form.Split('&')
                    .Where(p => p.StartsWith("publishedfileids[", StringComparison.Ordinal))
                    .Select(p => ulong.Parse(p.Split('=')[1]))
                    .ToArray();

                var arr = new JArray();
                foreach (ulong id in batchIds)
                {
                    arr.Add(new JObject
                    {
                        ["publishedfileid"] = id.ToString(),
                        ["result"] = 1,
                        ["consumer_app_id"] = 550,
                        ["file_url"] = "",
                        ["title"] = $"Coalesced {id}",
                        ["time_updated"] = 999UL,
                    });
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(new JObject { ["response"] = new JObject { ["publishedfiledetails"] = arr } }.ToString(), Encoding.UTF8, "application/json"),
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var root = new AddonRoot
        {
            TaskScheduler = TaskScheduler.Default,
            HttpClient = new HttpClient(handler),
            DownloadService = new FakeDownloadService(),
            DirectoryPath = temp.Path,
        };

        // The production cache is weak. Keep each published value alive
        // while other checks finish so parallel tests cannot GC it first.
        var observed = new ConcurrentDictionary<WorkshopVpkAddon, PublishedFileDetails>();
        var workshops = new List<WorkshopVpkAddon>();
        using (root.BlockAutoCheck())
        {
            for (int i = 0; i < 10; i++)
            {
                var w = AddonNode.Create<WorkshopVpkAddon>(root);
                w.Name = $"Mod_{i}";
                w.PublishedFileId = (ulong)(5000 + i);
                w.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(w.PublishedFileDetailsCache) && w.PublishedFileDetailsCache is { } details)
                        observed[w] = details;
                };
                workshops.Add(w);
            }
        }

        root.Check();
        Assert.NotNull(root.CheckTask);
        await root.CheckTask;

        Assert.Equal(1, legacyHits);
        Assert.All(workshops, w =>
        {
            Assert.True(observed.TryGetValue(w, out var details));
            Assert.Equal($"Coalesced {w.PublishedFileId}", details.Title);
            Assert.Same(details, w.PublishedFileDetailsCache);
        });

        await root.DisposeAsync();
    }

    [Fact]
    public async Task VpkArchiveCache_SharedAcrossValidityAndConflictScan_InvalidatesOnModify()
    {
        using var temp = new TempDirectory();
        var root = new AddonRoot
        {
            TaskScheduler = TaskScheduler.Default,
            HttpClient = new HttpClient(new StubHttpMessageHandler()),
            DownloadService = new FakeDownloadService(),
            DirectoryPath = temp.Path,
        };

        using (root.BlockAutoCheck())
        {
            var a = AddonNode.Create<LocalVpkAddon>(root);
            a.Name = "a";
            a.IsEnabled = true;
            var b = AddonNode.Create<LocalVpkAddon>(root);
            b.Name = "b";
            b.IsEnabled = true;

            WriteVpk(a.VpkFilePath!, ("scripts/shared.txt", [1, 2, 3]), ("scripts/only_a.txt", [1]));
            WriteVpk(b.VpkFilePath!, ("scripts/shared.txt", [4, 5, 6]), ("scripts/only_b.txt", [2]));

            string scopedPrefix = Path.GetFullPath(temp.Path)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            StringComparison pathComparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            long scopedHits = 0;
            long scopedMisses = 0;
            void OnAccessObserved(string fullPath, bool isHit)
            {
                if (!fullPath.StartsWith(scopedPrefix, pathComparison))
                {
                    return;
                }
                if (isHit)
                {
                    Interlocked.Increment(ref scopedHits);
                }
                else
                {
                    Interlocked.Increment(ref scopedMisses);
                }
            }

            VpkArchiveCache.AccessObserved += OnAccessObserved;
            try
            {
                await Task.WhenAll(a.CheckVpkValidity(), b.CheckVpkValidity());
                Assert.Equal(2, Volatile.Read(ref scopedMisses));
                Assert.Equal(0, Volatile.Read(ref scopedHits));

                // Conflict scan reuses the same parsed archive entries without re-reading disk.
                var conflictResult = await root.CheckVpkAddonConflictsAsync();
                Assert.True(conflictResult.HasConflict);
                Assert.Equal(2, Volatile.Read(ref scopedMisses));
                Assert.Equal(2, Volatile.Read(ref scopedHits));

                // Modifying b.vpk invalidates its entry via length/mtime change.
                WriteVpk(b.VpkFilePath!, ("scripts/unique_b.txt", new byte[128]));
                File.SetLastWriteTimeUtc(b.VpkFilePath!, DateTime.UtcNow.AddSeconds(2));
                for (int i = 0; i < 100 && root.CheckVpkAddonConflictsTask is not null; i++)
                {
                    await Task.Delay(10);
                }
                var secondConflict = await root.CheckVpkAddonConflictsAsync();
                Assert.False(secondConflict.HasConflict);
                Assert.Equal(3, Volatile.Read(ref scopedMisses));
                Assert.Equal(3, Volatile.Read(ref scopedHits));
            }
            finally
            {
                VpkArchiveCache.AccessObserved -= OnAccessObserved;
            }
        }

        await root.DisposeAsync();
    }

    [Fact]
    public async Task ConflictScan_SingleValueUpgrade_HandlesUniqueMultiConflictAndSameAddonDuplicates()
    {
        using var temp = new TempDirectory();
        var root = new AddonRoot
        {
            TaskScheduler = TaskScheduler.Default,
            HttpClient = new HttpClient(new StubHttpMessageHandler()),
            DownloadService = new FakeDownloadService(),
            DirectoryPath = temp.Path,
        };

        using (root.BlockAutoCheck())
        {
            var a = AddonNode.Create<LocalVpkAddon>(root);
            a.Name = "a";
            a.IsEnabled = true;
            var b = AddonNode.Create<LocalVpkAddon>(root);
            b.Name = "b";
            b.IsEnabled = true;
            var c = AddonNode.Create<LocalVpkAddon>(root);
            c.Name = "c";
            c.IsEnabled = true;

            // Duplicate ref to 'a' at same priority should not self-conflict.
            var refA = AddonNode.Create<RefAddonNode>(root);
            refA.Name = "refA";
            refA.SourceAddonId = a.Id;
            refA.IsEnabled = true;

            WriteVpk(a.VpkFilePath!, ("scripts/u1.txt", [1]), ("scripts/two.txt", [1]), ("scripts/three.txt", [1]));
            WriteVpk(b.VpkFilePath!, ("scripts/u2.txt", [1]), ("scripts/two.txt", [2]), ("scripts/three.txt", [2]));
            WriteVpk(c.VpkFilePath!, ("scripts/u3.txt", [1]), ("scripts/three.txt", [3]));

            var result = await AddonConflictUtils.CheckVpkConflictsAsync(root.Nodes);
            Assert.True(result.HasConflict);
            Assert.DoesNotContain("scripts/u1.txt", result.ConflictingFiles);
            Assert.DoesNotContain("scripts/u2.txt", result.ConflictingFiles);
            Assert.DoesNotContain("scripts/u3.txt", result.ConflictingFiles);
            Assert.Equal(2, result.GetConflictingAddons("scripts/two.txt").Count());
            Assert.Equal(3, result.GetConflictingAddons("scripts/three.txt").Count());
        }

        await root.DisposeAsync();
    }

    [Fact]
    public async Task DirectoryEvictionIsScopedAndDisposalReleasesRemainingEntries()
    {
        using var temp = new TempDirectory();
        using var http = new HttpClient(new StubHttpMessageHandler());
        await using var root = new AddonRoot { TaskScheduler = TaskScheduler.Default, HttpClient = http, DirectoryPath = temp.Path };
        string first = Directory.CreateDirectory(Path.Join(temp.Path, "Lib")).FullName;
        string second = Directory.CreateDirectory(Path.Join(temp.Path, "Lib2")).FullName;
        string a = Path.Join(first, "a.vpk"), b = Path.Join(second, "b.vpk");
        foreach (string file in new[] { a, b })
        {
            WriteVpk(file, ("scripts/example.txt", [1]));
            VpkArchiveCache.InspectOrRead(file);
            Assert.True(VpkArchiveCache.TryGetCachedFiles(file, out _));
        }
        Assert.Equal(1, VpkArchiveCache.RemoveByDirectoryPrefix(Path.Join(first, ".")));
        Assert.Equal(0, VpkArchiveCache.RemoveByDirectoryPrefix(first));
        Assert.False(VpkArchiveCache.TryGetCachedFiles(a, out _));
        Assert.True(VpkArchiveCache.TryGetCachedFiles(b, out _));
        await root.DisposeAsync();
        Assert.False(VpkArchiveCache.TryGetCachedFiles(b, out _));
    }

    [Fact]
    public async Task AddonRoot_AsyncSaveSkipsUnchangedContent_AndPrunesStaleAddonInfoCache()
    {
        using var temp = new TempDirectory();
        var root = new AddonRoot
        {
            TaskScheduler = TaskScheduler.Default,
            HttpClient = new HttpClient(new StubHttpMessageHandler()),
            DownloadService = new FakeDownloadService(),
            DirectoryPath = temp.Path,
        };

        string staleVpkPath = Path.Join(temp.Path, "deleted.vpk");
        await File.WriteAllBytesAsync(staleVpkPath, [1, 2, 3]);
        root.CacheAddonInfo(staleVpkPath, new VpkAddonInfo { Title = "Deleted" });
        File.Delete(staleVpkPath);

        var asyncSave = ((ISaveable)root).CaptureAsyncSaveAction();
        Assert.NotNull(asyncSave);
        await asyncSave!(CancellationToken.None);
        Assert.Equal(1, root.WrittenSaveCount);

        // Second async save with unchanged tree skips rewriting .addonroot.
        var asyncSave2 = ((ISaveable)root).CaptureAsyncSaveAction();
        await asyncSave2!(CancellationToken.None);
        Assert.Equal(1, root.WrittenSaveCount);

        // Stale addoninfo entry for deleted file was pruned during flush.
        Assert.False(root.TryGetCachedAddonInfo(staleVpkPath, out _));

        // Mutating the tree causes the next async save to write.
        using (root.BlockAutoCheck())
        {
            var local = AddonNode.Create<LocalVpkAddon>(root);
            local.Name = "changed";
        }
        var asyncSave3 = ((ISaveable)root).CaptureAsyncSaveAction();
        await asyncSave3!(CancellationToken.None);
        Assert.Equal(2, root.WrittenSaveCount);

        // Equal-length edits still change the UTF-8 digest.
        using (root.BlockAutoCheck()) root.Nodes.Single().Name = "updated";
        await ((ISaveable)root).CaptureAsyncSaveAction()!(CancellationToken.None);
        Assert.Equal(3, root.WrittenSaveCount);
        Assert.Contains("updated", File.ReadAllText(Path.Join(temp.Path, AddonRoot.SaveFileName)));

        await root.DisposeAsync();
    }

    [Fact]
    public async Task DownloadService_DefersHeadReusesHandlerAndCancelsCleanly()
    {
        using var temp = new TempDirectory();
        int headFactoryCount = 0;
        var firstHeadEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstHead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var settings = new DownloadServiceSettings
        {
            MaxConcurrentDownloads = 1,
            MaxThreads = 2,
        };

        await using var service = new DownloadService(settings, _ =>
        {
            Interlocked.Increment(ref headFactoryCount);
            return new DynamicHttpHandler(async (_, ct) =>
            {
                firstHeadEntered.TrySetResult();
                await releaseFirstHead.Task.WaitAsync(ct);
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([]),
                };
                resp.Content.Headers.ContentLength = 1024;
                return resp;
            });
        });

        using var item1 = service.Download("https://example.invalid/1.vpk", Path.Join(temp.Path, "1.vpk"));
        await firstHeadEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Second item is queued behind MaxConcurrentDownloads=1: its HEAD must not run yet,
        // and cancelling it while queued must cleanly result in Cancelled (not Failed).
        using var item2 = service.Download("https://example.invalid/2.vpk", Path.Join(temp.Path, "2.vpk"));
        await Task.Delay(30);
        Assert.Equal(1, headFactoryCount);
        item2.Cancel();
        await item2.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(DownloadStatus.Cancelled, item2.Status);
        Assert.Equal(1, headFactoryCount);

        // Reusing GetContentLengthAsync after first HEAD does not construct another handler.
        releaseFirstHead.TrySetResult();
        long len = await service.GetContentLengthAsync("https://example.invalid/3.vpk");
        Assert.Equal(1024, len);
        Assert.Equal(1, headFactoryCount);

        item1.Cancel();
        await item1.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(DownloadStatus.Cancelled, item1.Status);
    }
}
