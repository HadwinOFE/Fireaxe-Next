using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.AwAUIApp.Theme;
using FireAxe.AwAUIApp.Views;
using FireAxe.Resources;
using FireAxe.Views;
using Xunit;

namespace FireAxe.AwAUIApp.Tests;

public sealed class PhaseSevenETests : IDisposable
{
    private readonly bool _english = AppLocalization.IsEnglish;
    private readonly TestProfile _profile = new();
    private readonly LibrarySession _session;
    private readonly AppState _state = new() { Animations = false };
    private readonly ToolWindowManager _router;
    private readonly IDisposable _hold;

    public PhaseSevenETests()
    {
        AppLocalization.SetEnglish(false);
        _session = LibrarySession.OpenSandbox(_profile.Paths, 1, new PhaseTwoATests.WorkshopHandler());
        _hold = _session.Library.BlockAutoCheck();
        _router = new(_state, null, _profile.Paths);
    }

    public void Dispose()
    {
        _hold.Dispose();
        _session.Dispose();
        _profile.Dispose();
        AppLocalization.SetEnglish(_english);
    }

    private static Element[] All(HeadlessView view, string css) => view.Elements.Where(e => e.HasClass(css)).ToArray();
    private static Element One(HeadlessView view, string css) => Assert.Single(All(view, css));

    private static void WideRows(HeadlessView view)
    {
        var list = One(view, "fa-tool-list");
        Assert.True(list.HasClass("aw-items-repeater--plain"));
        var bounds = list.GetBoundingClientRect();
        var rows = All(view, "fa-tool-row");
        Assert.NotEmpty(rows);
        Assert.All(rows, row =>
        {
            var rect = row.GetBoundingClientRect();
            Assert.InRange(bounds.Width - rect.Width, 0, 36);
            Assert.InRange(bounds.Right - rect.Right, 0, 24);
        });
    }

    private static void Square(Element element, int size)
    {
        var rect = element.GetBoundingClientRect();
        Assert.Equal(size, rect.Width);
        Assert.Equal(size, rect.Height);
    }

    [Fact]
    public void LibraryTreeKeepsCountsBesideShortNamesAndActionsOnRight()
    {
        var root = _session.Library;
        var group = AddonNode.Create<AddonGroup>(root);
        group.IsEnabled = false;
        var a = AddonNode.Create<LocalVpkAddon>(root);
        var b = AddonNode.Create<LocalVpkAddon>(root);
        var c = AddonNode.Create<LocalVpkAddon>(root, group);
        a.Name = "A";
        b.Name = "B";
        c.Name = "C";
        a.IsEnabled = c.IsEnabled = true;
        b.IsEnabled = false;
        b.AddDependentAddon(a.Id);
        c.AddDependentAddon(a.Id);
        a.AddDependentAddon(Guid.NewGuid());
        using var thumbs = new ThumbnailCacheService();
        using var tree = new AddonDependencyTreeWindow(new(_session, _state, thumbs, _ => { }, _router));
        using var view = new HeadlessView(tree);
        view.Click(All(view, "fa-branch").First());
        WideRows(view);
        var right = One(view, "fa-tool-list").GetBoundingClientRect().Right;
        Assert.All(All(view, "fa-dependency-actions"), x => Assert.InRange(right - x.GetBoundingClientRect().Right, 0, 38));
        foreach (string css in new[] { "status-on", "status-off", "status-blocked", "status-missing" })
        {
            var badge = All(view, css).First();
            Assert.True(badge.HasClass("fa-badge"));
            Assert.InRange(badge.GetBoundingClientRect().Height, 19, 21);
        }
        Square(All(view, "fa-missing-preview").First(), 44);
        var branch = All(view, "fa-branch").First();
        Square(branch, 24);
        var icon = Assert.Single(branch.Children).GetBoundingClientRect();
        var box = branch.GetBoundingClientRect();
        Assert.InRange(icon.Left - box.Left, 4, 6);
        Assert.InRange(icon.Top - box.Top, 4, 6);
        var title = All(view, "fa-dependency-title").First(e => e.TextContent == "A").GetBoundingClientRect();
        Assert.Contains(All(view, "badge-neutral"), e => e.GetBoundingClientRect().Left - title.Right is >= 4 and <= 9
            && Math.Abs(e.GetBoundingClientRect().Top - title.Top) < 6);
        Assert.Contains(tree.Model.VisibleRows, r => !r.HasPathText);
        Assert.Equal(tree.Model.VisibleRows.Count(r => r.HasPathText), All(view, "fa-dependency-path").Length);
    }

