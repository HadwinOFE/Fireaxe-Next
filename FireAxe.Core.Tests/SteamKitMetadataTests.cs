extern alias Gui;

using Xunit;
using Raw = SteamKit2.Internal.PublishedFileDetails;
using Priority = FireAxe.WorkshopMetadataSourcePriority;
using Kind = FireAxe.WorkshopMetadataFailureKind;
using Results = System.Collections.Generic.IReadOnlyDictionary<ulong, FireAxe.GetPublishedFileDetailsResult>;

namespace FireAxe.Core.Tests;

public sealed class SteamKitMetadataTests
{
    private const ulong Id = 2419345608;
    private static Raw Item() => new()
    {
        publishedfileid = Id, result = 1, consumer_appid = 550, file_type = 0, time_updated = 100, file_size = 42,
        file_url = "https://cdn.steamusercontent.com/item.vpk", title = "Example\n"
    };

    private static GetPublishedFileDetailsResult Validate(Raw raw, bool children = true) =>
        SteamKitAnonymousMetadataSource.ValidateAndConvertDetails(Id, raw, children, DateTimeOffset.FromUnixTimeSeconds(200));

    [Fact]
    public void MissingVisibilityIsNotPublic()
    {
        var raw = Item();
        Assert.False(Validate(raw).IsSucceeded);
        raw.visibility = 0;
        Assert.True(Validate(raw).IsSucceeded);
        Assert.Null(Validate(raw, false).Content.ChildCount);
        Assert.Null(Validate(raw).Content.ChildCount);
        raw.num_children = 0;
        Assert.Equal(0, Validate(raw).Content.ChildCount);
        raw.num_children = 1;
        raw.children.Add(new() { publishedfileid = 5 });
        raw.children.Add(new() { publishedfileid = 5 });
        raw.children.Add(new());
        raw.visibility = 3;
        raw.preview_url = "https://example.invalid/x";
        var details = Validate(raw).Content;
        Assert.Equal("Example", details.Title);
        Assert.Empty(details.PreviewUrl);
        Assert.Equal([5UL], details.ChildIds);
        Assert.Null(details.ChildCount);
    }

    [Theory]
    [InlineData(1, 1, false)]
    [InlineData(1, 2, false)]
    [InlineData(1, 3, true)]
    [InlineData(15, 0, false)]
    [InlineData(17, 0, false)]
    [InlineData(24, 0, false)]
    public void Restricted(int result, int visibility, bool banned)
    {
        var raw = Item();
        raw.result = (uint)result;
        raw.visibility = (uint)visibility;
        raw.banned = banned;
        Assert.Equal(Kind.AccessRestricted, Validate(raw).FailureKind);
    }

    [Fact]
    public void InvalidFieldsNeverProduceDownloads()
    {
        var raw = Item();
        raw.visibility = 0;
        raw.result = 9;
        Assert.Equal(GetPublishedFileDetailsResultStatus.InvalidPublishedFileId, Validate(raw).Status);
        raw.result = 1;
        raw.publishedfileid++;
        Assert.False(Validate(raw).IsSucceeded);
        raw.publishedfileid = Id;
        raw.consumer_appid = 551;
        Assert.False(Validate(raw).IsSucceeded);
        raw.consumer_appid = 550;
        raw.time_updated = 0;
        Assert.False(Validate(raw).IsSucceeded);
        raw.time_updated = 86601;
        Assert.False(Validate(raw).IsSucceeded);
        raw.time_updated = 100;
        raw.file_size = ulong.MaxValue;
        Assert.False(Validate(raw).IsSucceeded);
        raw.file_size = 123;
        raw.file_url = "https://example.invalid/mod.vpk";
        Assert.False(Validate(raw).IsSucceeded);
        raw.file_url = "bad";
        Assert.False(Validate(raw).IsSucceeded);
        raw.Resetfile_url();
        Assert.Equal(Kind.PendingDetails, Validate(raw).FailureKind);
        raw.file_type = 2;
        Assert.True(Validate(raw).Content.IsCollection);
    }

