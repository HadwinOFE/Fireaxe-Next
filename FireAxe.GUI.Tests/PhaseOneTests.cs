using System.IO.Compression;
using System.Text;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.AwAUIApp.Services;
using FireAxe.AwAUIApp.Theme;
using FireAxe.AwAUIApp.Views;
using FireAxe.Resources;
using FireAxe.ViewModels;
using Xunit;
using Kind = FireAxe.ViewModels.AddonNodeListItemViewKind;

namespace FireAxe.AwAUIApp.Tests;

public sealed class PhaseOneTests
{
    private sealed class Fixture : IDisposable
    {
        private readonly TestProfile _profile = new();
        private readonly bool _english = AppLocalization.IsEnglish;
        internal readonly AppState State = new() { Animations = false, English = true };
        internal readonly LibrarySession Session;
        internal readonly MainAppShell Shell;
        internal readonly HeadlessView View;
        internal Fixture(int count = 16, bool flatten = false, Action<LibrarySession>? setup = null, Platform.IAppWindowRouter? router = null)
        {
            Session = LibrarySession.OpenSandbox(_profile.Paths, count);
            setup?.Invoke(Session);
            Shell = new MainAppShell(Session, State, router ?? new ToolWindowManager(State, null, _profile.Paths), (_, _) => { }, flatten);
            View = new HeadlessView(Shell);
            View.Frame();
        }

        internal Element First(string cls) => View.Elements.First(e => e.HasClass(cls));
        internal Element Named(string label) => View.Elements.First(e => e.AriaLabel == label);
        internal void Key(PhysicalKey key, KeyModifiers modifiers = KeyModifiers.None)
        {
            View.Window.TypeKey(key, modifiers);
            View.Frame();
        }
        public void Dispose()
        {
            View.Dispose();
            Shell.Dispose();
            AppLocalization.SetEnglish(_english);
            _profile.Dispose();
        }
    }

    [Fact]
    public void FiveThousandNodesStayBoundedAndRecycleAtAllFourActualCellSizes()
    {
        using var f = new Fixture(5000, true);
        Assert.Equal(Kind.MediumTile, f.State.ViewKind);
        Assert.Equal(5000, f.Shell.ResultCount);
        foreach (var (kind, icon, width, height) in new[]
        {
            (Kind.MediumTile, 100, 136, 182), (Kind.SmallTile, 75, 111, 157),
            (Kind.LargeTile, 150, 186, 232), (Kind.Grid, 40, 0, 74)
        })
        {
            f.State.ViewKind = kind;
            f.State.NotifyChanged();
            f.View.Frame();
            f.View.Frame();
            var viewport = f.Shell.Viewport;
            var bounds = f.First("fa-list-viewport").GetBoundingClientRect();
            var cell = f.First("fa-item-shell").GetBoundingClientRect();
            Assert.Equal(new CellMetrics(icon, width, height), viewport.Metrics);
            Assert.Equal(width == 0 ? 1 : Math.Max(1, (int)(viewport.Scroller.ViewportSize.Width / width)), viewport.Lanes);
            Assert.Equal(height, cell.Height);
            if (width > 0)
            {
                Assert.Equal(width, cell.Width);
                var image = f.First("fa-tile-cover-wrap").GetBoundingClientRect();
                Assert.Equal(icon, image.Width);
                Assert.Equal(icon, image.Height);
                Assert.Equal(30, f.First("fa-title-box").GetBoundingClientRect().Height);
                Assert.Equal(16, f.First("fa-tile-sub").GetBoundingClientRect().Height);
            }
            else
            {
                Assert.Equal(50, f.First("fa-row-icon").GetBoundingClientRect().Width);
                Assert.Equal(84, f.First("fa-row-bytes").GetBoundingClientRect().Width);
            }
            var upper = ((int)Math.Ceiling(bounds.Height / height) + 4) * viewport.Lanes;
            Assert.InRange(viewport.Realized, 1, upper);
            Assert.Equal(viewport.Realized, f.View.Elements.Count(e => e.HasClass("fa-item-shell")));
            viewport.Scroller.JumpTo(0, 100 * height);
            f.View.Frame();
            f.View.Frame();
            Assert.True(viewport.Scroller.OffsetY >= height * 99);
            Assert.InRange(viewport.Realized, 1, upper);
            Assert.True(viewport.Recycles > 0);
            var atTop = f.View.Elements.First(e => e.HasClass("fa-item-shell") &&
                Math.Abs(e.GetBoundingClientRect().Top - bounds.Top) < 1);
            Assert.True(string.IsNullOrEmpty(atTop.InlineStyle));
            var expected = f.Session.Library.Nodes.OfType<AddonGroup>().SelectMany(g => g.Children).ElementAt(100 * viewport.Lanes);
            Assert.Equal(expected.Name, atTop.AriaLabel);
            viewport.Scroller.JumpTo(0, 0);
            f.View.Frame();
        }
    }

