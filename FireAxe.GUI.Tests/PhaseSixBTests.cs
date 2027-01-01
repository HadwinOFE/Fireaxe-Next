using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.AwAUIApp.Services;
using FireAxe.AwAUIApp.Views;
using FireAxe.ViewModels;
using Xunit;

namespace FireAxe.AwAUIApp.Tests;

public sealed class PhaseSixBTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CachedFirstFrameSurvivesClearOrEvictionUntilLastUnmount(bool evict)
    {
        using var profile = new TestProfile();
        using var cache = new ThumbnailCacheService(160 * 160 * 4);
        cache.EnsureSandboxCovers(profile.Paths.CacheDirectory);
        var path = cache.SampleCovers[0];
        await cache.LoadAsync(path, 160, default);
        Assert.True(cache.TryAcquire(path, 160, out var entry));
        Assert.NotNull(entry);
        var bitmap = entry.Bitmap!;
        entry.Release();
        using (var view = new HeadlessView(new Div { Children =
            { new AddonCover(cache, path, 100, false), new AddonCover(cache, path, 40, false) } }))
        {
            Assert.DoesNotContain(view.Elements, e => e.HasClass("fa-cover-empty"));
            var images = view.Elements.OfType<ImageElement>().ToArray();
            Assert.Equal(2, images.Length);
            Assert.All(images, i => Assert.Same(entry.Source, i.Source));
            if (evict) view.WaitForMutation(cache.LoadAsync(cache.SampleCovers[1], 160, default));
            else cache.Clear();
            Assert.False(cache.TryAcquire(path, 160, out _));
            view.Frame();
            Assert.False(bitmap.IsDisposed);
            Assert.All(images, i => Assert.Same(bitmap, i.Content?.Bitmap));
        }
        Assert.True(bitmap.IsDisposed);
    }

    [Fact]
    public async Task ShutdownDrainsDecodersBeforeProfileCleanup()
    {
        using var profile = new TestProfile();
        using var cache = new ThumbnailCacheService();
        cache.EnsureSandboxCovers(profile.Paths.CacheDirectory);
        var loads = cache.SampleCovers.Select(path => cache.LoadAsync(path, 160, default)).ToArray();
        cache.Dispose();
        foreach (var path in cache.SampleCovers)
        {
            using var exclusive = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.True(cache.TryAcquire(path, 160, out var entry));
            Assert.Null(entry);
        }
        try { await Task.WhenAll(loads); }
        catch (OperationCanceledException) { }
        Assert.All(loads, task => Assert.True(task.IsCompletedSuccessfully || task.IsCanceled));
    }

    [Fact]
    public async Task ConcurrentWaitersShareOneBitmapAndRefreshInvalidatesMissAndReplacement()
    {
        using var profile = new TestProfile();
        using var cache = new ThumbnailCacheService();
        cache.EnsureSandboxCovers(profile.Paths.CacheDirectory);
        var path = Path.Join(profile.Paths.CacheDirectory, "created.png");
        Assert.True(cache.TryAcquire(path, 160, out var missing));
        Assert.Null(missing);
        File.Copy(cache.SampleCovers[0], path);
        cache.RefreshPaths();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => cache.LoadAsync(path, 160, default)));
        Assert.True(cache.TryAcquire(path, 160, out var first));
        Assert.True(cache.TryAcquire(path, 160, out var again));
        Assert.NotNull(first);
        Assert.Same(first, again);
        again!.Release();
        var stamp = cache.Stamp(path);
        File.Copy(cache.SampleCovers[1], path, true);
        File.SetLastWriteTimeUtc(path, new DateTime(stamp.Modified, DateTimeKind.Utc).AddSeconds(3));
        cache.RefreshPaths();
        Assert.False(cache.TryAcquire(path, 160, out _));
        await cache.LoadAsync(path, 160, default);
        Assert.True(cache.TryAcquire(path, 160, out var second));
        Assert.NotNull(second);
        Assert.NotSame(first.Bitmap, second.Bitmap);
        second.Release();
        cache.Dispose();
        Assert.True(second.Bitmap!.IsDisposed);
        Assert.False(first.Bitmap!.IsDisposed);
        first.Release();
        Assert.True(first.Bitmap.IsDisposed);
    }

    [Fact]
    public void NestedCountsFollowAddToggleMoveRemovalAndSetting()
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 0);
        using var router = new PhaseThreeRouter();
        var root = session.Library;
        using var hold = root.BlockAutoCheck();
        var a = AddonNode.Create<AddonGroup>(root);
        a.Name = "A";
        var b = AddonNode.Create<AddonGroup>(root);
        b.Name = "B";
        var nested = AddonNode.Create<AddonGroup>(root, a);
        nested.Name = "Nested";
        Directory.CreateDirectory(nested.FullFilePath);
        Directory.CreateDirectory(b.FullFilePath);
        var state = new AppState { ShowGroupCount = true };
        using var shell = new MainAppShell(session, state, router, (_, _) => { }, unattended: true);
        using var view = new HeadlessView(shell);
        string[] Counts() => view.Elements.Where(e => e.HasClass("fa-tile-sub")).Select(e => e.TextContent).ToArray();
        view.Until(() => Counts().SequenceEqual(["(0/0)", "(0/0)"]));
        var child = AddonNode.Create<LocalVpkAddon>(root, nested);
        child.Name = "Child";
        child.IsEnabled = true;
        view.Until(() => Counts().SequenceEqual(["(1/1)", "(0/0)"]));
        child.IsEnabled = false;
        view.Until(() => Counts().SequenceEqual(["(0/1)", "(0/0)"]));
        child.MoveTo(b);
        view.Until(() => Counts().SequenceEqual(["(0/0)", "(0/1)"]));
        state.ShowGroupCount = false;
        state.NotifyChanged();
        view.Until(() => Counts().All(string.IsNullOrEmpty));
        state.ShowGroupCount = true;
        state.NotifyChanged();
        view.Until(() => Counts().SequenceEqual(["(0/0)", "(0/1)"]));
        view.WaitForMutation(child.DestroyAsync());
        view.Until(() => Counts().SequenceEqual(["(0/0)", "(0/0)"]));
    }

    [Theory]
    [InlineData(AddonNodeListItemViewKind.MediumTile, "fa-tile-title")]
    [InlineData(AddonNodeListItemViewKind.Grid, "fa-wrap-title")]
    public void HoverShowsFullAccessibleTitleAndScrollingDismissesIt(AddonNodeListItemViewKind kind, string title)
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 200);
        using var router = new PhaseThreeRouter();
        using var shell = new MainAppShell(session, new AppState { ViewKind = kind }, router, (_, _) => { }, true, true);
        using var view = new HeadlessView(shell);
        view.Frame();
        var caption = view.Elements.First(e => e.HasClass(title));
        var name = ((AddonGroup)session.Library.Nodes[0]).Children[0].Name;
        Assert.Equal(name, caption.AriaLabel);
        Assert.Equal(name, view.Elements.First(e => e.HasClass("fa-item-shell")).AriaLabel);
        var button = view.Elements.First(e => e.HasClass("fa-enable-hit"));
        Assert.Equal(AddonNodeEnableButton.Resolve(((AddonGroup)session.Library.Nodes[0]).Children[0]).Label, button.AriaLabel);
        var box = caption.GetBoundingClientRect();
        view.Pointer(RawPointerEventType.Move, new Point(box.Left + 4, box.Top + 4), PointerButtons.None, PointerButtons.None);
        view.Advance(TimeSpan.FromMilliseconds(550));
        view.Frame();
        Assert.Contains(view.Elements, e => e.Role == Role.Tooltip && e.AriaLabel == name);
        shell.Viewport.Scroller.JumpTo(0, 600);
        view.Frame();
        view.Frame();
        Assert.DoesNotContain(view.Elements, e => e.Role == Role.Tooltip && e.AriaLabel == name);
    }

    [Fact]
    public void PatchesRequireThreeTileSelectionsAndClearWhenDroppingBelowThreshold()
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 200);
        using var router = new PhaseThreeRouter();
        var state = new AppState();
        using var shell = new MainAppShell(session, state, router, (_, _) => { }, true, true);
        using var view = new HeadlessView(shell);
        view.Frame();
        var viewport = shell.Viewport;
        viewport.Select(0, false, false);
        viewport.Select(1, true, false);
        Assert.False(viewport.NeedsPatches);
        viewport.Select(viewport.Lanes, true, false);
        view.Frame();
        Assert.True(viewport.NeedsPatches);
        viewport.Select(1, true, false);
        view.Frame();
        Assert.False(viewport.NeedsPatches);
        viewport.Select(1, true, false);
        state.ViewKind = AddonNodeListItemViewKind.Grid;
        state.NotifyChanged();
        view.Frame();
        Assert.Equal(3, viewport.Indexes.Count);
        Assert.False(viewport.NeedsPatches);
    }
}
