using FireAxe.Views;
using System.Globalization;
using AwAUI;
using AwAUI.UI;
using FireAxe.AwAUIApp.Services;
using FireAxe.AwAUIApp.Theme;
using FireAxe.AwAUIApp.Views;
using FireAxe.Resources;
using Xunit;

namespace FireAxe.AwAUIApp.Tests;

public sealed class ComponentTests : IDisposable
{
    private readonly CultureInfo _current = CultureInfo.CurrentUICulture;
    private readonly CultureInfo? _default = CultureInfo.DefaultThreadCurrentUICulture;
    private readonly CultureInfo? _resources = Texts.Culture;
    private readonly bool _english = AppLocalization.IsEnglish;

    public void Dispose()
    {
        AppLocalization.SetEnglish(_english);
        CultureInfo.CurrentUICulture = _current;
        CultureInfo.DefaultThreadCurrentUICulture = _default;
        Texts.Culture = _resources;
    }

    [Fact]
    public void CompiledFooterAdoptsChangedPropsWithoutRemounting()
    {
        var parent = new FooterHost();
        using var view = new HeadlessView(parent);
        var footer = Assert.Single(view.Elements, e => e.HasClass("fa-statusbar"));
        Assert.Contains("Ready", footer.TextContent);
        Assert.Contains("Sandbox", footer.TextContent);
        view.Click(view.Elements.First(e => e.HasClass("fa-status-btn")));
        Assert.Same(footer, Assert.Single(view.Elements, e => e.HasClass("fa-statusbar")));
        Assert.Contains("Checked", footer.TextContent);
        Assert.DoesNotContain("Ready", footer.TextContent);
    }

    [Fact]
    public void HotSwitchChangesCurrentThreadDefaultAndExistingResources()
    {
        foreach (bool english in new[] { false, true, false })
        {
            AppLocalization.SetEnglish(english);
            string language = english ? "en" : "zh-Hans";
            Assert.Equal(language, CultureInfo.CurrentUICulture.Name);
            Assert.Equal(language, CultureInfo.DefaultThreadCurrentUICulture?.Name);
            Assert.Equal(language, Texts.Culture.Name);
            Assert.Equal(english ? "File" : "文件", Texts.File);
            Assert.Equal(english ? "Security Warning" : "安全风险提示", Texts.WorkshopNonVpkArchiveSecurityWarningTitle);
            Assert.Contains(english ? "malicious executables" : "恶意可执行文件", Texts.WorkshopNonVpkArchiveSecurityWarningBody);
        }
    }

    [Fact]
    public void DarkAndLightTokensResolveInTheMountedShell()
    {
        var surface = new ThemeSurface();
        using var view = new HeadlessView(surface);
        foreach (bool dark in new[] { true, false, true })
        {
            surface.SetDark(dark);
            FireAxeTheme.ApplyVariant(view.Root.Host, dark);
            view.Frame();
            var root = Assert.Single(view.Elements, e => e.HasClass("fa-root"));
            var style = Assert.IsType<AwAUI.Css.ComputedStyle>(root.ComputedStyle);
            Assert.Equal(Color.Parse(dark ? "#232324" : "#FFFFFF"), style.ResolveColor(style.BackgroundColor));
            Assert.Equal(Color.Parse(dark ? "#E5E6EB" : "#1D2129"), style.ResolveColor(style.Color));
            Assert.Equal(dark ? "#4C82FF" : "#3370FF", style.GetCustomPropertyText("--fa-accent")?.Trim(), ignoreCase: true);
        }
    }

    [Fact]
    public void MergedCornersHandleLShapesRowBoundariesAndAnIncompleteLastRow()
    {
        var indices = new HashSet<int> { 0, 1, 2 };
        Assert.Equal(new TileRadii(15, 0, 0, 0), SelectionCornerGeometry.ForSelectedIndex(0, indices, 2, 4));
        Assert.Equal(new TileRadii(0, 15, 15, 0), SelectionCornerGeometry.ForSelectedIndex(1, indices, 2, 4));
        Assert.Equal(new TileRadii(0, 0, 15, 15), SelectionCornerGeometry.ForSelectedIndex(2, indices, 2, 4));
        var corner = Assert.Single(SelectionCornerGeometry.ConcaveVertices(indices, 2, 4));
        Assert.Equal(new SelectionCornerGeometry.ConcaveVertex(1, 1, 1, 1, true), corner);
        Assert.False(Assert.Single(SelectionCornerGeometry.ConcaveVertices(indices, 2, 3)).NotchHasItem);
        Assert.True(SelectionCornerGeometry.ForSelectedIndex(1, new HashSet<int> { 1, 2 }, 2, 4).IsFull);
        indices.Add(3);
        Assert.Empty(SelectionCornerGeometry.ConcaveVertices(indices, 2, 4));
    }