    [Fact]
    public void EnableIconHasThreeAccessibleStatesAndDoubleClickDoesNotNavigate()
    {
        using var f = new Fixture();
        var group = Assert.IsType<AddonGroup>(f.Session.Library.Nodes[0]);
        var child = group.Children[0];
        group.IsEnabled = child.IsEnabled = true;
        Assert.Equal((0, "--fa-success", Texts.AddonEnabled), AddonNodeEnableButton.Resolve(child));
        group.IsEnabled = false;
        Assert.Equal((1, "--fa-warning", Texts.AddonEnabledSuppressed), AddonNodeEnableButton.Resolve(child));
        child.IsEnabled = false;
        Assert.Equal((2, "--fa-text-secondary", Texts.AddonDisabled), AddonNodeEnableButton.Resolve(child));
        f.Shell.Viewport.Refresh();
        f.View.Frame();
        var hit = f.First("fa-enable-hit");
        Assert.Equal(Texts.AddonDisabled, hit.AriaLabel);
        var icon = f.First("fa-state-icon").GetBoundingClientRect();
        Assert.Equal(25, icon.Width);
        Assert.Equal(25, icon.Height);
        var svg = Assert.Single(f.First("fa-state-icon").Children);
        Assert.Equal(Color.Parse("#9DA3AE"), svg.ComputedStyle!.ResolveColor(svg.ComputedStyle.Color));
        f.View.Click(hit);
        Assert.True(group.IsEnabled);
        svg = Assert.Single(f.First("fa-state-icon").Children);
        Assert.Equal(Color.Parse("#23C343"), svg.ComputedStyle!.ResolveColor(svg.ComputedStyle.Color));
        f.View.Click(f.First("fa-enable-hit"));
        Assert.False(group.IsEnabled);
        Assert.Null(f.Shell.CurrentGroup);
        Assert.Empty(f.Shell.Selected);
    }

