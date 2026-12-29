extern alias Gui;

using System.Net;
using System.Reflection;
using Xunit;
using Settings = Gui::FireAxe.AppSettings;
using Coordinator = Gui::FireAxe.ViewModels.AutoPushCoordinator;
using Pause = Gui::FireAxe.ViewModels.AutoPushPause;
using Phase = Gui::FireAxe.ViewModels.AutoPushPhase;
using Gate = Gui::FireAxe.ViewModels.DeploymentGate;
using Check = FireAxe.AddonRoot.AutoPushCheck;
using Plan = FireAxe.AddonRoot.AutoPushPlan;

namespace FireAxe.Core.Tests;

[Collection(AvaloniaGuiTestCollection.Name)]
public sealed class AutoPushTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly AddonRoot _root;
    private readonly IDisposable _hold;
    private readonly StubHttpMessageHandler _network = new StubHttpMessageHandler().Map("", HttpStatusCode.NotFound, "");
    private readonly Gate _gate = new();
    private readonly TestClock _time = new();
    private readonly Backend _backend = new();
    private readonly Coordinator _auto;
    private readonly List<DeploymentReport> _results = [];
    private readonly List<Pause> _alerts = [];
    private readonly AddonImportQueue _imports;
    private readonly LocalVpkAddon _a, _b;
    private string Game => _root.GamePath;
    private string Dir => GamePathUtils.GetAddonsPath(Game);
    private string ListFile => GamePathUtils.GetAddonListPath(Game);
    private string Snapshot => PushSnapshot.FilePath(Game);
    private string Link(int index = 1) => Path.Join(Dir, $"fireaxe_link_{index:x}.vpk");

    public AutoPushTests()
    {
        _root = new()
        {
            DirectoryPath = Path.Join(_temp.Path, "mods"),
            GamePath = Path.Join(_temp.Path, "game"),
            TaskScheduler = TaskScheduler.Default,
            HttpClient = new HttpClient(_network),
            DownloadService = new FakeDownloadService()
        };
        _hold = _root.BlockAutoCheck();
        Directory.CreateDirectory(Dir);
        _imports = new(_root);
        _a = Add("Alpha");
        _b = Add("Beta");
        _auto = new(_gate, _backend, _time, action => action());
        _auto.Committed += (_, diff, _) => _results.Add(diff);
        _auto.Blocked += _alerts.Add;
    }

    public void Dispose()
    {
        _auto.Dispose();
        _hold.Dispose();
        _root.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _temp.Dispose();
    }

    private LocalVpkAddon Add(string name, AddonGroup? parent = null)
    {
        var item = AddonNode.Create<LocalVpkAddon>(_root, parent);
        item.Name = name;
        item.IsEnabled = false;
        Directory.CreateDirectory(Path.GetDirectoryName(item.FullFilePath)!);
        File.WriteAllBytes(item.FullFilePath, [1, 2, 3]);
        return item;
    }

    private Settings Load() => (Settings)Activator.CreateInstance(typeof(Settings),
        BindingFlags.NonPublic | BindingFlags.Instance, null, [_temp.Path, null], null)!;

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"AutoPushDebounceMilliseconds\":0}")]
    [InlineData("{\"AutoPushDebounceMilliseconds\":-230}")]
    [InlineData("{\"AutoPushDebounceMilliseconds\":199}")]
    [InlineData("{\"AutoPushDebounceMilliseconds\":5001}")]
    [InlineData("{\"AutoPushDebounceMilliseconds\":88888888888888888888888888}")]
    [InlineData("{\"AutoPushDebounceMilliseconds\":\"123\"}")]
    [InlineData("{\"AutoPushDebounceMilliseconds\":12.5}")]
    [InlineData("{\"AutoPushDebounceMilliseconds\":null}")]
    [InlineData("{\"AutoPushDebounceMilliseconds\":{},\"IsAutoPushEnabled\":\"true\"}")]
    public void DefaultsAndInvalidJsonAreSafe(string json)
    {
        File.WriteAllText(Path.Join(_temp.Path, Settings.SettingsFileName), json);
        using var settings = Load();
        Assert.False(settings.IsAutoPushEnabled);
        Assert.Equal(2000, settings.AutoPushDebounceMilliseconds);
        Assert.True(settings.ShowPushPreview);
        Assert.True(settings.CanSave);
        Assert.Empty(_results);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SettingsArePublishedOnlyAfterSuccessfulSave(bool preview)
    {
        using var settings = Load();
        Assert.False(settings.IsAutoPushEnabled);
        settings.ShowPushPreview = preview;
        var stale = settings.CaptureAsyncSaveAction()!;
        foreach (var ms in new[] { 200, 600, 2000, 5000 })
        {
            settings.SaveAutoPush(true, ms);
            await stale(CancellationToken.None);
            using var read = Load();
            Assert.True(read.IsAutoPushEnabled);
            Assert.Equal(ms, read.AutoPushDebounceMilliseconds);
            Assert.Equal(preview, read.ShowPushPreview);
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SaveAutoPush(false, 5001));
        using (settings.HoldManualDecision())
            Assert.Throws<InvalidOperationException>(() => settings.SaveAutoPush(false, 600));
        settings.SaveAutoPush(false, 5000);
        Assert.Equal(preview, settings.ShowPushPreview);
        using var locked = File.Open(settings.SettingsFilePath, FileMode.Open, FileAccess.Read, FileShare.None);
        if (OperatingSystem.IsWindows())
        {
            var failure = Record.Exception(() => settings.SaveAutoPush(true, 200));
            Assert.True(failure is IOException or UnauthorizedAccessException);
            Assert.False(settings.IsAutoPushEnabled);
            Assert.Equal(5000, settings.AutoPushDebounceMilliseconds);
        }
    }

    private Task<Check> Inspect(Check? before = null) =>
        _root.InspectAutoPushAsync(_root.CaptureAutoPushPlan(), before, CancellationToken.None);

    [Theory]
    [InlineData("dangling")]
    [InlineData("missing-list")]
    [InlineData("nonempty-first-install")]
    [InlineData("duplicate")]
    [InlineData("entry")]
    [InlineData("disabled")]
    [InlineData("malformed")]
    [InlineData("blank")]
    [InlineData("wrong-root")]
    [InlineData("locked")]
    [InlineData("journal")]
    [InlineData("bad-snapshot")]
    public async Task UnknownInstallationsAreNeverAcceptedAsEmpty(string fault)
    {
        const string valid = "\"AddonList\" { \"fireaxe_link_1.vpk\" \"1\" }";
        if (fault is "dangling" or "missing-list" or "duplicate" or "disabled")
            File.CreateSymbolicLink(Link(), fault == "dangling" ? Path.Join(_temp.Path, "gone") : _a.FullFilePath);
        if (fault == "duplicate") File.CreateSymbolicLink(Link(2), _a.FullFilePath);
        if (fault == "journal") File.WriteAllText(PushRecovery.JournalPath(Game), "unfinished");
        if (fault == "bad-snapshot") File.WriteAllText(Snapshot, "unknown");
        if (fault == "nonempty-first-install") File.WriteAllText(Path.Join(Dir, "manual.vpk"), "keep");
        if (fault is not ("missing-list" or "nonempty-first-install" or "journal" or "bad-snapshot"))
            File.WriteAllText(ListFile, fault switch
            {
                "disabled" => valid.Replace("\"1\"", "\"0\""),
                "duplicate" => valid.Replace("}", "\"fireaxe_link_2.vpk\" \"1\" }"),
                "malformed" => "\"AddonList\" {",
                "blank" => "",
                "wrong-root" => "\"something\" {}",
                _ => valid
            });
        var before = Inventory();
        using (fault == "locked" ? File.Open(ListFile, FileMode.Open, FileAccess.Read, FileShare.None) : null)
            await Assert.ThrowsAsync<AutoPushRefusedException>(() => Inspect());
        Assert.Equal(before, Inventory());
    }

    private string[] Inventory() => Directory.EnumerateFileSystemEntries(Game, "*", SearchOption.AllDirectories)
        .Where(p => !p.EndsWith(".json.lock", StringComparison.Ordinal)).Order().Select(path => path + "|" + (new FileInfo(path).LinkTarget ??
            (Directory.Exists(path) ? "" : Convert.ToBase64String(File.ReadAllBytes(path))))).ToArray();

    [Theory]
    [InlineData("list")]
    [InlineData("source")]
    [InlineData("missing")]
    [InlineData("generation")]
    [InlineData("link")]
    [InlineData("reserved-name")]
    [InlineData("snapshot")]
    [InlineData("journal")]
    public async Task UnderLockChangesRefuseBeforeStaging(string fault)
    {
        _a.IsEnabled = true;
        _root.Push();
        File.WriteAllText(Path.Join(Dir, "unmanaged.vpk"), "private");
        var baseline = await Inspect();
        _b.IsEnabled = true;
        var check = await Inspect(baseline);
        if (fault == "source")
        {
            var time = File.GetLastWriteTimeUtc(_b.FullFilePath);
            File.Move(_b.FullFilePath, _b.FullFilePath + ".previous");
            File.WriteAllBytes(_b.FullFilePath, [3, 2, 1]);
            if (OperatingSystem.IsWindows()) File.SetLastWriteTimeUtc(_b.FullFilePath, time);
        }
        if (fault == "missing") File.Move(_b.FullFilePath, _b.FullFilePath + ".moved");
        if (fault == "generation") _root.Push();
        if (fault == "reserved-name") File.WriteAllText(Link(2), "third-party file");
        if (fault == "snapshot") File.AppendAllText(Snapshot, " ");
        if (fault == "link")
        {
            File.Delete(Link());
            File.CreateSymbolicLink(Link(), _b.FullFilePath);
        }
        if (fault == "journal") File.WriteAllText(PushRecovery.JournalPath(Game), "foreign");
        var before = Inventory();
        Task<bool> Begin()
        {
            Assert.ThrowsAny<IOException>(() => PushRecovery.Acquire(Game));
            if (fault == "list")
            {
                File.AppendAllText(ListFile, "\n");
                before = Inventory();
            }
            return Task.FromResult(true);
        }
        int attempts = 0;
        await Assert.ThrowsAsync<AutoPushRefusedException>(() => _root.CommitAutoPushAsync(check, Begin,
            CancellationToken.None, (_, _) => attempts++, FileSystemUtils.AtomicWriteAllText));
        Assert.Equal(0, attempts);
        Assert.Equal(before, Inventory());
    }

    [Fact]
    public async Task AnyLinkFailureRestoresTheWholeBatchAndPriorSnapshot()
    {
        _a.IsEnabled = true;
        _root.Push();
        var baseline = await Inspect();
        var before = Inventory();
        _b.IsEnabled = true;
        var check = await Inspect(baseline);
        int attempts = 0;
        var ex = await Assert.ThrowsAsync<PushRollbackException>(() => _root.CommitAutoPushAsync(check,
            () => Task.FromResult(true), CancellationToken.None, (path, target) =>
            {
                if (++attempts == 2) throw new IOException("second link");
                File.CreateSymbolicLink(path, target);
            }, FileSystemUtils.AtomicWriteAllText));
        Assert.True(ex.Restored);
        Assert.Equal(2, attempts);
        Assert.Equal(before, Inventory());
        Assert.True(_b.IsEnabled);
    }

    private async Task Begin()
    {
        _auto.Attach(_root, _imports, true, 600);
        await Settle();
        Assert.Equal(Pause.None, _auto.Pause);
        Assert.True(_auto.Verified);
        Assert.Empty(_results);
    }

    private async Task Settle()
    {
        while (!_gate.Running.IsCompleted)
            await _gate.Running.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private void Toggle(AddonNode node) => Coordinator.Edit(_root, () => { node.IsEnabled = !node.IsEnabled; });

    private async Task Advance(int ms)
    {
        _time.Advance(ms);
        await Settle();
    }

    [Fact]
    public async Task DefaultDelayWaitsTwoSecondsFromLastEditAndCountsOnlyDeployedTargets()
    {
        using var settings = Load();
        _auto.Attach(_root, _imports, true, settings.AutoPushDebounceMilliseconds);
        await Settle();
        var totals = new List<(int, long, bool)>();
        _auto.Committed += (after, _, manual) => totals.Add((after.LinkedFileCount, after.TotalFileSize, manual));
        Toggle(_a);
        await Advance(600);
        Toggle(_b);
        await Advance(1999);
        Assert.Empty(totals);
        Assert.False(File.Exists(ListFile));
        await Advance(1);
        Assert.Equal((2, 6L, false), Assert.Single(totals));
        _auto.TogglePause();
        Toggle(_a);
        await _auto.PushNowAsync();
        Assert.Equal((1, 3L, true), totals.Last());
        int empty = 0;
        _auto.NothingToPush += () => empty++;
        await _auto.PushNowAsync();
        Assert.Equal(1, empty);
        Assert.Equal(2, _backend.Attempts);
        Assert.Equal(Pause.User, _auto.Pause);
        Assert.Empty(_alerts);
    }

    [Fact]
    public async Task RapidTogglesAndRecursiveChangesUseTheLastActionOnceWithoutWorkshopChecks()
    {
        var group = AddonNode.Create<AddonGroup>(_root);
        group.Name = "group";
        group.IsEnabled = false;
        var c = Add("Child", group);
        var workshop = AddonNode.Create<WorkshopVpkAddon>(_root);
        workshop.Name = "network-spy";
        workshop.IsEnabled = false;
        workshop.PublishedFileId = 123;
        await Begin();
        for (int i = 0; i < 10; i++)
        {
            Toggle(i % 2 == 0 ? _a : _b);
            await Advance(100);
        }
        var change = Coordinator.Edit(_root, () => RecursiveEnableChange.Apply(_root, [group, c], true, false));
        Assert.Equal(2, change.ChangedCount);
        await Advance(599);
        Assert.Equal(Phase.Debouncing, _auto.Phase);
        Assert.Equal(1, _backend.Inspections);
        Assert.False(File.Exists(Snapshot));
        await Advance(1);
        Assert.Equal(3, Assert.Single(_results).ToAdd);
        Assert.Equal(1, _backend.Attempts);
        Assert.Equal(_root.ComputeEffectivePushPlanSignature(), _root.TryComputeInstalledGamePushPlanSignature());
        Assert.Equal(2, Coordinator.Edit(_root, change.Undo));
        await Advance(600);
        Assert.Equal((0, 1, 2), (_results.Last().ToAdd, _results.Last().ToRemove, _results.Last().Unchanged));
        Assert.Equal(0, _network.Hits(""));
        Assert.Null(_root.CheckTask);
    }

    [Fact]
    public async Task NetZeroParentSuppressionAndDuplicateTargetsNeverWrite()
    {
        var group = AddonNode.Create<AddonGroup>(_root);
        group.Name = "disabled";
        group.IsEnabled = false;
        var child = Add("child", group);
        var alias = AddonNode.Create<RefAddonNode>(_root);
        alias.Name = "alias";
        alias.SourceAddonId = _a.Id;
        alias.IsEnabled = false;
        _a.IsEnabled = true;
        _root.Push();
        var before = Inventory();
        await Begin();
        Toggle(_b);
        Toggle(_b);
        Toggle(child);
        Toggle(alias);
        await Advance(10000);
        await _auto.PushNowAsync();
        Assert.Equal(before, Inventory());
        Assert.Empty(_results);
        Assert.Empty(_alerts);
        Assert.Equal(0, _backend.Attempts);
        Assert.Null(_time.LastCallback);
    }

    [Fact]
    public async Task DelayChangesRecalculateExistingDeadlineAndIgnoreOldCallbacks()
    {
        await Begin();
        _auto.Configure(true, 5000);
        Assert.Null(_time.LastCallback);
        Toggle(_a);
        var stale = _time.LastCallback!;
        await Advance(450);
        _auto.Configure(true, 600);
        stale();
        Assert.Equal(0, _backend.Attempts);
        await Advance(149);
        Assert.Empty(_results);
        await Advance(1);
        Assert.Single(_results);
        Toggle(_a);
        await Advance(350);
        _auto.Configure(true, 200);
        await Settle();
        Assert.Equal(2, _results.Count);
        Assert.Equal(1, _results.Last().ToRemove);
        Assert.Empty(Directory.GetFiles(Dir));
        Assert.NotNull(_root.TryGetLastPushSnapshot());
    }

    [Fact]
    public async Task PauseAllowsOnlyExplicitPendingWorkAndOneShotDoesNotResume()
    {
        await Begin();
        Toggle(_a);
        _auto.TogglePause();
        Toggle(_b);
        _auto.Configure(true, 200);
        await Advance(1000);
        Assert.Equal(Pause.User, _auto.Pause);
        Assert.Empty(_results);
        await Task.WhenAll(_auto.PushNowAsync(), _auto.PushNowAsync());
        Assert.Equal(2, Assert.Single(_results).ToAdd);
        Assert.Equal(Pause.User, _auto.Pause);
        Toggle(_b);
        await Advance(5000);
        Assert.Single(_results);
        _auto.TogglePause();
        await Settle();
        Assert.Equal(2, _results.Count);
        Assert.Equal(1, _results.Last().ToRemove);
        Assert.Equal(Pause.None, _auto.Pause);
        Assert.Equal(2, _backend.Attempts);
    }

    [Fact]
    public async Task UnrelatedEditDuringPauseRequiresManualConfirmation()
    {
        await Begin();
        _auto.TogglePause();
        Toggle(_a);
        _a.Priority += 1;
        _auto.Observe(_a, nameof(AddonNode.Priority));
        _auto.TogglePause();
        await Settle();
        await _auto.PushNowAsync();
        Assert.Equal(Pause.PendingChanges, _auto.Pause);
        Assert.Empty(_results);
        Assert.False(File.Exists(ListFile));
    }

    [Fact]
    public async Task MissingTargetNeedsExplicitResumeEvenAfterAppearingOnDisk()
    {
        File.Delete(_a.FullFilePath);
        await Begin();
        Toggle(_a);
        await Advance(600);
        Assert.Equal(Pause.MissingFiles, _auto.Pause);
        File.WriteAllBytes(_a.FullFilePath, [7, 9]);
        _auto.Observe(_a, nameof(AddonNode.FileSize));
        await Advance(5000);
        Assert.Empty(_results);
        Assert.True(_a.IsEnabled);
        _auto.TogglePause();
        await Settle();
        Assert.Equal(1, Assert.Single(_results).ToAdd);
        Assert.True(_auto.Verified);
    }

    [Fact]
    public async Task RestartOrRollbackNeverAuthorizesHistoricalDifferences()
    {
        await Begin();
        Toggle(_a);
        await Advance(600);
        Assert.NotNull(_root.TryGetLastPushSnapshot());
        _auto.Configure(false, 600);
        _root.RollbackPush();
        var before = Inventory();
        _auto.Configure(true, 600);
        await Settle();
        Assert.Equal(Pause.PendingChanges, _auto.Pause);
        Toggle(_b);
        await Advance(10000);
        await _auto.PushNowAsync();
        Assert.Equal(before, Inventory());
        Assert.Single(_results);
        Assert.Null(_root.TryGetLastPushSnapshot());
        _auto.Attach(_root, _imports, true, 600);
        await Settle();
        Assert.Equal(Pause.PendingChanges, _auto.Pause);
    }

    [Theory]
    [InlineData("permission")]
    [InlineData("io")]
    [InlineData("recovery")]
    [InlineData("restored")]
    public async Task FailureStopsAllUntilExplicitResume(string fault)
    {
        await Begin();
        _backend.Failure = fault switch
        {
            "permission" => new PushPermissionException(new UnauthorizedAccessException()),
            "recovery" => new PushRecoveryException("journal", new IOException()),
            "restored" => new PushRollbackException(true, new IOException()),
            _ => new IOException()
        };
        Toggle(_a);
        await Advance(600);
        Assert.True(_auto.Paused);
        Assert.False(_auto.Verified);
        Assert.Single(_alerts);
        if (fault == "permission") Assert.Equal(Pause.PermissionRequired, _auto.Pause);
        if (fault == "recovery") Assert.Equal(Pause.RecoveryRequired, _auto.Pause);
        if (fault == "restored") Assert.Equal(Pause.Restored, _auto.Pause);
        Toggle(_b);
        await Advance(10000);
        Assert.Equal(1, _backend.Attempts);
        Assert.Empty(_results);
        Assert.False(File.Exists(Snapshot));
        Assert.True(_a.IsEnabled && _b.IsEnabled);
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Theory]
    [InlineData("edit")]
    [InlineData("game")]
    [InlineData("leave")]
    [InlineData("off")]
    [InlineData("pause")]
    public async Task ObsoleteInspectionCannotCommit(string change)
    {
        await Begin();
        var entered = Signal();
        var release = Signal();
        _backend.DelayCheck = () => { entered.TrySetResult(); return release.Task; };
        Toggle(_a);
        _time.Advance(600);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var oldGame = Game;
        switch (change)
        {
            case "edit": Toggle(_b); break;
            case "leave": _auto.Leave(); break;
            case "game":
                _root.GamePath = Path.Join(_temp.Path, "game2");
                Directory.CreateDirectory(Dir);
                _auto.Attach(_root, _imports, true, 600);
                break;
            case "off": _auto.Configure(false, 600); break;
            case "pause": _auto.TogglePause(); break;
        }
        release.SetResult();
        await Settle();
        Assert.Empty(_results);
        Assert.False(File.Exists(GamePathUtils.GetAddonListPath(oldGame)));
        Assert.False(File.Exists(ListFile));
        await Advance(600);
        if (change == "edit") Assert.Equal(2, Assert.Single(_results).ToAdd);
        else Assert.Empty(_results);
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("leave")]
    [InlineData("off")]
    [InlineData("pause")]
    public async Task InFlightBatchIsImmutableAndDrainsBeforeAnySuccessor(string change)
    {
        await Begin();
        var entered = Signal();
        var release = Signal();
        _backend.DelayCommit = () => { entered.TrySetResult(); return release.Task; };
        Toggle(_a);
        _time.Advance(600);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            Assert.True(_auto.IsCommitting);
            Assert.False(_gate.Running.IsCompleted);
            Assert.True(_imports.IsBlocked);
            Assert.Null(_root.Deletions.Begin([_a], DeletionMode.Permanent));
            Assert.Throws<AddonNodeMoveDeniedException>(() => _a.Name = "moved");
            Toggle(_b);
            if (change == "off") _auto.Configure(false, 600);
            if (change == "leave") _auto.Leave();
            if (change == "pause") _auto.TogglePause();
            if (change == "off" || change == "leave") Assert.Equal(Phase.Finishing, _auto.Phase);
            if (change == "pause") Assert.Equal(Pause.User, _auto.Pause);
            Assert.True(_auto.IsAutomatic);
            Assert.Equal(1, _backend.Attempts);
            Assert.Empty(_results);
        }
        finally { release.TrySetResult(); }
        await Settle();
        Assert.Equal(1, Assert.Single(_results).ToAdd);
        Assert.False(_imports.IsBlocked);
        Assert.Equal(_a.FullFilePath, new FileInfo(Link()).LinkTarget);
        await Advance(600);
        Assert.Equal(change == "edit" ? 2 : 1, _results.Count);
        Assert.Equal(change == "edit" ? 2 : 1, Directory.GetFiles(Dir).Length);
        if (change == "off") Assert.False(_auto.IsAutomatic);
    }

    [Fact]
    public async Task AppearingBeforeDeadlineStillRequiresExplicitResume()
    {
        await Begin();
        File.Delete(_a.FullFilePath);
        Toggle(_a);
        Assert.Equal(Pause.MissingFiles, _auto.Pause);
        File.WriteAllBytes(_a.FullFilePath, [5, 6]);
        await Advance(600);
        await _auto.PushNowAsync();
        Assert.Empty(_results);
        Assert.False(File.Exists(Snapshot));
        _auto.TogglePause();
        await Settle();
        Assert.Equal(1, Assert.Single(_results).ToAdd);
    }

    [Fact]
    public async Task AChangeOfGamePathOutsideTheSettingsBindingCannotRescheduleAStalePlan()
    {
        await Begin();
        Toggle(_a);
        _root.GamePath = Path.Join(_temp.Path, "other-game");
        Directory.CreateDirectory(Dir);
        await Advance(600);
        Assert.Equal(Pause.InvalidGamePath, _auto.Pause);
        Assert.Equal(1, _backend.Inspections);
        Assert.Empty(_results);
        Assert.Empty(Directory.GetFiles(Dir));
    }

    [Fact]
    public async Task CancellingALibrarySwitchDoesNotReviveTheOldTimer()
    {
        await Begin();
        Toggle(_a);
        var expired = _time.LastCallback!;
        _auto.Leave();
        _auto.LeaveCancelled();
        expired();
        await Advance(10000);
        await _auto.PushNowAsync();
        Assert.True(_a.IsEnabled);
        Assert.Equal(Pause.PendingChanges, _auto.Pause);
        Assert.Empty(_results);
        Assert.False(File.Exists(Snapshot));
    }

    [Fact]
    public async Task ExplicitEditsDuringBaselineInspectionRetainTheirOwnOriginalDeadline()
    {
        var inspected = Signal();
        var release = Signal();
        _backend.DelayCheck = () => { inspected.TrySetResult(); return release.Task; };
        _auto.Attach(_root, _imports, true, 600);
        await inspected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Toggle(_a);
        _time.Advance(200);
        release.TrySetResult();
        await Settle();
        await Advance(399);
        Assert.Empty(_results);
        await Advance(1);
        Assert.Equal(1, Assert.Single(_results).ToAdd);
    }

    [Fact]
    public async Task SubsequentUserEditDoesNotAuthorizeAChangedFileFromTheSameBurst()
    {
        await Begin();
        Toggle(_a);
        await Advance(300);
        File.WriteAllBytes(_a.FullFilePath, [1, 2, 3, 4]);
        Toggle(_b);
        await Advance(600);
        Assert.Equal(Pause.ExternalDrift, _auto.Pause);
        Assert.Empty(_results);
        Assert.Equal(0, _backend.Attempts);
        Assert.False(File.Exists(Snapshot));
        Assert.False(File.Exists(ListFile));
        Assert.True(_a.IsEnabled && _b.IsEnabled);
    }

    [Fact]
    public async Task AReferenceCanReorderExistingTargetsWithoutCountingThemAsNew()
    {
        _a.IsEnabled = _b.IsEnabled = true;
        _a.Priority = 1;
        var alias = AddonNode.Create<RefAddonNode>(_root);
        alias.Name = "higher priority reference";
        alias.SourceAddonId = _b.Id;
        alias.Priority = 2;
        alias.IsEnabled = false;
        _root.Push();
        await Begin();
        Toggle(alias);
        await Advance(600);
        var report = Assert.Single(_results);
        Assert.Equal((0, 0, 2), (report.ToAdd, report.ToRemove, report.OrderChanged));
        Assert.Equal(_b.FullFilePath, new FileInfo(Link()).LinkTarget);
        Assert.Equal(_a.FullFilePath, new FileInfo(Link(2)).LinkTarget);
    }

    [Fact]
    public async Task FailedCommitStopsTheQueuedSuccessorWithoutReversingEitherChoice()
    {
        await Begin();
        var entered = Signal();
        var release = Signal();
        _backend.DelayCommit = async () =>
        {
            entered.TrySetResult();
            await release.Task;
            throw new IOException("injected failure");
        };
        Toggle(_a);
        _time.Advance(600);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try { Toggle(_b); }
        finally { release.TrySetResult(); }
        await Settle();
        await Advance(10000);
        Assert.Equal(Pause.PushFailed, _auto.Pause);
        Assert.Equal(1, _backend.Attempts);
        Assert.True(_a.IsEnabled && _b.IsEnabled);
        Assert.Empty(_results);
        Assert.False(File.Exists(Snapshot));
        Assert.False(_imports.IsBlocked);
    }

    [Fact]
    public async Task GameRewriteOfAddonListWithUnchangedManagedEntriesDoesNotPauseAutoPush()
    {
        await Begin();
        Toggle(_a);
        await Advance(600);
        Assert.Single(_results);

        // Simulate L4D2 Add-ons menu OK rewriting addonlist.txt (LF + double tabs + unmanaged workshop entry + newer mtime).
        File.WriteAllText(ListFile,
            "\"AddonList\"\n{\n\t\"fireaxe_link_1.vpk\"\t\t\"1\"\n\t\"workshop\\\\3787239937.vpk\"\t\t\"1\"\n}\n");
        File.SetLastWriteTimeUtc(ListFile, File.GetLastWriteTimeUtc(ListFile).AddSeconds(12));

        Toggle(_b);
        await Advance(600);
        Assert.Equal(Pause.None, _auto.Pause);
        Assert.Empty(_alerts);
        Assert.Equal(2, _results.Count);
        Assert.Contains("workshop", File.ReadAllText(ListFile), StringComparison.OrdinalIgnoreCase);

        Toggle(_a);
        await Advance(600);
        Assert.Equal(Pause.None, _auto.Pause);
        Assert.Empty(_alerts);
        Assert.Equal(3, _results.Count);
        Assert.Contains("workshop", File.ReadAllText(ListFile), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RestartAfterGameRewritesAddonListEstablishesBaselineWithoutDrift()
    {
        _a.IsEnabled = true;
        _root.Push();

        File.WriteAllText(ListFile,
            "\"AddonList\"\n{\n\t\"fireaxe_link_1.vpk\"\t\t\"1\"\n\t\"workshop\\\\3787239937.vpk\"\t\t\"1\"\n}\n");
        File.SetLastWriteTimeUtc(ListFile, File.GetLastWriteTimeUtc(ListFile).AddSeconds(12));

        _auto.Attach(_root, _imports, true, 600);
        await Settle();
        Assert.Equal(Pause.None, _auto.Pause);
        Assert.True(_auto.Verified);
        Assert.Empty(_alerts);

        Toggle(_b);
        await Advance(600);
        Assert.Equal(Pause.None, _auto.Pause);
        Assert.Single(_results);
        Assert.Contains("workshop", File.ReadAllText(ListFile), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExternalDriftStillBlocksManagedTamperingAndResumeClearsStaleProof()
    {
        await Begin();
        Toggle(_a);
        await Advance(600);
        Assert.Single(_results);

        // Tamper with the managed symlink on disk.
        File.Delete(Link());
        File.CreateSymbolicLink(Link(), _b.FullFilePath);

        Toggle(_b);
        await Advance(600);
        Assert.Equal(Pause.ExternalDrift, _auto.Pause);
        Assert.Single(_results);

        // Restore the disk symlink and revert pending edit so disk matches library again; resume must clear stale proof.
        File.Delete(Link());
        File.CreateSymbolicLink(Link(), _a.FullFilePath);
        _b.IsEnabled = false;
        _auto.TogglePause();
        await Settle();
        Assert.Equal(Pause.None, _auto.Pause);
        Assert.True(_auto.Verified);
    }

    [Fact]
    public async Task AlreadyRunningImportRefusesTheHandOffAndNeverRetriesAutomatically()
    {
        await Begin();
        using (_imports.BlockNew())
        {
            Toggle(_a);
            await Advance(600);
            Assert.Equal(Pause.SourceBusy, _auto.Pause);
            Assert.Empty(_results);
        }
        await Advance(5000);
        Assert.False(File.Exists(ListFile));
        _auto.TogglePause();
        await Settle();
        Assert.Equal(1, Assert.Single(_results).ToAdd);
    }

    [Fact]
    public void SyncIconPreservesPhaseAndSpeedAcrossPushesAndFocusChanges()
    {
        var spin = new Gui::FireAxe.Views.MainWindow.SyncIconMotion(_time);
        void Step(int ms)
        {
            _time.Advance(ms);
            spin.Advance();
        }
        void Switch(bool pushing)
        {
            var before = (spin.Angle, spin.Speed);
            spin.Start(pushing);
            Assert.Equal(before, (spin.Angle, spin.Speed));
        }

        spin.Start(false);
        Step(1000);
        Assert.Equal(45, spin.Angle, 6);
        Switch(true);
        Step(40);
        Assert.InRange(spin.Speed, 46, 300);
        Step(156);
        Assert.InRange(spin.Speed, 370, 375);
        Step(900);
        Assert.Equal(360, spin.Speed, 6);
        Switch(false);
        Step(196);
        Assert.InRange(spin.Speed, 30, 33);
        spin.Stop();
        var frozen = (spin.Angle, spin.Speed);
        Step(60000);
        Switch(false);
        Assert.Equal(frozen, (spin.Angle, spin.Speed));
        Step(900);
        Assert.Equal(45, spin.Speed, 6);
    }

    [Fact]
    public void SyncIconHandlesRapidReversalsAndPushesShorterThanAFrame()
    {
        var spin = new Gui::FireAxe.Views.MainWindow.SyncIconMotion(_time);
        var coarse = new Gui::FireAxe.Views.MainWindow.SyncIconMotion(_time);
        spin.Start(false);
        coarse.Start(false);
        bool busy = false;
        foreach (int ms in new[] { 793, 9, 21, 61, 93, 195, 195, 195, 195, 450, 342, 1100 })
        {
            for (int i = 0; i < ms; i++)
            {
                double previous = spin.Angle;
                _time.Advance(1);
                spin.Advance();
                Assert.InRange((spin.Angle - previous + 360) % 360, 0.02, 0.4);
            }
            busy = !busy;
            spin.Start(busy);
            coarse.Start(busy);
            if (ms == 9) Assert.True(coarse.Speed > 45);
            Assert.Equal(spin.Angle, coarse.Angle, 3);
            Assert.Equal(spin.Speed, coarse.Speed, 3);
        }
    }

    [Fact]
    public async Task BrokenLibrarySymlinkReportsPendingChangesAndReanchorRestoresBaseline()
    {
        _a.IsEnabled = true;
        _root.Push();
        await Begin();
        File.Delete(_a.FullFilePath);
        await _a.DestroyAsync();

        var broken = await Assert.ThrowsAsync<AutoPushRefusedException>(() => Inspect());
        Assert.Equal(AutoPushRefusal.PendingChanges, broken.Reason);
        Assert.Contains("broken-library-link", broken.Message);

        File.Delete(Snapshot);
        File.CreateSymbolicLink(Link(99), Path.Join(_temp.Path, "outside.vpk"));
        File.WriteAllText(ListFile, File.ReadAllText(ListFile).Replace("}", "\"fireaxe_link_63.vpk\" \"1\" }"));
        var external = await Assert.ThrowsAsync<AutoPushRefusedException>(() => Inspect());
        Assert.Equal(AutoPushRefusal.InspectionUnavailable, external.Reason);
        Assert.Contains("diag=BrokenSymlink", external.Message);

        _root.Push();
        _auto.Reanchor(_root);
        await Settle();
        Assert.True(_auto.Verified);
        Assert.Equal(Pause.None, _auto.Pause);
        Toggle(_b);
        await Advance(600);
        Assert.Equal(1, _backend.Attempts);
        Assert.True(_auto.Verified);
    }

    private sealed class TestClock : TimeProvider
    {
        private long _now;
        private Timer? _active;
        public Action? LastCallback => _active?.Fire;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _now;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(Timeout.InfiniteTimeSpan, period);
            Assert.Null(_active);
            return _active = new Timer(this, _now + (long)dueTime.TotalMilliseconds, () => callback(state));
        }
        internal void Advance(int milliseconds)
        {
            _now += milliseconds;
            if (_active is { } timer && timer.Due <= _now) timer.Fire();
        }
        private sealed class Timer(TestClock owner, long due, Action fire) : ITimer
        {
            public long Due => due;
            public Action Fire => fire;
            public void Dispose() { if (owner._active == this) owner._active = null; }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
        }
    }

    private sealed class Backend : Gui::FireAxe.ViewModels.AutoPushDeployment
    {
        public int Inspections, Attempts;
        public Func<Task>? DelayCheck, DelayCommit;
        public Exception? Failure;
        public override async Task<Check> InspectAsync(AddonRoot root, Plan plan, Check? baseline, CancellationToken token)
        {
            Inspections++;
            var result = await base.InspectAsync(root, plan, baseline, token);
            if (DelayCheck != null) await DelayCheck();
            return result;
        }
        public override Task<Check> CommitAsync(AddonRoot root, Check check, Func<Task<bool>> beginCommit, CancellationToken token)
        {
            Attempts++;
            if (Failure != null) return Task.FromException<Check>(Failure);
            return base.CommitAsync(root, check, async () =>
            {
                if (!await beginCommit()) return false;
                if (DelayCommit != null) await DelayCommit();
                return true;
            }, token);
        }
    }
}