    private WorkshopDependencyWindow Workshop(ulong id)
    {
        _session.Settings.SaveVerifiedKey(new string('A', 32));
        _session.ApplySettings();
        return new(_session, _state, _router, id, null, null, false, _ => { });
    }

    [Theory]
    [InlineData(102, false)]
    [InlineData(104, true)]
    public void SingleCardAndDiscoveryHaveStablePreviewSlots(int id, bool warning)
    {
        var dialog = Workshop((ulong)id);
        using var view = new HeadlessView(dialog);
        view.Until(() => dialog.Model != null);
        Assert.True(dialog.Selecting);
        Assert.DoesNotContain(view.Elements, e => e.TextContent == "下一步 (3)");
        One(view, "fa-single-entry");
        Assert.Empty(All(view, "fa-tool-list"));
        Square(One(view, "fa-workshop-preview"), 56);
        var toggle = view.Elements.First(e => e.AriaLabel == Texts.DiscoveryViewDetails);
        Assert.InRange(toggle.GetBoundingClientRect().Left, 0, 30);
        view.Click(toggle);
        WideRows(view);
        Square(One(view, warning ? "fa-missing-preview" : "fa-workshop-preview"), 44);
        var stages = All(view, "fa-stage");
        Assert.Equal(6, stages.Length);
        var width = One(view, "fa-stage-card").GetBoundingClientRect().Width;
        Assert.All(stages, stage =>
        {
            var rect = stage.GetBoundingClientRect();
            Assert.InRange(width / 6 - rect.Width, 0, 5);
            Assert.Equal(stages[0].GetBoundingClientRect().Height, rect.Height);
        });
        Assert.All(All(view, "fa-stage-dot"), dot => Square(dot, 18));
        var history = All(view, "clickable").First(e => e.HasClass("fa-stage"));
        var events = dialog.Progress.Stages.First(s => s.Title == history.AriaLabel).History;
        view.Click(history);
        Assert.Equal(events, All(view, "fa-log-line").Select(e => e.TextContent));
        view.Click(history);
        Assert.Equal(dialog.Progress.LogLines, All(view, "fa-log-line").Select(e => e.TextContent));
        view.Window.TypeKey(PhysicalKey.Escape);
        view.Frame();
        Assert.True(dialog.Selecting);
    }

    [Fact]
    public void MultipleInstalledMatchesHaveRoomBelowEntry()
    {
        for (int i = 0; i < 2; i++) AddonNode.Create<WorkshopVpkAddon>(_session.Library).PublishedFileId = 102;
        var installed = AddonNode.Create<WorkshopVpkAddon>(_session.Library);
        installed.PublishedFileId = 103;
        installed.Name = string.Concat(Enumerable.Repeat("较长的本地模组名称", 6));
        var dialog = Workshop(101);
        using var view = new HeadlessView(dialog);
        view.Until(() => dialog.Model != null);
        WideRows(view);
        Assert.Equal(3, All(view, "fa-workshop-preview").Length);
        Assert.All(All(view, "fa-workshop-preview"), slot => Square(slot, 52));
        Assert.InRange(view.Elements.First(e => e.AriaLabel == Texts.DiscoveryViewTree).GetBoundingClientRect().Left, 0, 30);
        var right = One(view, "fa-tool-list").GetBoundingClientRect().Right;
        Assert.All(All(view, "fa-entry-meta"), e => Assert.InRange(right - e.GetBoundingClientRect().Right, 0, 38));
        var choice = One(view, "fa-entry-choice").GetBoundingClientRect();
        var row = All(view, "fa-entry")[1].GetBoundingClientRect();
        Assert.True(choice.Width > row.Width - 30 && choice.Height >= 28);
        Assert.InRange(choice.Bottom, row.Top + 85, row.Bottom);
        Assert.True(choice.Top >= All(view, "fa-entry-main")[1].GetBoundingClientRect().Bottom);
        view.Window.Resize(new Size(720, 700), 1);
        view.Frame();
        var status = All(view, "fa-entry-status")[2].GetBoundingClientRect();
        Assert.True(status.Height > 24, status.ToString());
        Assert.True(status.Right < All(view, "fa-entry-meta")[2].GetBoundingClientRect().Left);
        Assert.True(status.Bottom <= All(view, "fa-entry")[2].GetBoundingClientRect().Bottom);
    }