    [Fact]
    public void PointerMarqueeUsesCaptureAndNeverRebuildsDuringMove()
    {
        using var f = new Fixture(5000, true);
        var viewport = f.Shell.Viewport;
        var b = f.First("fa-list-viewport").GetBoundingClientRect();
        float x = b.Left + viewport.Lanes * 136 + 2;
        Assert.True(x < b.Right);
        f.View.Pointer(RawPointerEventType.Down, new(x, b.Top + 250), PointerButtons.Left, PointerButtons.Left);
        int shellBuilds = f.Shell.BuildCount, viewBuilds = viewport.Builds;
        for (int i = 0; i < 12; i++)
            f.View.Pointer(RawPointerEventType.Move, new(b.Left + 20 + i * 12, b.Top + 50), PointerButtons.None, PointerButtons.Left);
        Assert.True(viewport.Dragging);
        Assert.True(viewport.Indexes.Count > 1);
        var marquee = Assert.IsType<DrawingSurfaceElement>(f.First("fa-marquee-layer"));
        Assert.Equal(b, marquee.GetBoundingClientRect());
        Assert.Contains(f.View.Elements, e => e.HasClass("box-selecting"));
        Assert.Contains(f.View.Elements, e => e.HasClass("selected"));
        Assert.Equal(shellBuilds, f.Shell.BuildCount);
        Assert.Equal(viewBuilds, viewport.Builds);
        f.View.Pointer(RawPointerEventType.Move, new(b.Left + 40, b.Bottom + 2), PointerButtons.None, PointerButtons.Left);
        f.View.Advance(TimeSpan.FromMilliseconds(31));
        Assert.True(viewport.Scroller.OffsetY > 0);
        f.View.Pointer(RawPointerEventType.Up, new(b.Left + 40, b.Bottom + 2), PointerButtons.Left, PointerButtons.None);
        Assert.False(viewport.Dragging);
        Assert.Equal(viewport.Indexes.Count, f.Shell.Selected.Count);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void MarqueePaintsTranslucentFillAndFourSinglePixelEdgesThenClears(bool dark, bool escape)
    {
        // Stay in blank space to distinguish the overlay from selected/hovered tile backgrounds.
        using var f = new Fixture(1, true);
        f.State.Dark = dark;
        f.State.NotifyChanged();
        FireAxeTheme.ApplyVariant(f.View.Root.Host, dark);
        f.View.Frame();
        f.View.Frame();
        var bounds = f.First("fa-list-viewport").GetBoundingClientRect();
        int originX = (int)MathF.Round(bounds.Left), originY = (int)MathF.Round(bounds.Top);
        int left = originX + 240, top = originY + 58, right = left + 144, bottom = top + 96;
        Color Pixel(int x, int y) => f.View.Window.Framebuffer!.GetPixel(x, y);
        var idle = Pixel(left, top);
        var accent = Color.Parse(dark ? "#4C82FF" : "#3370FF");
        var subtle = Color.Parse(dark ? "#2B3A5E" : "#E8F0FF");
        var edge = Color.Lerp(idle, accent, .6f);
        var fill = Color.Lerp(idle, subtle, .6f);
        void CheckPixel(int x, int y, Color expected)
        {
            var actual = Pixel(x, y);
            const float tolerance = 2f / 255;
            if (Math.Abs(expected.R - actual.R) > tolerance || Math.Abs(expected.G - actual.G) > tolerance ||
                Math.Abs(expected.B - actual.B) > tolerance || expected.A != actual.A)
                Assert.Fail($"({x}, {y}) expected {expected}, actual {actual}");
        }
        void CheckFrame(bool active)
        {
            // The rounded panel clips this corner to the underlying root surface.
            CheckPixel(originX, originY, Color.Parse(dark ? "#232324" : "#FFFFFF"));
            for (int y = top - 1; y <= bottom; y++)
                for (int x = left - 1; x <= right; x++)
                {
                    bool outside = x < left || x >= right || y < top || y >= bottom;
                    bool border = x == left || x == right - 1 || y == top || y == bottom - 1;
                    CheckPixel(x, y, !active || outside ? idle : border ? edge : fill);
                }
        }
        Assert.Equal(Color.Parse(dark ? "#1E1E1F" : "#FAFAFC"), idle);
        CheckFrame(false);
        var before = (f.Shell.BuildCount, f.Shell.Viewport.Builds);
        f.View.Pointer(RawPointerEventType.Down, new(right, bottom), PointerButtons.Left, PointerButtons.Left);
        f.View.Pointer(RawPointerEventType.Move, new(left + 20, top + 20), PointerButtons.None, PointerButtons.Left);
        CheckPixel(left + 20, top + 30, edge);
        f.View.Pointer(RawPointerEventType.Move, new(left, top), PointerButtons.None, PointerButtons.Left);
        CheckFrame(true);
        Assert.Equal(before, (f.Shell.BuildCount, f.Shell.Viewport.Builds));

        if (escape) f.Key(PhysicalKey.Escape);
        else f.View.Pointer(RawPointerEventType.Up, new(left, top), PointerButtons.Left, PointerButtons.None);
        Assert.False(f.Shell.Viewport.Dragging);
        CheckFrame(false);
    }

    [Fact]
    public void DarkExplorerAndInspectorScrollbarsHaveNoWhiteTrackAndAcceptWheelAndThumbDrag()
    {
        using var f = new Fixture(200, true);
        f.Shell.Viewport.Select(0, false, false);
        f.View.Frame();
        f.View.Frame();
        Assert.True(f.State.Dark);
        var pipeline = f.View.Root.Host!.Pipeline;
        Assert.Equal(ScrollbarStyle.Overlay, pipeline.EffectiveScrollbarStyle);
        var inherited = f.First("fa-scroll-extent").ComputedStyle!;
        Assert.Equal(f.First("fa-root").ComputedStyle!.ScrollbarColor, inherited.ScrollbarColor);
        Assert.Equal(AwAUI.Css.Values.CssScrollbarWidth.Auto, inherited.ScrollbarWidth);
        foreach (var element in new[] { f.First("fa-library-repeater"), f.First("fa-inspector") })
        {
            var scroll = Assert.IsType<ScrollController>(element.ScrollController);
            Assert.True(scroll.MaxOffset.Y > 0, element.ClassName);
            Assert.Equal(AwAUI.Css.Values.CssScrollbarWidth.Thin, element.ComputedStyle!.ScrollbarWidth);
            var bounds = element.GetBoundingClientRect();
            void CheckTrack()
            {
                var bitmap = f.View.Window.Framebuffer!;
                int bright = 0;
                for (int y = (int)MathF.Ceiling(bounds.Top); y < (int)bounds.Bottom; y++)
                    for (int x = (int)bounds.Right - 10; x < (int)bounds.Right; x++)
                    {
                        var c = bitmap.GetPixel(x, y);
                        if (c.R > 180f / 255 && c.G > 180f / 255 && c.B > 180f / 255) bright++;
                    }
                Assert.True(bright == 0, $"{element.ClassName} had {bright} bright track pixels");
            }
            CheckTrack();
            f.View.Window.WheelNotches(bounds.Center, 1);
            f.View.Frame();
            f.View.Advance(TimeSpan.FromMilliseconds(200));
            Assert.True(scroll.OffsetY > 0, element.ClassName);
            CheckTrack();
            scroll.JumpTo(0, 0);
            f.View.Frame();
            var thumb = new Point(bounds.Right - 4, bounds.Top + 15);
            f.View.Pointer(RawPointerEventType.Move, thumb, PointerButtons.None, PointerButtons.None);
            CheckTrack();
            var paintedThumb = f.View.Window.Framebuffer!.GetPixel((int)thumb.X, (int)thumb.Y);
            Assert.Equal(Color.Parse("#545455"), paintedThumb);
            f.View.Pointer(RawPointerEventType.Down, thumb, PointerButtons.Left, PointerButtons.Left);
            var end = new Point(thumb.X, thumb.Y + 56);
            f.View.Pointer(RawPointerEventType.Move, end, PointerButtons.None, PointerButtons.Left);
            Assert.False(f.Shell.Viewport.Dragging);
            Assert.True(scroll.OffsetY > 0, element.ClassName);
            CheckTrack();
            f.View.Pointer(RawPointerEventType.Up, end, PointerButtons.Left, PointerButtons.None);
        }
    }

    [Fact]
    public void ShiftAndControlSelectionDriveRealBatchActionsAndGroupNavigation()
    {
        using var f = new Fixture();
        Element Item(int index) => f.View.Elements.Where(e => e.HasClass("fa-item-shell")).ElementAt(index);
        f.View.Click(Item(0));
        Assert.Contains(f.View.Elements, e => e.HasClass("single"));
        f.View.Click(Item(2), KeyModifiers.Shift);
        Assert.Equal(3, f.Shell.Selected.Count);
        f.View.Click(Item(1), KeyModifiers.Control);
        Assert.Equal(2, f.Shell.Selected.Count);
        Assert.Contains(f.View.Elements, e => e.HasClass("batch"));
        Assert.NotNull(f.Named(Texts.BatchPanelGroupsOff));
        var selected = f.Shell.Selected.ToArray();
        var before = selected.Select(n => n.Priority).ToArray();
        f.View.Click(f.Named("+1"));
        Assert.Equal(before.Select(p => p + 1), selected.Select(n => n.Priority));
        f.First("fa-list-viewport").Focus();
        f.Key(PhysicalKey.KeyA, KeyModifiers.Control);
        Assert.Equal(8, f.Shell.Selected.Count);
        f.Key(PhysicalKey.Escape);
        Assert.Empty(f.Shell.Selected);
        f.View.Click(Item(0));
        f.Key(PhysicalKey.Enter);
        Assert.Same(selected[0], f.Shell.CurrentGroup);
    }

    [Fact]
    public void TopMenuPreviewsPinsDismissesAndContextFlipsInsideWindow()
    {
        using var f = new Fixture();
        var triggers = f.View.Elements.Where(e => e.HasClass("fa-header-btn")).ToArray();
        Assert.Equal(new[] { Texts.File, Texts.Tools, Texts.Operations, Texts.Help }, triggers.Select(e => e.AriaLabel));
        foreach (var t in triggers)
        {
            var b = t.GetBoundingClientRect();
            f.View.Pointer(RawPointerEventType.Move, new(b.Left + 5, b.Top + 5), PointerButtons.None, PointerButtons.None);
            f.View.Advance(TimeSpan.FromMilliseconds(181));
            Assert.NotEqual(MainAppShell.MenuKind.None, f.Shell.CurrentMenu);
            Assert.False(f.Shell.Pinned);
            f.View.Click(t);
            Assert.True(f.Shell.Pinned);
            if (t.AriaLabel == Texts.Tools) Assert.Equal(2, f.View.Elements.Count(e => e.HasClass("fa-menu-col")));
            f.Key(PhysicalKey.ArrowDown);
            Assert.NotNull(f.View.Root.FocusManager.FocusedElement);
            f.Key(PhysicalKey.Escape);
            Assert.Equal(MainAppShell.MenuKind.None, f.Shell.CurrentMenu);
        }
        f.Shell.Context(new Point(1144, 699));
        f.View.Frame();
        f.View.Frame();
        var popup = f.First("fa-context-menu").GetBoundingClientRect();
        Assert.InRange(popup.Left, 8, 1145 - popup.Width);
        Assert.InRange(popup.Top, 8, 700 - popup.Height);
        Assert.True(popup.Height > 100 && popup.Right <= 1137 && popup.Bottom <= 692, popup.ToString());
        Assert.NotNull(f.Named(Texts.Refresh));
        f.View.Click(f.First("fa-brand"));
        Assert.Equal(MainAppShell.MenuKind.None, f.Shell.CurrentMenu);
    }

    [Fact]
    public void CompactToolbarAndLongMenuStayInsideTheMinimumWindow()
    {
        using var f = new Fixture();
        f.View.Window.SetClientSize(new Size(760, 460));
        f.Shell.Resize(760, 460);
        f.View.Frame();
        f.View.Click(f.First("fa-dropdown-btn"));
        Assert.NotNull(f.First("fa-sort-compact"));
        f.Key(PhysicalKey.Escape);
        f.Shell.Context(new Point(759, 459));
        f.View.Frame();
        f.View.Frame();
        var menu = f.First("fa-context-menu").GetBoundingClientRect();
        Assert.True(menu.Bottom <= 452 && menu.Right <= 752, menu.ToString());
        var content = f.First("fa-menu-content");
        Assert.True(content.GetBoundingClientRect().Height <= menu.Height);
        Assert.NotNull(content.ScrollController);
        f.Key(PhysicalKey.End);
        f.View.Advance(TimeSpan.FromMilliseconds(500));
        Assert.True(content.ScrollController.OffsetY > 0);
        // overflow:hidden still owns an AwAUI controller. The page must have no scrollable extent.
        Assert.Equal(default(Point), f.First("fa-root").ScrollController?.MaxOffset ?? default);
    }

    [Fact]
    public void DoubleClickOpensGroupAndMovingBarCancelsWithoutMutation()
    {
        using var f = new Fixture();
        var expected = f.Session.Library.Nodes[0];
        f.View.Click(f.First("fa-item-shell"));
        f.View.Click(f.First("fa-item-shell"));
        Assert.Same(expected, f.Shell.CurrentGroup);
        f.View.Click(f.First("fa-item-shell"));
        var moving = Assert.Single(f.Shell.Selected);
        f.Key(PhysicalKey.KeyX, KeyModifiers.Control);
        Assert.Contains(moving.Name, f.First("fa-moving-bar").TextContent);
        f.View.Click(f.Named(Texts.Cancel));
        Assert.DoesNotContain(f.View.Elements, e => e.HasClass("fa-moving-bar"));
        Assert.Same(expected, moving.Group);
        f.View.Click(f.Named(Texts.GoToRootGroup));
        Assert.Null(f.Shell.CurrentGroup);
    }

    [Fact]
    public void StandardWorkshopAndReferenceKeepTheirOwnControls()
    {
        WorkshopVpkAddon? workshop = null;
        RefAddonNode? reference = null;
        using var f = new Fixture(setup: session =>
        {
            using var hold = session.Library.BlockAutoCheck();
            workshop = AddonNode.Create<WorkshopVpkAddon>(session.Library);
            workshop.PublishedFileId = 3785109042;
            reference = AddonNode.Create<RefAddonNode>(session.Library);
            reference.SourceAddonId = workshop.Id;
        });
        f.Shell.Viewport.Select(f.Session.Library.Nodes.IndexOf(workshop!), false, false);
        f.View.Frame();
        Assert.NotNull(f.Named(Texts.Rename));
        Assert.NotNull(f.Named(Texts.OpenWorkshopPage));
        Assert.NotNull(f.Named(Texts.CheckRequiredItems));
        Assert.NotNull(f.Named(Texts.AutoUpdateStrategy));
        Assert.Contains(Texts.PublishedFileDetails, f.First("fa-inspector").TextContent);
        Assert.DoesNotContain(f.View.Elements, e => e.Id == "nonVpkArchiveSecurityWarningCard");
        Assert.DoesNotContain(f.View.Elements, e => e.AriaLabel == Texts.DownloadUpdateNow);
        f.Shell.Viewport.Select(f.Session.Library.Nodes.IndexOf(reference!), false, false);
        f.View.Frame();
        Assert.NotNull(f.Named(Texts.Set));
        Assert.NotNull(f.Named(Texts.SyncTags));
        Assert.NotNull(f.Named(Texts.SyncDependencies));
        Assert.DoesNotContain(f.View.Elements, e => e.AriaLabel == Texts.CheckRequiredItems);
    }

    [Fact]
    public void NonVpkInspectorIsReadOnlyAndCopiesBeforeAutoRemoval()
    {
        WorkshopVpkAddon? w = null;
        byte[] bytes = [0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x00, 0x00, 0xAB, 0xCD];
        using var f = new Fixture(setup: session =>
        {
            using var hold = session.Library.BlockAutoCheck();
            w = AddonNode.Create<WorkshopVpkAddon>(session.Library);
            w.PublishedFileId = 3785109042;
            Directory.CreateDirectory(w.FullFilePath);
            var original = Path.Join(w.FullFilePath, "retained.vpk");
            File.WriteAllBytes(original, bytes);
            w.SetProblem(new AddonDownloadFailedProblem(w)
            {
                Url = "https://cdn.steamusercontent.com/ugc/11798054166366614968/TEST/",
                FilePath = original, Exception = new WorkshopNonVpkArchiveException("ZIP", "zip")
            });
        });
        Assert.True(w!.IsNonVpkArchiveOnly);
        f.Shell.Viewport.Select(f.Session.Library.Nodes.IndexOf(w), false, false);
        f.View.Frame();
        var warning = Assert.Single(f.View.Elements, e => e.Id == "nonVpkArchiveSecurityWarningCard");
        var style = warning.ComputedStyle!;
        Assert.Equal(Color.Parse("#3D2424"), style.ResolveColor(style.BackgroundColor));
        Assert.Contains(Texts.WorkshopNonVpkArchiveSecurityWarningTitle, warning.TextContent);
        Assert.Contains(Texts.WorkshopNonVpkArchiveSecurityWarningBody, warning.TextContent);
        Assert.Equal(new[] { string.Format(Texts.SaveAsArchiveFormat, "ZIP"), Texts.ShowInFileExplorer, Texts.OpenWorkshopPage, Texts.RemoveFromLibrary },
            f.View.Elements.Where(e => e.HasClass("fa-action-btn")).Select(e => e.AriaLabel));
        Assert.DoesNotContain(f.View.Elements, e => e.AriaLabel == Texts.Rename);
        var path = Path.Join(f.Session.Profile.RootDirectory, "saved.zip");
        var save = f.Shell.SaveArchive(w, path);
        f.View.Until(() => save.IsCompleted);
        Assert.True(save.IsCompletedSuccessfully, save.Exception?.ToString());
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.False(w.IsValid);
    }

    [Fact]
    public void SandboxDropPromptsForRealLegacyZipNameAndImportsChosenPath()
    {
        using var windows = new PhaseThreeRouter();
        using var f = new Fixture(router: windows);
        var zip = Path.Combine(f.Session.Profile.RootDirectory, "legacy.ZiP");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using (var file = File.Create(zip))
        using (var archive = new ZipArchive(file, ZipArchiveMode.Create, false, Encoding.GetEncoding(936)))
        using (var entry = archive.CreateEntry("武器.VpK").Open())
            entry.Write([1, 2, 3]);
        var data = new DataTransfer { Files = [HeadlessStorageFile.FromTempPath(zip)] };
        var window = f.View.Window;
        var rect = f.First("fa-panel-frame").GetBoundingClientRect();
        var p = new Point(rect.Left + 20, rect.Top + 30);
        Assert.Equal(DragDropEffects.Copy, window.SendDragEnter(data, p));
        f.View.Frame();
        Assert.NotNull(f.First("fa-drop-overlay"));
        Assert.Equal(DragDropEffects.Copy, window.SendDragOver(data, p));
        Assert.Equal(DragDropEffects.Copy, window.SendDrop(data, p));
        f.View.Until(() => f.Shell.EncodingPrompt != null);
        var options = f.Shell.EncodingPrompt!.Options;
        Assert.Contains(options, o => o.CodePage == 936 && o.Path == "武器.VpK");
        Assert.True(options.Count > 1);
        f.View.Until(() => windows.Get<ZipNameDialog>() != null);
        using var picker = new HeadlessView(windows.Get<ZipNameDialog>()!);
        Assert.Single(picker.Elements, e => e.Id == "zipFilenameEncodingPicker");
        var choice = options[0];
        picker.Click(picker.Elements.First(e => e.AriaLabel == Texts.Confirm));
        f.View.Until(() => windows.Get<AddonImportResultWindow>() != null);
        using var results = new HeadlessView(windows.Get<AddonImportResultWindow>()!);
        Assert.Contains(results.Elements, e => e.Id == "addonImportResultWindow");
        var imported = Assert.Single(f.Session.Library.GetDescendants().OfType<LocalVpkAddon>(),
            n => n.Group?.Name == "legacy" && n.Name == Path.GetFileNameWithoutExtension(choice.Path));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(imported.FullFilePath));
        Assert.DoesNotContain(f.View.Elements, e => e.HasClass("fa-drop-overlay"));
    }

