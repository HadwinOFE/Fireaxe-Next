using FireAxe.ViewModels;
using Xunit;

namespace FireAxe.AwAUIApp.Tests;

// Issue #28 uses the same synthetic game layout and managed-link rewrite as the production regressions.
public sealed class AutoPushParityTests
{
    [Fact]
    public async Task DelayHarmlessGameRewriteRealTamperingAndResumeUseTheLiveCore()
    {
        using var profile = new TestProfile();
        await using var root = new AddonRoot
        {
            DirectoryPath = Path.Join(profile.Paths.LibrariesDirectory, "proof"),
            GamePath = Path.Join(profile.Paths.RootDirectory, "game"),
            TaskScheduler = TaskScheduler.Default
        };
        using var hold = root.BlockAutoCheck();
        var addons = GamePathUtils.GetAddonsPath(root.GamePath);
        Directory.CreateDirectory(addons);
        Directory.CreateDirectory(root.DirectoryPath);
        var list = GamePathUtils.GetAddonListPath(root.GamePath);
        LocalVpkAddon Add(string name)
        {
            var item = AddonNode.Create<LocalVpkAddon>(root);
            item.Name = name;
            item.IsEnabled = false;
            File.WriteAllBytes(item.FullFilePath, [1, 2, 3]);
            return item;
        }
        var a = Add("Alpha");
        var b = Add("Beta");
        var time = new TestClock();
        var gate = new DeploymentGate();
        using var auto = new AutoPushCoordinator(gate, time: time);
        int pushes = 0;
        auto.Committed += (_, _, _) => pushes++;
        async Task Settle()
        {
            while (!gate.Running.IsCompleted) await gate.Running.WaitAsync(TimeSpan.FromSeconds(10));
        }
        void Toggle(AddonNode n) => AutoPushCoordinator.Edit(root, () => { n.IsEnabled = !n.IsEnabled; });

        auto.Attach(root, new AddonImportQueue(root), true, 2000);
        await Settle();
        Assert.True(auto.Verified, auto.Pause.ToString());
        Toggle(a);
        Assert.Equal(AutoPushPhase.Debouncing, auto.Phase);
        time.Advance(1999);
        Assert.Equal(0, pushes);
        time.Advance(1);
        await Settle();
        Assert.Equal(1, pushes);
        File.WriteAllText(list, "\"AddonList\"\n{\n\t\"fireaxe_link_1.vpk\"\t\t\"1\"\n\t\"workshop\\\\3787239937.vpk\"\t\t\"1\"\n}\n");
        File.SetLastWriteTimeUtc(list, File.GetLastWriteTimeUtc(list).AddSeconds(12));
        Toggle(b);
        time.Advance(2000);
        await Settle();
        Assert.Equal(2, pushes);
        Assert.Equal(AutoPushPause.None, auto.Pause);
        Assert.Contains("workshop", File.ReadAllText(list), StringComparison.OrdinalIgnoreCase);

        // Only links created by this test in its newly allocated sandbox are touched.
        var link = Path.Join(addons, "fireaxe_link_1.vpk");
        var originalTarget = File.ResolveLinkTarget(link, true)!.FullName;
        var other = string.Equals(originalTarget, a.FullFilePath, StringComparison.OrdinalIgnoreCase) ? b : a;
        File.Delete(link);
        File.CreateSymbolicLink(link, other.FullFilePath);
        Toggle(b);
        time.Advance(2000);
        await Settle();
        Assert.Equal(AutoPushPause.ExternalDrift, auto.Pause);
        Assert.Equal(2, pushes);
        File.Delete(link);
        File.CreateSymbolicLink(link, originalTarget);
        b.IsEnabled = true;
        auto.TogglePause();
        await Settle();
        Assert.Equal(AutoPushPause.None, auto.Pause);
        Assert.True(auto.Verified);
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
}