    [Theory]
    [InlineData(false, "#E53E3E")]
    [InlineData(true, "#E84C47")]
    public void DangerConfirmationUsesThemeRed(bool dark, string expected)
    {
        _state.Dark = dark;
        using var view = new HeadlessView(new FireAxeDialogContent(_state, "Title", "Body", FireAxeDialogSemantic.Danger, _ => { }));
        var button = Assert.Single(All(view, "fa-dialog-btn"), e => e.HasClass("danger"));
        var style = button.ComputedStyle!;
        Assert.Equal(Color.Parse(expected), style.ResolveColor(style.BackgroundColor));
        Assert.Equal(Color.Parse("#FFFFFF"), style.ResolveColor(style.Color));
    }

    [Fact]
    public void LongSettingsHelpWrapsWithinViewportAndConsumesEscape()
    {
        var settings = new SettingsWindowView(_session, _state, () => { }, () => false);
        using var view = new HeadlessView(settings);
        view.Window.Resize(new Size(520, 640), 1);
        view.Frame();
        var ring = All(view, "fa-help-ring").First(e => e.AriaLabel == Texts.TileVirtualizationHelpTitle);
        var scroll = One(view, "fa-tool-scroll");
        scroll.ScrollController!.JumpTo(0, ring.GetBoundingClientRect().Top - 300);
        view.Frame();
        var rect = ring.GetBoundingClientRect();
        view.Pointer(RawPointerEventType.Move, new Point(rect.Left + 8, rect.Top + 8), PointerButtons.None, PointerButtons.None);
        view.Advance(TimeSpan.FromMilliseconds(200));
        Assert.Empty(All(view, "fa-help-card"));
        view.Advance(TimeSpan.FromMilliseconds(140));
        view.Frame();
        One(view, "fa-help-card");
        view.Pointer(RawPointerEventType.Move, new Point(2, 2), PointerButtons.None, PointerButtons.None);
        view.Frame();
        Assert.Empty(All(view, "fa-help-card"));
        ring.Focus();
        view.Advance(TimeSpan.FromMilliseconds(400));
        view.Frame();
        Assert.Same(ring, view.Root.FocusManager.FocusedElement);
        var card = One(view, "fa-help-card").GetBoundingClientRect();
        Assert.InRange(card.Width, 180, 324);
        Assert.True(card.Left >= 0 && card.Right <= view.Root.ViewportSize.Width && card.Height > 50);
        Assert.Equal(Texts.TileVirtualizationHelpTitle, One(view, "fa-help-title").TextContent);
        var body = One(view, "fa-help-body");
        Assert.Equal(Texts.TileVirtualizationHelp, body.TextContent);
        Assert.True(body.GetBoundingClientRect().Height >= 40);
        view.Window.TypeKey(PhysicalKey.Escape);
        view.Frame();
        Assert.Empty(All(view, "fa-help-card"));
        Assert.True(view.Window.IsVisible);
        Assert.True(settings.IsMounted);
        Assert.Contains(ring, view.Elements);
        Assert.Contains(".aw-tooltip[part=\"content\"] { max-width: 320px; white-space: pre-wrap; overflow-wrap: anywhere;", FireAxeTheme.Css);
    }
}
