extern alias Gui;

using System.Net;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Xunit;
using Texts = Gui::FireAxe.Resources.Texts;
using ProgressModel = Gui::FireAxe.ViewModels.WorkshopDependencyProgressViewModel;
using Stage = FireAxe.WorkshopDependencyStage;
using State = FireAxe.WorkshopDependencyNodeState;

namespace FireAxe.Core.Tests;

public class WorkshopDependencyProgressTests
{
    private sealed class Recorder(Action<WorkshopDependencyProgressSnapshot>? callback = null)
        : IProgress<WorkshopDependencyProgressSnapshot>
    {
        public List<WorkshopDependencyProgressSnapshot> Events { get; } = [];
        public void Report(WorkshopDependencyProgressSnapshot value)
        {
            Events.Add(value);
            callback?.Invoke(value);
        }
    }

    private sealed class Graph(Func<ulong, ulong[]> edges) : HttpMessageHandler
    {
        public List<ulong> Queries { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var ids = Regex.Matches(Uri.UnescapeDataString(request.RequestUri!.Query), @"publishedfileids\[\d+\]=(\d+)")
                .Select(match => ulong.Parse(match.Groups[1].Value)).ToArray();
            Queries.AddRange(ids);
            var publishedfiledetails = ids.Select(id => new
            {
                publishedfileid = id, consumer_appid = 550, result = 1, file_type = 0,
                url = "https://example.invalid/a.vpk", file_size = 50, time_updated = 20, num_children = edges(id).Length,
                children = edges(id).Select((child, i) => new { publishedfileid = child.ToString(), sortorder = i, file_type = 0 })
            });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonConvert.SerializeObject(new { response = new { publishedfiledetails } }))
            });
        }
    }

    private sealed class LayerClient(List<string> calls, bool restricted) : ISteamAnonymousWorkshopMetadataClient
    {
        public Task<IReadOnlyDictionary<ulong, GetPublishedFileDetailsResult>> GetPublishedFileDetailsAsync(
            IEnumerable<ulong> publishedFileIds, IProxyLease lease, bool includeChildren, CancellationToken cancellationToken,
            WorkshopProgressLogHandler? onLog = null)
        {
            var ids = publishedFileIds.ToArray();
            calls.Add("anon:" + string.Join(",", ids));
            onLog?.Invoke(WorkshopProgressLogKind.QueryingSteam3Items, ids.Length);
            return Task.FromResult<IReadOnlyDictionary<ulong, GetPublishedFileDetailsResult>>(ids.ToDictionary(id => id, id =>
            {
                if (restricted && id == 8) return new GetPublishedFileDetailsResult(null, GetPublishedFileDetailsResultStatus.Failed,
                    failureKind: WorkshopMetadataFailureKind.AccessRestricted);
                var children = id == 1 ? new ulong[] { 2, 3, 4, 5, 6, 7, 8 } : [];
                return new GetPublishedFileDetailsResult(new()
                {
                    HasGameId = true, FileUrl = "https://cdn.steamusercontent.com/mod.vpk", TimeUpdated = 100,
                    FileSize = 123, ChildCount = id == 8 ? null : children.Length, ChildIds = children
                }, GetPublishedFileDetailsResultStatus.Succeeded);
            }));
        }

        public Task<SteamAnonymousTestResult> TestConnectionAsync(IProxyGenerationProvider routes, CancellationToken token)
            => throw new NotSupportedException();
        public void Dispose() { }
    }

    private sealed class LayerHttp(List<string> calls) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.Host == "steamworkshopdownloader.io")
            {
                calls.Add("third");
                return new() { Content = new StringContent("[]") };
            }
            Assert.Contains(Fixtures.LegacyFragment, request.RequestUri.AbsoluteUri);
            string body = await request.Content!.ReadAsStringAsync(token);
            var ids = Regex.Matches(body, @"\]=(\d+)").Select(m => m.Groups[1].Value).ToArray();
            calls.Add("public:" + string.Join(",", ids));
            return new() { Content = new StringContent(ids.Contains("8")
                ? Fixtures.DetailsJson("""
                  "publishedfileid":8,"result":1,"consumer_appid":550,"file_url":"https://cdn.steamusercontent.com/mod.vpk","time_updated":100,"file_size":123,"num_children":0
                  """) : """{"response":{"publishedfiledetails":[]}}""") };
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task AffinityOnlyCompletesPendingIdsAndNeverOverridesThirdPartyFirst(bool thirdFirst, bool restricted)
    {
        List<string> calls = [];
        using var routes = new ProxyGenerationProvider(new(ProxyMode.Direct, null), "Tests/1");
        using var lease = routes.Acquire();
        using var anonymous = new LayerClient(calls, restricted);
        using var http = new HttpClient(new LayerHttp(calls));
        var options = new WorkshopMetadataQueryOptions(true, thirdFirst, thirdFirst
            ? WorkshopMetadataSourcePriority.ThirdPartyFirst : WorkshopMetadataSourcePriority.OfficialThenAnonymousThenThirdParty,
            anonymous, lease);
        var recorder = new Recorder();
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            calls.Clear();
            var result = await WorkshopDependencies.ResolveAsync(1, http, null, default, progress: recorder,
                attemptId: attempt, metadataOptions: options);
            Assert.Equal(8, result.Items.Count);
            Assert.Equal(restricted, result.Incomplete);
            if (thirdFirst)
                Assert.Equal(["third", "public:1", "anon:1", "third", "public:2,3,4,5,6,7,8", "anon:2,3,4,5,6,7"], calls);
            else if (restricted)
            {
                Assert.Equal(["public:1", "anon:1", "anon:2,3,4,5,6,7,8"], calls);
                Assert.False(result.Items[^1].CanAdd);
            }
            else
                Assert.Equal(["public:1", "anon:1", "anon:2,3,4,5,6,7,8", "public:8"], calls);
            var end = recorder.Events[^1];
            Assert.Equal(1, end.CurrentDepth);
            Assert.Equal(7, end.CurrentBatchSize);
            Assert.Equal(thirdFirst, end.FrozenConfig!.UseThirdParty);
            Assert.All(end.ProviderEvents!, e => Assert.Equal(attempt, e.AttemptId));
            if (!thirdFirst)
            {
                var layer = end.ProviderEvents!.Single(e => e.Depth == 1 && e.Stage == Stage.QueryingSteamAnonymous);
                Assert.Equal(WorkshopProviderOutcomeKind.Partial, layer.Outcome);
                Assert.Equal(6, layer.CompletedCount);
                Assert.Equal(restricted ? 1 : 0, layer.RestrictedCount);
                Assert.Equal(restricted ? 0 : 1, layer.PartialCount);
                Assert.DoesNotContain(end.ProviderEvents!, e => e.Stage == Stage.QueryingThirdParty && e.RequestedCount != 0);
            }
        }
    }

    private static async Task<Recorder> Run(Graph graph)
    {
        using var client = new HttpClient(graph);
        var recorder = new Recorder();
        await WorkshopDependencies.ResolveAsync(1, client, "1234567890ABCDEF1234567890ABCDEF", default, progress: recorder);
        Assert.Equal(graph.Queries.Count, graph.Queries.Distinct().Count());
        long sequence = 0;
        foreach (var s in recorder.Events)
        {
            Assert.True(s.Sequence > sequence);
            sequence = s.Sequence;
            Assert.Equal(s.DiscoveredCount, s.WaitingCount + s.ActiveCount + s.ProcessedCount);
            Assert.Equal(s.DiscoveredCount, s.Nodes.Select(n => n.Id).Distinct().Count());
        }
        Assert.Equal(Stage.Finalizing, recorder.Events[^2].Stage);
        Assert.True(recorder.Events[^1].IsCompleted);
        return recorder;
    }

    [Fact]
    public void LogsAreBoundedSanitizedAndIsolatedByAttempt()
    {
        var session = Guid.NewGuid();
        var recorder = new Recorder();
        var first = new DependencyReporter(1, session, 1, recorder);
        for (int i = 1; i <= 125; i++)
            first.AppendLog(WorkshopProgressLogKind.QueryingSteam3Items, i,
                "https://proxy:password@127.0.0.1:8080/key?api=secret exception");
        var snapshot = recorder.Events[^1];
        Assert.Equal(125, recorder.Events.Count);
        Assert.Equal(25, snapshot.DroppedLogCount);
        Assert.Equal(Enumerable.Range(26, 100), snapshot.Logs!.Select(l => l.Count));
        Assert.All(snapshot.Logs!, entry =>
        {
            Assert.Equal(entry.Count, entry.Id);
            Assert.Null(entry.Code);
        });
        Assert.Single(recorder.Events[0].Logs!);
        first.AppendLog(WorkshopProgressLogKind.AnonymousLogonFailed, code: "not safe: host.example");
        Assert.Null(recorder.Events[^1].Logs![^1].Code);
        first.AppendLog(WorkshopProgressLogKind.AnonymousLogonFailed, code: "Fail");
        Assert.Equal("Fail", recorder.Events[^1].Logs![^1].Code);
        first.Switch(Stage.Cancelled);
        var second = new DependencyReporter(1, session, 2, recorder);
        second.AppendLog(WorkshopProgressLogKind.ReusingSteam3Session);
        first.AppendLog(WorkshopProgressLogKind.Steam3Disconnected);
        Assert.Equal(2, recorder.Events[^1].AttemptId);
        Assert.Equal(1, Assert.Single(recorder.Events[^1].Logs!).Id);
        Assert.Equal(0, recorder.Events[^1].DroppedLogCount);
    }

    [Fact]
    public void StreamingLogsSurviveCoalescingAndResetOnRetry()
    {
        var session = Guid.NewGuid();
        var posts = new Queue<Action>();
        using var model = new ProgressModel(session, post: posts.Enqueue);
        model.BeginAttempt(1);
        var reporter = new DependencyReporter(1, session, 1, model);
        reporter.AppendLog(WorkshopProgressLogKind.ConnectingSteam3);
        Assert.Single(posts);
        reporter.AppendLog(WorkshopProgressLogKind.AnonymousLogonFailed);
        reporter.AppendLog(WorkshopProgressLogKind.AnonymousLogonFailed, code: "Fail");
        posts.Dequeue()();
        Assert.Equal([Texts.DiscoveryLogConnectingSteam3, Texts.DiscoveryLogAnonymousLogonFailedGeneric,
            string.Format(Texts.DiscoveryLogAnonymousLogonFailed, "Fail")], model.LogLines);
        for (int i = 1; i <= 120; i++)
        {
            reporter.AppendLog(WorkshopProgressLogKind.QueryingSteam3Items, i);
            if (i % 40 == 0) model.Flush();
        }
        Assert.Equal(Enumerable.Range(21, 100).Select(i => string.Format(Texts.DiscoveryLogQueryingSteam3Items, i)), model.LogLines);
        Assert.True(model.HasDroppedLogs);
        Assert.Equal(23, model.DroppedLogCount);
        Assert.Contains("23", model.DroppedLogsText);
        model.BeginAttempt(2);
        reporter.AppendLog(WorkshopProgressLogKind.Steam3Disconnected);
        while (posts.TryDequeue(out var flush)) flush();
        Assert.False(model.HasLogs);
        Assert.False(model.HasDroppedLogs);
        new DependencyReporter(1, session, 2, model).AppendLog(WorkshopProgressLogKind.ReusingSteam3Session);
        model.Flush();
        Assert.Equal(Texts.DiscoveryLogReusingSteam3Session, Assert.Single(model.LogLines));
    }

    [Fact]
    public void StageConnectorsSweepInactiveStepsWithoutMaskingFailuresOrReentry()
    {
        var session = Guid.NewGuid();
        using var model = new ProgressModel(session, post: _ => { });
        model.BeginAttempt(1);
        var reporter = new DependencyReporter(1, session, 1, model);
        reporter.Switch(Stage.Starting);
        reporter.Switch(Stage.QueryingSteamApiPublic);
        model.Flush();
        Assert.True(model.Stages[3].IsWaitingInactive);
        reporter.MarkStageFailed(Stage.QueryingSteamApiPublic);
        reporter.Switch(Stage.ReadingWorkshopPage);
        model.Flush();
        Assert.True(model.Stages[2].IsFailed);
        Assert.False(model.Stages[2].IsCompleted);
        Assert.True(model.Stages[1].IsNotConfigured);
        Assert.True(model.Stages[3].IsDisabled);
        foreach (int i in new[] { 1, 3, 4 })
        {
            Assert.True(model.Stages[i].IsSweptInactive);
            Assert.False(model.Stages[i].IsCompleted);
        }
        Assert.All(model.Stages.Skip(1), step => Assert.True(step.IsLeftConnectorFilled));
        Assert.All(model.Stages.SkipLast(1), step => Assert.True(step.IsRightConnectorFilled));
        reporter.Switch(Stage.QueryingSteamApiPublic);
        model.Flush();
        Assert.True(model.Stages[2].IsActive);
        Assert.False(model.Stages[2].IsRightConnectorFilled);
        reporter.Switch(Stage.Completed);
        model.Flush();
        Assert.True(model.Stages[2].IsFailed);
        Assert.True(model.Stages[4].IsRightConnectorFilled);
        model.BeginAttempt(2);
        var next = new DependencyReporter(1, session, 2, model);
        next.Switch(Stage.ReadingWorkshopPage);
        model.Flush();
        Assert.True(model.Stages[2].IsSkipped && model.Stages[2].IsSweptInactive);
        Assert.False(model.Stages[2].IsCompleted);
    }

    [Fact]
    public async Task ExpansionOverridesSurviveNewNodesUntilRetry()
    {
        var events = (await Run(new Graph(id => id < 5 ? [id + 1] : []))).Events;
        var end = events[^1];
        using var model = new ProgressModel(end.SessionId, post: _ => { });
        model.BeginAttempt(1);
        model.Report(events.First(s => s.DiscoveredCount == 3));
        model.Flush();
        Assert.Equal(2, model.Rows.Count);
        model.Rows[1].IsExpanded = true;
        model.Report(end);
        model.Flush();
        Assert.Equal(5, model.Snapshot!.DiscoveredCount);
        Assert.Equal(3, model.Rows.Count);
        Assert.False(model.Rows[2].IsExpanded);
        model.Rows[0].IsExpanded = false;
        Assert.Single(model.Rows);
        model.Rows[0].IsExpanded = true;
        Assert.True(model.Rows[1].IsExpanded);
        model.BeginAttempt(2);
        model.Report(end with { AttemptId = 2 });
        model.Flush();
        Assert.True(model.Rows[0].IsExpanded);
        Assert.False(model.Rows[1].IsExpanded);
        Assert.Equal(2, model.Rows.Count);
    }

    [Fact]
    public void DiagnosticsStaySanitizedAndFrozenThroughRetryRecoveryAndCancellation()
    {
        var session = Guid.NewGuid();
        using var model = new ProgressModel(session, post: _ => { });
        model.BeginAttempt(1);
        var reporter = new DependencyReporter(1, session, 1, model)
        {
            FrozenConfig = new(WorkshopMetadataSourcePriority.ThirdPartyFirst, false, true, true)
        };
        reporter.BeginBatch(1, 10);
        reporter.Switch(Stage.QueryingThirdParty);
        reporter.Provider(new(0, session, 1, Stage.QueryingThirdParty, 1, 2, WorkshopProviderOutcomeKind.Failed,
            WorkshopProviderSkipReason.None, 10, 0, 0, 10, 0, 0, [1], 20, NetworkError.Service, HttpStatusCode.BadGateway,
            "https://proxy:password@127.0.0.1/api?key=secret", 1, Stage.QueryingSteamAnonymous, true));
        reporter.Switch(Stage.WaitingRetry);
        model.Flush();
        Assert.True(model.Stages[1].IsActive);
        Assert.Equal(Stage.QueryingThirdParty, model.Snapshot!.RetrySourceStage);
        Assert.Contains("502", model.Diagnostics);
        Assert.DoesNotContain("secret", model.Diagnostics);
        Assert.DoesNotContain("127.0.0.1", model.Diagnostics);
        reporter.Provider(new(0, session, 1, Stage.QueryingThirdParty, 1, 3, WorkshopProviderOutcomeKind.Succeeded,
            WorkshopProviderSkipReason.None, 10, 10, 0, 0, 0, 0, [1], 31));
        reporter.Switch(Stage.QueryingSteamApiPublic);
        reporter.Provider(new(0, session, 1, Stage.QueryingSteamApiPublic, 1, 3, WorkshopProviderOutcomeKind.Partial,
            WorkshopProviderSkipReason.None, 10, 8, 0, 0, 2, 0, [1], 30));
        reporter.Switch(Stage.Completed);
        model.Flush();
        Assert.Equal(Gui::FireAxe.ViewModels.WorkshopDependencyStageStepState.Recovered, model.Stages[1].State);
        Assert.Equal(2, model.Stages[1].History.Count);
        Assert.Contains("8/10", model.Stages[3].StateLabel);
        Assert.True(model.Stages[^1].IsSweptInactive);
        Assert.True(model.Stages[4].IsSkipped);
        Assert.Equal(3, model.LogLines.Count);
        model.BeginAttempt(2);
        var next = new DependencyReporter(1, session, 2, model);
        next.Switch(Stage.QueryingSteamApiPublic);
        next.Switch(Stage.Cancelled);
        model.Flush();
        Assert.False(model.Stages[^1].IsPassed);
        Assert.True(model.Stages[^1].IsPending);
        Assert.Empty(model.Diagnostics);
    }

    [Fact]
    public async Task OnlyAttemptedFailuresAreRecordedAcrossFallback()
    {
        using var client = new HttpClient(new StubHttpMessageHandler()
            .MapThrow(Fixtures.GetDetailsFragment).MapThrow(Fixtures.LegacyFragment)
            .MapThrow("steamworkshopdownloader.io")
            .Map(Fixtures.PageFragment, HttpStatusCode.OK, "<html></html>"));
        using var routes = new ProxyGenerationProvider(new(ProxyMode.Direct, null), "Tests/1");
        using var lease = routes.Acquire();
        using var anonymous = new SteamKitAnonymousMetadataSource((_, _, _, _) => throw new NetworkFailure(NetworkError.Timeout));
        var recorder = new Recorder();
        await WorkshopDependencies.ResolveAsync(1, client, "stage-test", default, progress: recorder,
            metadataOptions: new(true, true, AnonymousClient: anonymous, Lease: lease));
        Assert.Equal([Stage.QueryingSteamApiKey, Stage.QueryingSteamApiPublic, Stage.QueryingSteamAnonymous,
            Stage.QueryingThirdParty, Stage.ReadingWorkshopPage], recorder.Events[^1].FailedStages);
    }

    [Fact]
    public async Task RootCompletionAlreadyIncludesNewChildren()
    {
        using var graph = new Graph(id => id == 1 ? [2, 3, 4, 5, 6, 7, 8] : []);
        var recorder = await Run(graph);
        var first = recorder.Events.First(s => s.ProcessedCount > 0);
        Assert.Equal(8, first.DiscoveredCount);
        Assert.Equal(7, first.Nodes.Single(n => n.Id == 1).ChildIds.Count);
        Assert.All(first.Nodes.Where(n => n.Id != 1), n => Assert.Contains(1UL, n.ParentIds));
    }

    [Fact]
    public async Task SharedAndCyclicEdgesKeepOneQueryAndStableRows()
    {
        var recorder = await Run(new Graph(id => id switch { 1 => [2, 3], 2 or 3 => [4], 4 => [1], _ => [] }));
        var end = recorder.Events[^1];
        Assert.Equal(4, end.ResolvedCount);
        Assert.Equal(new ulong[] { 2, 3 }, end.Nodes.Single(n => n.Id == 4).ParentIds);
        Assert.Contains(recorder.Events, s => s.DiscoveredCount == 3 && s.WaitingCount == 2);
        using var model = new ProgressModel(end.SessionId, post: _ => { });
        model.BeginAttempt(1);
        model.Report(recorder.Events[^2]);
        model.Flush();
        var branch = model.Rows[1];
        Assert.True(model.Rows[0].IsExpanded);
        Assert.False(branch.IsExpanded);
        model.Rows[2].IsExpanded = true;
        branch.IsExpanded = true;
        var nested = model.Rows.Single(r => r.Id == 4 && !r.IsReference);
        Assert.False(nested.IsExpanded);
        nested.IsExpanded = true;
        Assert.Single(model.Rows, r => r.IsShared && r.Id == 4);
        Assert.Single(model.Rows, r => r.IsCycle && r.Id == 1);
        Assert.False(model.Rows[0].ShowGuide);
        Assert.Equal(2, model.Rows[0].ChildCount);
        Assert.True(branch.ShowGuide);
        Assert.Equal(22d, branch.IndentMargin.Left);
        Assert.True(branch.IsResolved);
        Assert.All(model.Rows.Where(r => r.IsReference), r => Assert.True(r.IsMuted));
        branch.IsExpanded = false;
        model.Report(end);
        model.Flush();
        Assert.Same(branch, model.Rows[1]);
        Assert.False(branch.IsExpanded);
        Assert.DoesNotContain(model.Rows, r => r.IsCycle);
        branch.IsExpanded = true;
        Assert.True(branch.IsExpanded);
        Assert.Equal(6, model.Rows.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TruncationMarksParentAndRendersNotice(bool deep)
    {
        var recorder = await Run(new Graph(id => deep ? [id + 1] :
            id == 1 ? Enumerable.Range(2, 101).Select(i => (ulong)i).ToArray() : []));
        var end = recorder.Events[^1];
        Assert.True(end.Truncated);
        Assert.Equal(deep ? 6 : 100, end.DiscoveredCount);
        Assert.Single(end.Nodes, n => n.HasTruncatedChildren);
        using var model = new ProgressModel(end.SessionId, post: action => action());
        model.BeginAttempt(1);
        model.Report(end);
        if (deep)
            while (model.Rows.Last().HasChildren) model.Rows.Last().IsExpanded = true;
        var notice = Assert.Single(model.Rows, r => r.IsNotice);
        Assert.True(notice.IsBlocked);
        Assert.True(notice.ShowWarning);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, State.Unverified)]
    [InlineData(HttpStatusCode.NotFound, State.Unavailable)]
    public async Task RealFallbackStagesAndOnePageProbe(HttpStatusCode status, State expected)
    {
        var handler = new StubHttpMessageHandler()
            .Map(Fixtures.LegacyFragment, HttpStatusCode.OK, Fixtures.Result9)
            .Map(Fixtures.PageFragment, status, "")
            .Map("https://", HttpStatusCode.OK, "[]");
        using var client = new HttpClient(handler);
        var recorder = new Recorder();
        await WorkshopDependencies.ResolveAsync(1, client, null, default, true, recorder);
        Assert.Equal(1, handler.Hits(Fixtures.PageFragment));
        Assert.Equal(new[] { Stage.Starting, Stage.QueryingThirdParty, Stage.QueryingSteamApiPublic,
            Stage.ReadingWorkshopPage, Stage.Finalizing, Stage.Completed }, recorder.Events.Select(s => s.Stage).Distinct());
        var node = Assert.Single(recorder.Events[^1].Nodes);
        Assert.Equal(expected, node.State);
        Assert.Equal(status, node.FailureStatus);
        if (expected == State.Unverified)
        {
            Assert.Equal(NetworkError.Service, node.FailureReason);
        }
    }

    [Fact]
    public async Task CredentialGuardDoesNotAnnounceSkippedThirdParty()
    {
        var handler = new StubHttpMessageHandler()
            .Map(Fixtures.LegacyFragment, HttpStatusCode.OK, Fixtures.LegacyOk)
            .Map(Fixtures.PageFragment, HttpStatusCode.OK, "<html></html>");
        using var client = new HttpClient(handler);
        client.DefaultRequestHeaders.Add("Cookie", "test=1");
        var recorder = new Recorder();
        await WorkshopDependencies.ResolveAsync(1, client, null, default, true, recorder);
        Assert.DoesNotContain(recorder.Events, s => s.Stage is Stage.QueryingSteamAnonymous or Stage.QueryingThirdParty);
        Assert.Equal([Stage.ReadingWorkshopPage], recorder.Events[^1].FailedStages);
        Assert.Contains(recorder.Events, s => s.Stage is Stage.QueryingSteamApiPublic or Stage.QueryingSteamApiKey);
    }

    [Fact]
    public async Task CancellationPreservesFinishedItems()
    {
        using var cancel = new CancellationTokenSource();
        using var client = new HttpClient(new Graph(id => id == 1 ? [2, 3] : []));
        var recorder = new Recorder(s => { if (s.WaitingCount == 2) cancel.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WorkshopDependencies.ResolveAsync(
            1, client, "1234567890ABCDEF1234567890ABCDEF", cancel.Token, progress: recorder));
        var end = recorder.Events[^1];
        Assert.True(end.IsCancelled);
        Assert.Equal(2, end.CancelledCount);
        Assert.Equal(1, end.ResolvedCount);
        Assert.Equal(0, end.ActiveCount + end.WaitingCount);
    }

    [Fact]
    public async Task LargeBurstCoalescesAndRetryRejectsStaleUpdates()
    {
        var recorder = await Run(new Graph(id => id == 1 ?
            Enumerable.Range(2, 90).Select(i => (ulong)i).ToArray() : id == 92 ? [1] : [92]));
        var end = recorder.Events[^1];
        int posts = 0;
        using var model = new ProgressModel(end.SessionId, post: _ => Interlocked.Increment(ref posts));
        model.BeginAttempt(1);
        foreach (var s in recorder.Events) model.Report(s);
        Assert.InRange(posts, 1, 2);
        model.Flush();
        Assert.Equal(92, model.Snapshot!.DiscoveredCount);
        foreach (var row in model.Rows.Skip(1).ToArray()) row.IsExpanded = true;
        model.Rows.Single(r => r.Id == 92 && !r.IsReference).IsExpanded = true;
        Assert.Equal(89, model.Rows.Count(r => r.IsShared));
        Assert.Single(model.Rows, r => r.IsCycle);
        model.BeginAttempt(2);
        var current = recorder.Events[1] with { AttemptId = 2 };
        model.Report(current);
        model.Report(end);
        model.Report(end with { SessionId = Guid.NewGuid(), AttemptId = 2 });
        model.Report(recorder.Events[0] with { AttemptId = 2 });
        model.Flush();
        Assert.Same(current, model.Snapshot);
        Assert.True(Assert.Single(model.Rows).IsActive);
        Assert.Equal(6, model.Stages.Count);
        Assert.Equal(Gui::FireAxe.ViewModels.WorkshopDependencyStageStepState.Active,
            model.Stages.Single(s => s.Stage == current.Stage).State);
        Assert.True(model.ShowIndeterminateProgress);
        Assert.InRange(model.ProcessedRatio, 0d, 1d);
        Assert.InRange(model.ActiveEndRatio, model.ProcessedRatio, 1d);
    }

    [Fact]
    public async Task StagePipelineMarksUnvisitedOptionalStagesAsSkippedOnCompletion()
    {
        var recorder = await Run(new Graph(id => id == 1 ? [2] : []));
        using var model = new ProgressModel(recorder.Events[^1].SessionId, post: action => action());
        model.BeginAttempt(1);
        foreach (var s in recorder.Events) model.Report(s);
        model.Flush();
        Assert.Equal(Gui::FireAxe.ViewModels.WorkshopDependencyStageStepState.Completed,
            model.Stages.Single(s => s.Stage == Stage.Starting).State);
        Assert.Equal(Gui::FireAxe.ViewModels.WorkshopDependencyStageStepState.Completed,
            model.Stages.Single(s => s.Stage == Stage.QueryingSteamApiKey).State);
        Assert.Equal(Gui::FireAxe.ViewModels.WorkshopDependencyStageStepState.Skipped,
            model.Stages.Single(s => s.Stage == Stage.QueryingSteamApiPublic).State);
        Assert.Equal(Gui::FireAxe.ViewModels.WorkshopDependencyStageStepState.Disabled,
            model.Stages.Single(s => s.Stage == Stage.QueryingSteamAnonymous).State);
        Assert.Equal(Gui::FireAxe.ViewModels.WorkshopDependencyStageStepState.Disabled,
            model.Stages.Single(s => s.Stage == Stage.QueryingThirdParty).State);
        Assert.Equal(Gui::FireAxe.ViewModels.WorkshopDependencyStageStepState.Skipped,
            model.Stages.Single(s => s.Stage == Stage.ReadingWorkshopPage).State);
        Assert.False(model.ShowIndeterminateProgress);
        Assert.Equal(1d, model.ProcessedRatio);
        Assert.Equal(1d, model.ActiveEndRatio);
    }

    [Fact]
    public void StagePipelineFollowsPriorityAndMarksUnconfiguredApiKey()
    {
        using var temp = new TempDirectory();
        var root = new AddonRoot
        {
            DirectoryPath = temp.Path,
            GamePath = "",
            TaskScheduler = TaskScheduler.Default,
            DownloadService = new FakeDownloadService(),
            WorkshopMetadataSourcePriority = WorkshopMetadataSourcePriority.ThirdPartyFirst
        };
        using var model = new ProgressModel(Guid.NewGuid(), root, post: action => action());
        model.BeginAttempt(1);
        Assert.Equal(
            [Stage.Starting, Stage.QueryingThirdParty, Stage.QueryingSteamApiKey,
                Stage.QueryingSteamApiPublic, Stage.QueryingSteamAnonymous, Stage.ReadingWorkshopPage],
            model.Stages.Select(s => s.Stage).ToArray());
        Assert.Equal(Gui::FireAxe.ViewModels.WorkshopDependencyStageStepState.NotConfigured,
            model.Stages.Single(s => s.Stage == Stage.QueryingSteamApiKey).State);
        Assert.Equal(Gui::FireAxe.ViewModels.WorkshopDependencyStageStepState.Disabled,
            model.Stages.Single(s => s.Stage == Stage.QueryingSteamAnonymous).State);
        Assert.Equal(Gui::FireAxe.ViewModels.WorkshopDependencyStageStepState.Disabled,
            model.Stages.Single(s => s.Stage == Stage.QueryingThirdParty).State);

        var detailSnapshot = new WorkshopDependencyProgressSnapshot(
            Guid.Empty, 1, 1, 1, Stage.QueryingSteamAnonymous, "Connected to Steam3",
            true, false, false, false,
            [new(1, State.Querying, null, null, false, false, null, null, 0, [], [], false)]);
        Assert.Equal("Connected to Steam3", detailSnapshot.StageDetail);
    }

    private sealed class BranchAnonClient(List<string> calls) : ISteamAnonymousWorkshopMetadataClient
    {
        public Task<IReadOnlyDictionary<ulong, GetPublishedFileDetailsResult>> GetPublishedFileDetailsAsync(
            IEnumerable<ulong> publishedFileIds, IProxyLease lease, bool includeChildren, CancellationToken cancellationToken,
            WorkshopProgressLogHandler? onLog = null)
        {
            var ids = publishedFileIds.ToArray();
            calls.Add("anon:" + string.Join(",", ids));
            return Task.FromResult<IReadOnlyDictionary<ulong, GetPublishedFileDetailsResult>>(ids.ToDictionary(id => id, id =>
            {
                if (id == 2)
                    return new GetPublishedFileDetailsResult(new()
                    {
                        HasGameId = true, FileUrl = "https://cdn.steamusercontent.com/2.vpk", TimeUpdated = 100,
                        FileSize = 123, ChildCount = 1, ChildIds = [4UL]
                    }, GetPublishedFileDetailsResultStatus.Succeeded);
                if (id == 4)
                    return new GetPublishedFileDetailsResult(new()
                    {
                        HasGameId = true, FileUrl = "https://cdn.steamusercontent.com/4.vpk", TimeUpdated = 100,
                        FileSize = 123, ChildCount = 0, ChildIds = []
                    }, GetPublishedFileDetailsResultStatus.Succeeded);
                return new GetPublishedFileDetailsResult(null, GetPublishedFileDetailsResultStatus.Failed);
            }));
        }

        public Task<SteamAnonymousTestResult> TestConnectionAsync(IProxyGenerationProvider routes, CancellationToken token)
            => throw new NotSupportedException();
        public void Dispose() { }
    }

    private sealed class BranchHttp(List<string> calls) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.Host == "steamcommunity.com")
            {
                calls.Add("page:" + request.RequestUri.Query);
                string html = request.RequestUri.Query.Contains("id=3", StringComparison.Ordinal)
                    ? """<div class="requiredItemsContainer" id="RequiredItems"><a href="https://steamcommunity.com/workshop/filedetails/?id=5">Child 5</a></div>"""
                    : "<html></html>";
                return new(HttpStatusCode.OK) { Content = new StringContent(html) };
            }
            string body = await request.Content!.ReadAsStringAsync(token);
            var ids = Regex.Matches(body, @"\]=(\d+)").Select(m => m.Groups[1].Value).ToArray();
            calls.Add("public:" + string.Join(",", ids));
            var list = ids.Select(id => id switch
            {
                "1" => """{"publishedfileid":"1","result":1,"consumer_app_id":550,"file_url":"https://cdn.steamusercontent.com/1.vpk","time_updated":100,"file_size":10,"num_children":2,"children":[{"publishedfileid":"2"},{"publishedfileid":"3"}]}""",
                "3" => """{"publishedfileid":"3","result":1,"consumer_app_id":550,"file_url":"https://cdn.steamusercontent.com/3.vpk","time_updated":100,"file_size":10}""",
                "5" => """{"publishedfileid":"5","result":1,"consumer_app_id":550,"file_url":"https://cdn.steamusercontent.com/5.vpk","time_updated":100,"file_size":10,"num_children":0}""",
                _ => $$"""{"publishedfileid":"{{id}}","result":2}"""
            });
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"response\":{\"publishedfiledetails\":[" + string.Join(",", list) + "]}}")
            };
        }
    }

    [Fact]
    public async Task BranchScopedAnonymousAffinityDoesNotLeakToPageDiscoveredBranches()
    {
        List<string> calls = [];
        using var routes = new ProxyGenerationProvider(new(ProxyMode.Direct, null), "Tests/1");
        using var lease = routes.Acquire();
        using var anonymous = new BranchAnonClient(calls);
        using var http = new HttpClient(new BranchHttp(calls));
        var options = new WorkshopMetadataQueryOptions(true, false,
            WorkshopMetadataSourcePriority.OfficialThenAnonymousThenThirdParty, anonymous, lease);
        var result = await WorkshopDependencies.ResolveAsync(1, http, null, default, metadataOptions: options);
        Assert.Equal(5, result.Items.Count);
        int idxAnon4 = calls.IndexOf("anon:4");
        int idxPublic4 = calls.IndexOf("public:4");
        int idxPublic5 = calls.IndexOf("public:5");
        Assert.True(idxAnon4 >= 0 && (idxPublic4 < 0 || idxAnon4 < idxPublic4));
        Assert.True(idxPublic5 >= 0);
        Assert.DoesNotContain("anon:5", calls);
    }

    [Fact]
    public async Task ProbeAndParseEmitSingleCorrelatedPageEventAndDetailsShowAffectedIds()
    {
        string html = """<div class="workshopItemTitle">Probe Title</div><div class="requiredItemsContainer" id="RequiredItems"><a href="https://steamcommunity.com/workshop/filedetails/?id=2">Child 2</a></div>""";
        var handler = new StubHttpMessageHandler()
            .Map(Fixtures.LegacyFragment, HttpStatusCode.OK, Fixtures.Result9)
            .Map(Fixtures.PageFragment, HttpStatusCode.OK, html);
        using var http = new HttpClient(handler);
        var recorder = new Recorder();
        await WorkshopDependencies.ResolveAsync(1, http, null, default, progress: recorder);
        var pageEvents = recorder.Events[^1].ProviderEvents!.Where(e => e.Stage == Stage.ReadingWorkshopPage).ToArray();
        var rootPageEvent = Assert.Single(pageEvents, e => e.AffectedIds.Contains(1UL));
        Assert.Equal(WorkshopProviderOutcomeKind.Succeeded, rootPageEvent.Outcome);
        Assert.Single(pageEvents, e => e.AffectedIds.Contains(2UL));

        var detail = ProgressModel.EventDetails(new(1, Guid.NewGuid(), 1, Stage.QueryingSteamApiPublic, 1, 1,
            WorkshopProviderOutcomeKind.Failed, WorkshopProviderSkipReason.None, 8, 0, 0, 8, 0, 0,
            [10, 11, 12, 13, 14, 15, 16, 17], 42, NetworkError.RateLimited, HttpStatusCode.TooManyRequests,
            "ignored-secret-token", 600, Stage.ReadingWorkshopPage, false));
        Assert.Contains("IDs: 10, 11, 12, 13, 14, 15 (+2)", detail);
        Assert.DoesNotContain("ignored-secret-token", detail);
        Assert.Contains("600", detail);
    }
}