    [Fact]
    public void AnnouncementsCanBeCollapsedRememberedAndReplayed()
    {
        using var f = new Fixture(setup: session => File.WriteAllText(Path.Join(session.Profile.CacheDirectory, "announcements.json"),
            """{"schemaVersion":1,"announcements":[{"id":"phase-1","enabled":true,"titleEn":"News","bodyEn":"Release notes","severity":"warning"}]}"""));
        Assert.Contains("Release notes", f.First("fa-banner").TextContent);
        f.View.Click(f.Named(Texts.Details));
        Assert.DoesNotContain("Release notes", f.First("fa-banner").TextContent);
        f.View.Click(f.Named(Texts.DismissAnnouncement));
        Assert.DoesNotContain(f.View.Elements, e => e.HasClass("fa-banner"));
        f.Shell.ReadAnnouncements(false);
        f.View.Frame();
        Assert.DoesNotContain(f.View.Elements, e => e.HasClass("fa-banner"));
        f.Shell.ReadAnnouncements(true);
        f.View.Frame();
        Assert.Contains("Release notes", f.First("fa-banner").TextContent);
    }

    [Fact]
    public void QuickFilterFlattensAndResetRestoresGroupsAndPersistsVisibility()
    {
        using var f = new Fixture();
        Assert.Equal(6, f.View.Elements.Count(e => e.HasClass("fa-qchip")));
        f.View.Click(f.Named(Texts.QuickFilterLocal));
        f.View.Until(() => !f.Shell.Searching);
        Assert.True(f.Shell.Flattened);
        Assert.Equal(16, f.Shell.ResultCount);
        f.View.Click(f.Named(Texts.QuickFilterReset));
        Assert.False(f.Shell.Flattened);
        Assert.Equal(8, f.Shell.ResultCount);
        f.View.Click(f.Named(Texts.SearchAndFilterOptions));
        Assert.NotNull(f.First("fa-options"));
        f.State.ShowQuickFilters = false;
        f.State.NotifyChanged();
        f.View.Frame();
        var persisted = new AppState();
        persisted.LoadQuickFilters(f.Session.Profile);
        Assert.False(persisted.ShowQuickFilters);
    }