    [Fact]
    public async Task OmittedChildCountRequiresPage()
    {
        var raw = Item();
        raw.visibility = 0;
        var reply = Validate(raw);
        Assert.Null(reply.Content.ChildCount);
        List<string> calls = [];
        using var routes = Routes();
        using var lease = routes.Acquire();
        using var http = new HttpClient(new Handler(calls, 2));
        using var anonymous = new Anonymous(calls, reply);
        var graph = await WorkshopDependencies.ResolveAsync(Id, http, null, default,
            metadataOptions: new(true, AnonymousClient: anonymous, Lease: lease));
        Assert.Equal(["legacy", "anonymous", "page"], calls);
        Assert.False(Assert.Single(graph.Items).Verified);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PartialOfficialDetailsCompleteWithoutMixingVersions(bool dependencies)
    {
        var raw = Item();
        raw.visibility = 0;
        raw.num_children = 0;
        raw.file_size = 900;
        raw.filename = "new.vpk";
        List<string> calls = [];
        using var routes = Routes();
        using var lease = routes.Acquire();
        using var anonymous = new Anonymous(calls, Validate(raw));
        var json = Fixtures.DetailsJson("""
            "result":1,"consumer_app_id":550,"title":"Original","time_updated":10,"file_size":20,"filename":"old.vpk"
            """ + (dependencies ? ""","file_url":"https://cdn.steamusercontent.com/old.vpk" """ : ""));
        using var http = new HttpClient(new StubHttpMessageHandler().Map(Fixtures.LegacyFragment, System.Net.HttpStatusCode.OK, json));
        var replies = await PublishedFileUtils.GetPublishedFileDetailsAsync([Id], http, null, default,
            includeChildren: dependencies, metadataOptions: new(true, AnonymousClient: anonymous, Lease: lease)
            { Purpose = WorkshopQueryPurpose.Download });
        var d = replies[Id].Content;
        Assert.Equal(["anonymous"], calls);
        Assert.Equal("Original", d.Title);
        Assert.Equal(dependencies ? "https://cdn.steamusercontent.com/old.vpk" : raw.file_url, d.FileUrl);
        Assert.Equal(dependencies ? 10UL : 100UL, d.TimeUpdated);
        Assert.Equal(dependencies ? 20UL : 900UL, d.FileSize);
        Assert.Equal(dependencies ? "old.vpk" : "new.vpk", d.FileName);
        Assert.Equal(0, d.ChildCount);
    }

    [Fact]
    public void RpcFailuresBackOffAndBatchDetailsAreReleased()
    {
        var breaker = new SteamKitAnonymousMetadataSource.RpcBreaker();
        Assert.Equal(250, breaker.Failure());
        Assert.Equal(500, breaker.Failure());
        Assert.False(breaker.Open);
        Assert.Equal(1000, breaker.Failure());
        Assert.True(breaker.Open);
        breaker.Reset();
        Assert.False(breaker.Open);
        Assert.Equal(250, breaker.Failure());

        var detail = new SteamKitAnonymousMetadataSource.BatchDetail();
        List<string> calls = [];
        using (detail.Bind((_, n, _) => calls.Add("a" + n))) detail.Report(WorkshopProgressLogKind.ConnectingSteam3);
        detail.Report(WorkshopProgressLogKind.Steam3Disconnected);
        using (detail.Bind((_, n, _) => calls.Add("b" + n))) detail.Report(WorkshopProgressLogKind.ReusingSteam3Session);
        detail.Report(WorkshopProgressLogKind.Steam3Disconnected);
        Assert.Equal(["a0", "b0"], calls);
    }

    [Theory]
    [InlineData("https://cdn.steamusercontent.com.evil.invalid/a")]
    [InlineData("http://cdn.steamusercontent.com/a")]
    [InlineData("https://user:password@cdn.steamusercontent.com/a")]
    public async Task RoutedOfficialResponsesCannotOfferUntrustedDownloads(string url)
    {
        using var routes = Routes();
        using var lease = routes.Acquire();
        using var http = new HttpClient(new StubHttpMessageHandler().Map(Fixtures.LegacyFragment,
            System.Net.HttpStatusCode.OK, Fixtures.LegacyOk.Replace("https://example.com/a.vpk", url)));
        var result = await PublishedFileUtils.GetPublishedFileDetailsAsync(Id, http, null, default,
            metadataOptions: new(Lease: lease) { Purpose = WorkshopQueryPurpose.Download });
        Assert.Equal(Kind.PendingDetails, result.FailureKind);
        Assert.Empty(result.Content.FileUrl);
        Assert.False(WorkshopMetadataAccumulator.Downloadable(result.Content));
    }

    private sealed class Anonymous(List<string> calls, GetPublishedFileDetailsResult result) : ISteamAnonymousWorkshopMetadataClient
    {
        public Task<Results> GetPublishedFileDetailsAsync(IEnumerable<ulong> publishedFileIds, IProxyLease lease,
            bool includeChildren, CancellationToken cancellationToken, WorkshopProgressLogHandler? onLog = null)
        {
            calls.Add("anonymous");
            return Task.FromResult<Results>(publishedFileIds.ToDictionary(id => id, _ => result));
        }

        public Task<SteamAnonymousTestResult> TestConnectionAsync(IProxyGenerationProvider isolatedRoutes, CancellationToken cancellationToken)
            => throw new NotSupportedException();
        public void Dispose() { }
    }

    private sealed class Handler(List<string> calls, int legacy) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var source = request.RequestUri!.Host switch
            {
                "api.steampowered.com" => request.Method == HttpMethod.Get ? "key" : "legacy",
                "steamworkshopdownloader.io" => "third",
                _ => "page"
            };
            calls.Add(source);
            string json = source switch
            {
                "third" => "[]",
                "key" => """{"response":{"publishedfiledetails":[]}}""",
                "legacy" => $$$"""{"response":{"publishedfiledetails":[{"publishedfileid":"2419345608","result":{{{legacy}}},"consumer_app_id":550,"file_url":"https://cdn.steamusercontent.com/mod.vpk"}]}}""",
                _ => ""
            };
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) });
        }
    }

    private static ProxyGenerationProvider Routes() => new(new(ProxyMode.Direct, null), "Test/1");

    [Theory]
    [InlineData(Priority.OfficialThenAnonymousThenThirdParty, "key legacy anonymous third")]
    [InlineData(Priority.ThirdPartyFirst, "third key legacy anonymous")]
    [InlineData(Priority.AnonymousBeforeKeylessHttp, "key anonymous legacy third")]
    public async Task SourceOrder(Priority priority, string expected)
    {
        List<string> calls = [];
        using var routes = Routes();
        using var lease = routes.Acquire();
        using var http = new HttpClient(new Handler(calls, 2));
        using var anonymous = new Anonymous(calls, new(null, GetPublishedFileDetailsResultStatus.Failed));
        await PublishedFileUtils.GetPublishedFileDetailsAsync(Id, http, "order-test", default,
            metadataOptions: new(true, true, priority, anonymous, lease));
        Assert.Equal(expected, string.Join(" ", calls));
    }

    [Theory]
    [InlineData(1, true, "legacy", true)]
    [InlineData(2, false, "legacy", false)]
    [InlineData(9, true, "legacy anonymous", true)]
    [InlineData(15, true, "legacy", false)]
    public async Task OnlyUnresolvedItemsReachAnonymous(int legacy, bool enabled, string expected, bool success)
    {
        List<string> calls = [];
        using var routes = Routes();
        using var lease = routes.Acquire();
        using var http = new HttpClient(new Handler(calls, legacy));
        var raw = Item();
        raw.visibility = 3;
        using var anonymous = new Anonymous(calls, Validate(raw));
        var result = await PublishedFileUtils.GetPublishedFileDetailsAsync(Id, http, null, default,
            metadataOptions: new(enabled, enabled, AnonymousClient: anonymous, Lease: lease));
        Assert.Equal(expected, string.Join(" ", calls));
        Assert.Equal(success, result.IsSucceeded);
        if (legacy == 15) Assert.Equal(Kind.AccessRestricted, result.FailureKind);
    }

    [Fact]
    public async Task RestrictedDependencyStopsBeforeThirdPartyAndPage()
    {
        List<string> calls = [];
        using var routes = Routes();
        using var lease = routes.Acquire();
        using var http = new HttpClient(new Handler(calls, 9));
        using var anonymous = new Anonymous(calls, new(null, GetPublishedFileDetailsResultStatus.Failed, failureKind: Kind.AccessRestricted));
        var result = await WorkshopDependencies.ResolveAsync(Id, http, null, default,
            metadataOptions: new(true, true, AnonymousClient: anonymous, Lease: lease));
        Assert.False(Assert.Single(result.Items).CanAdd);
        Assert.Equal(["legacy", "anonymous"], calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SharedRpcStopsOnlyAfterLastWaiterCancels(bool cancelBoth)
    {
        using var routes = Routes();
        using var lease = routes.Acquire();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        using var client = new SteamKitAnonymousMetadataSource(async (_, ids, _, token) =>
        {
            Interlocked.Increment(ref calls);
            try
            {
                await release.Task.WaitAsync(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                cancelled.TrySetResult();
                throw;
            }
            return ids.ToDictionary(id => id, _ => new GetPublishedFileDetailsResult(new(), GetPublishedFileDetailsResultStatus.Succeeded));
        });
        using var a = new CancellationTokenSource();
        using var b = new CancellationTokenSource();
        var first = client.GetPublishedFileDetailsAsync([Id], lease, true, a.Token);
        var second = client.GetPublishedFileDetailsAsync([Id], lease, true, b.Token);
        a.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.False(cancelled.Task.IsCompleted);
        Assert.Equal(1, calls);
        if (cancelBoth)
        {
            b.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));
        }
        else
        {
            release.SetResult();
            Assert.True((await second)[Id].IsSucceeded);
        }
    }

    [Fact]
    public async Task GenerationsDoNotShareFlightsAndBatchSizeIsBounded()
    {
        using var routes = Routes();
        using var old = routes.Acquire();
        List<ProxyGenerationId> seen = [];
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new SteamKitAnonymousMetadataSource(async (lease, ids, _, token) =>
        {
            seen.Add(lease.GenerationId);
            Assert.InRange(ids.Length, 1, 50);
            if (lease.GenerationId == old.GenerationId) await release.Task.WaitAsync(token);
            return new Dictionary<ulong, GetPublishedFileDetailsResult>();
        });
        var first = client.GetPublishedFileDetailsAsync([1], old, false, default);
        routes.PublishAfterSave(new(ProxyMode.Custom, null), "", "", () => { });
        using var current = routes.Acquire();
        await client.GetPublishedFileDetailsAsync(Enumerable.Range(1, 51).Select(i => (ulong)i), current, false, default)
            .WaitAsync(TimeSpan.FromSeconds(3));
        release.SetResult();
        await first;
        Assert.Equal([old.GenerationId, current.GenerationId, current.GenerationId], seen);
    }

    [Fact]
    public async Task OwnedClientsAndIsolatedTestFailClosedOnInvalidCustomRoute()
    {
        using var routes = new ProxyGenerationProvider(new(ProxyMode.Custom, null), "Test/1");
        using var lease = routes.Acquire();
        var factory = Assert.IsAssignableFrom<ISteamKitHttpClientFactoryLease>(lease);
        using var first = factory.CreateSteamKitHttpClient();
        using var second = factory.CreateSteamKitHttpClient();
        Assert.NotSame(first, second);
        Assert.Equal(TimeSpan.FromSeconds(20), second.Timeout);
        first.Dispose();
        foreach (var http in new[] { second, lease.Http })
            Assert.Equal(NetworkError.Configuration, (await Assert.ThrowsAsync<NetworkFailure>(
                () => http.GetAsync("https://example.invalid"))).Reason);
        using var client = new SteamKitAnonymousMetadataSource();
        Assert.Equal(NetworkError.Configuration, (await client.TestConnectionAsync(routes, default)).NetworkError);
    }

    [Fact]
    public void NewAndLegacySettings()
    {
        using var temp = new TempDirectory();
        using var fresh = DocumentDirectoryMigrationTests.Open(temp.Path);
        Assert.False(fresh.IsSteamAnonymousWorkshopMetadataEnabled);
        Assert.False(fresh.IsThirdPartyWorkshopMetadataEnabled);
        Assert.Equal(Priority.OfficialThenAnonymousThenThirdParty, fresh.WorkshopMetadataSourcePriority);
        var file = Path.Join(temp.Path, Gui::FireAxe.AppSettings.SettingsFileName);
        File.WriteAllText(file, """{"IsThirdPartyWorkshopMetadataEnabled":true}""");
        using var old = DocumentDirectoryMigrationTests.Open(temp.Path);
        Assert.Equal(Priority.ThirdPartyFirst, old.WorkshopMetadataSourcePriority);
        File.WriteAllText(file, """{"IsThirdPartyWorkshopMetadataEnabled":true,"WorkshopMetadataSourcePriority":0}""");
        using var explicitOrder = DocumentDirectoryMigrationTests.Open(temp.Path);
        Assert.Equal(Priority.OfficialThenAnonymousThenThirdParty, explicitOrder.WorkshopMetadataSourcePriority);
        explicitOrder.SaveWorkshopMetadata(true, false, Priority.AnonymousBeforeKeylessHttp);
        using var saved = DocumentDirectoryMigrationTests.Open(temp.Path);
        Assert.True(saved.IsSteamAnonymousWorkshopMetadataEnabled);
        Assert.False(saved.IsThirdPartyWorkshopMetadataEnabled);
        Assert.Equal(Priority.AnonymousBeforeKeylessHttp, saved.WorkshopMetadataSourcePriority);
    }

    [Fact]
    public async Task WorkshopSourceTestUsesUnsavedProxyDraftAndInvalidatesOnEdit()
    {
        using var temp = new TempDirectory();
        using var session = Gui::FireAxe.AwAUIApp.Services.LibrarySession.OpenSandbox(
            new Gui::FireAxe.AwAUIApp.Platform.SandboxProfilePaths(temp.Path), 0);
        using var window = new Gui::FireAxe.AwAUIApp.Views.SettingsWindowView(session, new(), () => { }, () => false);
        var proxy = window.Proxy;
        proxy.Mode = (int)ProxyMode.Custom;
        proxy.Address = "http://127.0.0.1:7890";
        Assert.Equal(ProxyMode.System, session.Settings.Proxy.Mode);

        ProxyRoute? observed = null;
        var test = window.Sources[0];
        bool verified = false;
        await test.TestAsync(_ =>
        {
            using var routes = proxy.Snapshot()!.Open(Gui::FireAxe.AppSettingsExtensions.UserAgent);
            using var lease = routes.Acquire();
            observed = lease.Route;
            return Task.FromResult(Gui::FireAxe.Resources.Texts.Success);
        }, () => verified = true);
        Assert.True(verified);
        Assert.Contains(Gui::FireAxe.Resources.Texts.Success, test.Result);
        Assert.Equal(new ProxyRoute(ProxyMode.Custom, new Uri("http://127.0.0.1:7890")), observed);

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inFlightTest = window.Sources[1];
        verified = false;
        var pending = inFlightTest.TestAsync(async token =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                cancelled.TrySetResult();
                throw;
            }
            return Gui::FireAxe.Resources.Texts.Success;
        }, () => verified = true);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(inFlightTest.Running);
        proxy.Address = "http://127.0.0.1:7891";
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await pending;
        Assert.False(inFlightTest.Running);
        Assert.False(verified);
        Assert.Empty(test.Result);
        Assert.Equal("", inFlightTest.Result);
    }

    [Fact]
    public async Task UnverifiedBannerSwitchesPrimaryActionAndExplainsAllFailureKinds()
    {
        using var temp = new TempDirectory();
        await using var root = new AddonRoot
        {
            DirectoryPath = temp.Path,
            GamePath = "",
            TaskScheduler = TaskScheduler.Default,
            DownloadService = new FakeDownloadService(),
            UseSteamAnonymousWorkshopApi = false
        };
        var result = new WorkshopDependencies(
        [
            new(2419345608, null, false, WorkshopDependencyLookupStatus.Unverified, "The Undead Zone (Remastered)") { FailureKind = Kind.LegacyResultNotFound },
            new(2618683747, null, false, WorkshopDependencyLookupStatus.Unverified, "The Undead Zone [Content Pack]") { FailureKind = Kind.LegacyResultNotFound }
        ], false);

        var vm = new Gui::FireAxe.ViewModels.WorkshopDependencyViewModel(result, root, null, null, false);
        Assert.True(vm.CanEnableAnonymous);
        Assert.Equal(Gui::FireAxe.Resources.Texts.MetadataEnableRetry, vm.PrimaryAction);
        Assert.False(vm.ShowFooterRetry);

        int enableCalls = 0, retryCalls = 0;
        Assert.False(await vm.TryAnonymousAndRetryAsync(
            () => Task.FromResult(false),
            () => enableCalls++,
            () => { retryCalls++; return Task.CompletedTask; }));
        Assert.False(root.UseSteamAnonymousWorkshopApi);
        Assert.Equal(0, enableCalls);
        Assert.Equal(0, retryCalls);

        Assert.True(await vm.TryAnonymousAndRetryAsync(
            () => Task.FromResult(true),
            () => enableCalls++,
            () => { retryCalls++; return Task.CompletedTask; }));
        Assert.True(root.UseSteamAnonymousWorkshopApi);
        Assert.Equal(1, enableCalls);
        Assert.Equal(1, retryCalls);
        Assert.False(vm.CanEnableAnonymous);
        Assert.Equal(Gui::FireAxe.Resources.Texts.MetadataRetry, vm.PrimaryAction);

        var failedAfterEnable = new WorkshopDependencies(
        [
            new(2419345608, null, false, WorkshopDependencyLookupStatus.Unverified, "The Undead Zone (Remastered)") { FailureKind = Kind.SteamAnonymousFailed }
        ], false);
        var retryVm = new Gui::FireAxe.ViewModels.WorkshopDependencyViewModel(failedAfterEnable, root, null, null, false, isRetry: true);
        Assert.False(retryVm.CanEnableAnonymous);
        Assert.Equal(Gui::FireAxe.Resources.Texts.MetadataRetry, retryVm.PrimaryAction);
        int directRetries = 0;
        Assert.True(await retryVm.TryAnonymousAndRetryAsync(
            () => throw new InvalidOperationException("Must not prompt when already enabled"),
            () => throw new InvalidOperationException("Must not re-enable when already enabled"),
            () => { directRetries++; return Task.CompletedTask; }));
        Assert.Equal(1, directRetries);

        foreach (Kind kind in Enum.GetValues<Kind>())
            Assert.False(string.IsNullOrWhiteSpace(Gui::FireAxe.ViewModels.WorkshopDependencyViewModel.Explain(kind)));
        Assert.Contains("2419345608", retryVm.ErrorDetails);
        Assert.Contains(Gui::FireAxe.Resources.Texts.MetadataAnonymousFailed, retryVm.ErrorDetails);
    }

    [Fact]
    public void EmbeddedOpenSourceLicenseAssetsAreCompleteOffline()
    {
        static string ReadAsset(string name)
        {
            using var reader = new StreamReader(Gui::FireAxe.AppGlobal.OpenExportedAsset(name));
            return reader.ReadToEnd();
        }

        string apache = ReadAsset("Apache-2.0.txt");
        Assert.Contains("Apache License", apache);
        Assert.Contains("Version 2.0", apache);

        string lgpl = ReadAsset("LGPL-2.1.txt");
        Assert.Contains("GNU LESSER GENERAL PUBLIC LICENSE", lgpl);
        Assert.Contains("Version 2.1, February 1999", lgpl);

        string notice = ReadAsset("NOTICE.txt");
        foreach (string expected in new[]
        {
            "SteamKit2", "3.5.0", "LGPL-2.1-only", "protobuf-net", "protobuf-net.Core", "System.IO.Hashing",
            "ZstdSharp.Port", "Downloader", "7.1.0", "AwAUI.Desktop.App", "0.4.2", "SkiaSharp", "3.119.4", "ISC License"
        })
            Assert.Contains(expected, notice);
        Assert.DoesNotContain("Semi.Avalonia", notice);
        Assert.DoesNotContain("ReactiveUI.Avalonia", notice);

        string relink = ReadAsset("LGPL-RELINKING.md");
        Assert.Contains("relink-steamkit2.ps1", relink);
        Assert.Contains("SteamKit2AssemblyPath", relink);
    }

    [Fact]
    public void LicenseViewerUsesDarkDocumentSurfaceAndSettingsHasAnonymousHelp()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Join(root.FullName, "FireAxe.sln")))
            root = root.Parent ?? throw new DirectoryNotFoundException("FireAxe.sln");

        string gui = Path.Join(root.FullName, "FireAxe.GUI");
        string viewer = File.ReadAllText(Path.Join(gui, "Views", "OpenSourceLicensesWindow.cs"));
        Assert.Contains("AppGlobal.OpenExportedAsset", viewer);
        Assert.Contains("fa-license-md", viewer);
        Assert.Contains("fa-selectable", viewer);
        string theme = File.ReadAllText(Path.Join(gui, "Theme", "FireAxeTheme.cs"));
        Assert.Matches(@"\.fa-license-md\s*\{[^}]*background:\s*#0E0E10;[^}]*color:\s*#D4D7DD;", theme);
        string settings = File.ReadAllText(Path.Join(gui, "Views", "SettingsWindowView.cs"));
        Assert.Contains("Texts.MetadataSourcesHeader", settings);
        Assert.Contains("Texts.MetadataAnonymousHelp", settings);
        Assert.Contains("FocusSteamApiKey", settings);
        Assert.DoesNotContain("MetadataApplyKey", settings);
        int priority = settings.IndexOf("Row(Texts.MetadataPriority", StringComparison.Ordinal);
        Assert.True(priority >= 0 && priority < settings.IndexOf("scroll.Children.Add(SourceCard(source))", StringComparison.Ordinal));
    }
}