    [Fact]
    public void DisabledAnimationsKeepToastCountdownAndFocusPause()
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 5);
        var state = new AppState { Animations = false };
        var windows = new ToolWindowManager(state, null, profile.Paths);
        using var shell = new MainAppShell(session, state, windows, (_, _) => { });
        using var view = new HeadlessView(shell);
        Assert.Contains(view.Elements, e => e.HasClass("no-motion"));
        shell.Viewport.Select(0, false, false);
        var group = Assert.IsType<AddonGroup>(Assert.Single(shell.Selected));
        var enabled = group.IsEnabled;
        shell.Recursive(!enabled, true);
        view.Frame();
        var toast = Assert.Single(view.Elements, e => e.HasClass("fa-toast"));
        view.Advance(TimeSpan.FromSeconds(3));
        Assert.True(toast.Focus());
        view.Advance(TimeSpan.FromSeconds(10));
        Assert.Contains(toast, view.Elements);
        view.Root.FocusManager.ClearFocus();
        view.Advance(TimeSpan.FromSeconds(4));
        Assert.Contains(toast, view.Elements);
        view.Advance(TimeSpan.FromSeconds(1));
        Assert.DoesNotContain(view.Elements, e => e.HasClass("fa-toast"));

        shell.Resize(760, 500);
        view.Frame();
        shell.Recursive(enabled, true);
        view.Frame();
        Assert.DoesNotContain(view.Elements, e => e.HasClass("fa-toast"));
        var footer = Assert.Single(view.Elements, e => e.HasClass("fa-statusbar"));
        Assert.Contains(Texts.UndoRecursive, footer.TextContent);
        view.Advance(TimeSpan.FromSeconds(8));
        Assert.DoesNotContain(Texts.UndoRecursive, footer.TextContent);
    }

    [Fact]
    public void ShellFiltersAndSelectsASyntheticGroupThroughHeadlessInput()
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 13);
        Assert.Equal(13, session.Library.Nodes.OfType<AddonGroup>().Sum(g => g.Children.Count));
        var state = new AppState { Animations = false };
        var windows = new ToolWindowManager(state, null, profile.Paths);
        using var shell = new MainAppShell(session, state, windows, (_, _) => { });
        using var view = new HeadlessView(shell);
        Assert.True(shell.RealizedRows > 0);
        Assert.Equal(8, view.Elements.Count(e => e.HasClass("fa-item-shell")));
        var input = Assert.Single(view.Elements.OfType<InputElement>());
        Assert.True(input.Focus());
        view.Window.TypeText("Weapons");
        view.Advance(TimeSpan.FromMilliseconds(501));
        view.Until(() => !shell.Searching && shell.ResultCount == 1);
        var tile = Assert.Single(view.Elements, e => e.HasClass("fa-item-shell"));
        Assert.Contains("武器 Weapons", tile.TextContent);
        Assert.False(tile.HasClass("selected"));
        view.Click(tile);
        var selected = Assert.Single(view.Elements, e => e.HasClass("fa-item-shell") && e.HasClass("selected"));
        Assert.Contains("武器 Weapons", selected.TextContent);
    }
}

internal sealed partial class FooterHost : Component
{
    private bool _checked;
    protected override Node Build() => new StatusFooter
    {
        CheckLabel = "Check", RightText = "Sandbox", StatusText = _checked ? "Checked" : "Ready", OnCheckClick = Check
    };

    private void Check()
    {
        _checked = true;
        Invalidate();
    }
}

internal sealed partial class ThemeSurface : Component
{
    private readonly AppState _state = new();
    public void SetDark(bool dark)
    {
        _state.Dark = dark;
        Invalidate();
    }

    protected override Node Build() => new Div { Class = _state.RootClass };
}
