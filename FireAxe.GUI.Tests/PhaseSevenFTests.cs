using AwAUI;
using AwAUI.Themes.Fluent;
using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.AwAUIApp.Services;
using FireAxe.AwAUIApp.Views;
using FireAxe.Resources;
using Xunit;
using C = AwAUI.Controls;

namespace FireAxe.AwAUIApp.Tests;

public sealed class PhaseSevenFTests : IDisposable
{
    private readonly bool _english = AppLocalization.IsEnglish;
    private readonly TestProfile _profile = new();
    private readonly LibrarySession _session;
    private readonly AppState _state = new() { Animations = false };
    private readonly IDisposable _hold;

    public PhaseSevenFTests()
    {
        AppLocalization.SetEnglish(false);
        _session = LibrarySession.OpenSandbox(_profile.Paths, 1, new PhaseTwoATests.WorkshopHandler());
        _hold = _session.Library.BlockAutoCheck();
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

    private SettingsWindowView Settings() => new(_session, _state, () => { }, () => false);

    [Fact]
    public void OnlyTheHelpCardPaintsASurface()
    {
        using var view = new HeadlessView(Settings());
        All(view, "fa-help-ring").First().Focus();
        view.Frame();
        var shell = One(view, "aw-popup");
        Assert.Equal("content", shell.GetAttribute("part"));
        Assert.True(shell.HasClass("fa-tip-popup"));
        var style = shell.ComputedStyle!;
        Assert.Equal(0, style.ResolveColor(style.BackgroundColor).A);
        foreach (var edge in new[] { "top", "right", "bottom", "left" })
        {
            Assert.Equal("0px", style.GetPropertyValueText($"padding-{edge}"));
            Assert.Equal("0px", style.GetPropertyValueText($"border-{edge}-width"));
        }
        Assert.Equal("none", style.GetPropertyValueText("box-shadow"));
        Assert.Equal("none", style.GetPropertyValueText("pointer-events"));
        var card = One(view, "fa-help-card").ComputedStyle!;
        Assert.Equal(1, card.ResolveColor(card.BackgroundColor).A);
        Assert.Equal(1, card.BorderTopWidth);
        Assert.Equal("12px", card.GetPropertyValueText("border-top-left-radius"));
        Assert.NotEqual("none", card.GetPropertyValueText("box-shadow"));
    }

    [Fact]
    public void ClickingHoveredHelpDoesNotDismissOrPinIt()
    {
        var settings = Settings();
        using var view = new HeadlessView(settings);
        var rings = All(view, "fa-help-ring");
        var ring = rings.First();
        var rect = ring.GetBoundingClientRect();
        void Move(Point point) => view.Pointer(RawPointerEventType.Move, point, PointerButtons.None, PointerButtons.None);
        Move(new Point(rect.Left + 8, rect.Top + 8));
        view.Advance(TimeSpan.FromMilliseconds(340));
        view.Frame();
        One(view, "fa-help-card");
        view.Click(ring);
        One(view, "fa-help-card");
        Move(new Point(2, 2));
        Assert.Empty(All(view, "fa-help-card"));
        rings[1].Focus();
        view.Frame();
        One(view, "fa-help-card");
        view.Window.TypeKey(PhysicalKey.Escape);
        view.Frame();
        Assert.Empty(All(view, "fa-help-card"));
        Assert.True(view.Window.IsVisible && settings.IsMounted);
    }

    private static IEnumerable<Element> Tree(Element element) =>
        element.Children.SelectMany(Tree).Prepend(element);

    [Fact]
    public void MetadataCardsUseInlineSwitchesAndPriorityOnlyInCombo()
    {
        using var view = new HeadlessView(Settings());
        Element[] Card(string title)
        {
            var card = Assert.Single(All(view, "fa-settings-card"), c => Tree(c).Any(e => e.TextContent == title));
            var nodes = Tree(card).ToArray();
            Assert.DoesNotContain(nodes, e => e.HasClass("fa-settings-divider") || e.AriaLabel == Texts.MoveUp ||
                e.AriaLabel == Texts.MoveDown || e.HasClass("aw-checkbox"));
            return nodes;
        }
        var key = Card(Texts.SteamApiKey);
        Assert.Contains(key, e => e.Id == "steamApiKeyTextBox");
        Assert.Contains(key, e => e.AriaLabel == Texts.GetSteamApiKey && e.HasClass("fa-key-link"));
        Assert.Contains(key, e => e.AriaLabel == Texts.TestSteamApiKey);
        var official = Card(Texts.MetadataOfficialTitle);
        Assert.Contains(official, e => e.HasClass("status-on") && e.TextContent == Texts.MetadataAlwaysEnabled);
        Assert.DoesNotContain(official, e => e.Role == Role.Button);

        void CheckSource(string title, string hint, Func<bool> enabled)
        {
            var nodes = Card(title);
            var toggle = Assert.Single(nodes, e => e.HasClass("fa-switch") && e.AriaLabel == title);
            Assert.True(toggle.HasClass("aw-toggle-switch"));
            Assert.Contains(toggle.Parent!.Children, e => e.AriaLabel == Texts.ProxyTest);
            Assert.Contains(nodes, e => e.HasClass("fa-tool-muted") && e.TextContent == hint &&
                e.Parent!.HasClass("fa-settings-card"));
            var scroll = One(view, "fa-tool-scroll").ScrollController!;
            scroll.JumpTo(0, scroll.OffsetY + toggle.GetBoundingClientRect().Top - 300);
            view.Frame();
            bool before = enabled();
            view.Click(toggle);
            Assert.Equal(!before, enabled());
        }
        CheckSource(Texts.MetadataAnonymous, Texts.MetadataAnonymousHint, () => _session.Settings.IsSteamAnonymousWorkshopMetadataEnabled);
        CheckSource(Texts.ThirdPartyWorkshopMetadata, Texts.MetadataThirdPartyHint, () => _session.Settings.IsThirdPartyWorkshopMetadataEnabled);
    }

    [Theory]
    [InlineData(false, "#3370FF", "#FFFFFF", "#E5E6EB")]
    [InlineData(true, "#4C82FF", "#2A2A2B", "#484849")]
    public void FluentControlsAndOverlayInheritTokens(bool dark, string accent, string surface, string border)
    {
        using var view = new HeadlessView(new Div
        {
            Class = dark ? "fa-root dark" : "fa-root light",
            Children =
            {
                new C.ComboBox { ItemsSource = new[] { "A" } }, new C.CheckBox(), new C.ProgressBar(),
                new C.Popup { IsOpen = true, AutoFocus = false, AnchorRect = new Rect(10, 10, 10, 10),
                    Children = new NodeList([new TextBlock("overlay")]) }
            }
        });
        FluentTheme.SetVariant(view.Root, dark ? FluentThemeVariant.Dark : FluentThemeVariant.Light);
        view.Frame();
        foreach (var css in new[] { "aw-combobox", "aw-checkbox", "aw-progressbar", "aw-popup" })
        {
            var style = One(view, css).ComputedStyle!;
            Assert.Equal(accent, style.GetCustomPropertyText("--aw-accent"));
            Assert.Equal(surface, style.GetCustomPropertyText("--aw-surface"));
            Assert.Equal(border, style.GetCustomPropertyText("--aw-border"));
            Assert.Equal("8px", style.GetCustomPropertyText("--aw-radius"));
            Assert.Contains("Microsoft YaHei UI", style.GetCustomPropertyText("--aw-font-family"));
            Assert.Equal("13.5px", style.GetCustomPropertyText("--aw-font-size"));
        }
    }
}