    [Fact]
    public void AnUndoAtSevenSecondsRestoresTheSameNodeAndSelection()
    {
        using var f = new Fixture();
        var node = f.Session.Library.Nodes[0];
        var operation = f.Shell.QueueDeletion([node], DeletionMode.Permanent);
        f.View.Frame();
        Assert.True(node.IsPendingDeletion);
        f.View.Advance(TimeSpan.FromSeconds(7));
        Assert.False(operation.IsCompleted);
        var toast = f.First("fa-toast");
        f.View.Click(Assert.Single(toast.Children.Single(e => e.HasClass("fa-toast-row")).Children, e => e.HasClass("fa-toast-action")));
        f.View.Until(() => operation.IsCompleted);
        Assert.True(operation.IsCompletedSuccessfully, operation.Exception?.ToString());
        Assert.True(node.IsValid);
        Assert.False(node.IsPendingDeletion);
        Assert.Same(node, Assert.Single(f.Shell.Selected));
    }

    [Fact]
    public void PushColorsAndControlPFollowTheSandboxDeployment()
    {
        using var f = new Fixture(1, true, session =>
        {
            var local = Assert.Single(session.Library.GetDescendants().OfType<LocalVpkAddon>());
            Directory.CreateDirectory(Path.GetDirectoryName(local.FullFilePath)!);
            File.WriteAllBytes(local.FullFilePath, [1, 2, 3]);
        });
        Assert.False(f.First("fa-push-main").HasClass("push-dirty"));
        f.View.Click(f.First("fa-enable-hit"));
        f.View.Until(() => f.Shell.IsPushDirty);
        Assert.True(f.First("fa-push-main").HasClass("push-dirty"));
        f.View.Click(f.First("fa-enable-hit"));
        f.View.Until(() => !f.Shell.IsPushDirty);
        f.State.AutoPushMode = true;
        f.State.NotifyChanged();
        f.View.Until(() => f.Shell.AutoPush.Verified);
        Assert.True(f.First("fa-push-main").HasClass("auto-tone"));
        f.View.Click(f.First("fa-push-side"));
        Assert.True(f.First("fa-push-side").HasClass("auto-paused"));
        Assert.Equal(AutoPushPause.User, f.Shell.AutoPush.Pause);
        f.View.Click(f.First("fa-push-side"));
        f.View.Until(() => f.Shell.AutoPush.Phase == AutoPushPhase.Idle);
        f.View.Click(f.First("fa-enable-hit"));
        Assert.Equal(AutoPushPhase.Debouncing, f.Shell.AutoPush.Phase);
        f.First("fa-list-viewport").Focus();
        f.Key(PhysicalKey.KeyP, KeyModifiers.Control);
        f.View.Until(() => f.Shell.AutoPush.Verified && f.Shell.AutoPush.Phase == AutoPushPhase.Idle);
        Assert.Equal(1, f.Shell.PushRequests);
        Assert.Contains("fireaxe_link_1.vpk", File.ReadAllText(GamePathUtils.GetAddonListPath(f.Session.GamePath)));
        Assert.True(f.Shell.HasPushSnapshot);
    }

    [Fact]
    public void PushShortcutUsesTheSameCommandAndAutoModePublishesStatus()
    {
        using var f = new Fixture();
        Assert.Equal(2000, f.State.AutoPushDelay);
        f.First("fa-list-viewport").Focus();
        f.Key(PhysicalKey.KeyP, KeyModifiers.Control);
        Assert.Equal(1, f.Shell.PushRequests);
        f.State.AutoPushMode = true;
        f.State.NotifyChanged();
        f.View.Frame();
        Assert.True(f.Shell.AutoPush.Enabled);
        Assert.Contains(f.View.Elements, e => e.Id == "autoPushStatus");
        Assert.NotNull(f.First("fa-push-side"));
    }
}
