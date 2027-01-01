using AwAUI.Svg;
using AwAUI.Controls.Primitives;
using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.Resources;
using FireAxe.ViewModels;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

internal abstract partial class ToolWindowContent(AppState state) : Component, IAppWindowContent
{
    private readonly CancellationTokenSource _closed = new();
    protected AppState State => state;
    protected bool Disposed { get; private set; }
    protected CancellationToken Lifetime => _closed.Token;
    protected string? ErrorText;
    protected void Refresh() { if (!Disposed && IsMounted) Invalidate(); }
    protected void Post(Action work)
    {
        if (!Disposed) Root?.Host?.Dispatcher?.Post(() => { if (!Disposed) work(); });
    }
    private readonly Ref<Element> _body = new(), _defaultButton = new();
    private DialogAnimation? _animation;
    private bool _dialog;
    protected override void OnMount()
    {
        state.Changed += Refresh;
        Root?.RequestAfterLayout(() =>
        {
            if (Disposed || _body.Current is not { } surface) return;
            if (_dialog && state.Animations && HostWindow is { ShowActivated: true } window &&
                window.TryGetPlatformHandle() is { IsValid: true } && Root?.Clock is { } clock)
            {
                _animation = new DialogAnimation(clock, surface);
                _animation.Enter();
            }
            if (Root?.FocusManager.FocusedElement == null)
                (_defaultButton.Current ?? surface).Focus();
        });
    }
    protected override void OnUnmount() => Dispose();
    protected virtual void Cleanup() { }
    public void Dispose()
    {
        if (Disposed) return;
        Disposed = true;
        state.Changed -= Refresh;
        _animation?.Dispose();
        _closed.Cancel();
        Cleanup();
        _closed.Dispose();
    }

    protected async void Run(Func<Task> work)
    {
        if (Disposed) return;
        try { await work(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ErrorText = ObjectExplanationManager.Default.Get(ex, ExceptionExplanationScene.Notice); }
        Refresh();
    }

    protected static Div Box(string css, params Node[] nodes) => new() { Class = css, Children = new NodeList(nodes) };
    protected static TextBlock T(string? text, string css = "fa-value") => new(text ?? "") { Class = css };
    protected static Node Tip(string text, Node node) => new C.ToolTip { Content = text, Children = new NodeList([node is Div or Input ? node : Box("fa-tool-tip", node)]) };
    protected static Div ActionButton(string label, Action action, bool enabled = true, bool primary = false, Node? content = null)
    {
        var button = Box(!enabled ? "fa-action unavailable" : primary ? "fa-action primary" : "fa-action", content ?? T(label, ""));
        button.Role = Role.Button;
        button.AriaLabel = label;
        button.TabIndex = enabled ? 0 : -1;
        button.AriaDisabled = !enabled;
        button.OnClick = e => { e.StopPropagation(); if (enabled) action(); };
        button.OnKeyDown = e =>
        {
            if (e.Key is not ("Enter" or " ")) return;
            e.StopPropagation();
            e.PreventDefault();
            if (enabled) action();
        };
        return button;
    }
    protected static Node Combo(string label, string[] items, int index, Action<int> choose) => new C.ComboBox
    {
        AriaLabel = label, ItemsSource = items, SelectedIndex = index,
        SelectedIndexChanged = next => { if (next >= 0 && next < items.Length && next != index) choose(next); }
    };

    protected static Node Check(string label, bool value, Action<bool> change, bool enabled = true) =>
        Box("fa-inline", new C.CheckBox
        {
            AriaLabel = label, IsChecked = value, Disabled = !enabled,
            IsCheckedChanged = b => { if (enabled && b is bool next && next != value) change(next); }
        }, T(label));

    protected static Div SettingsHelpLabel(string caption, string? help, string? title = null)
    {
        var label = Box("fa-inline fa-grow", T(caption, "fa-value fa-help-caption"));
        if (!string.IsNullOrEmpty(help)) label.Children.Add(new SettingsHelpRing(title ?? caption, help) { Key = help });
        return label;
    }

    private sealed partial class SettingsHelpRing(string title, string help) : Component
    {
        private readonly Ref<Element> _ring = new();
        private IDisposable? _timer;
        private bool _hover, _keyboardFocus, _pointerDown, _open;

        private void Open()
        {
            _timer?.Dispose();
            _timer = null;
            if (_open) return;
            _open = true;
            Invalidate();
        }

        private void Close()
        {
            _timer?.Dispose();
            _timer = null;
            if (!_open) return;
            _open = false;
            Invalidate();
        }

        protected override void OnUnmount() => _timer?.Dispose();

        protected override Node Build()
        {
            var ring = Box("fa-help-ring", Icons.Make(Icons.Question, 12));
            ring.Ref = _ring;
            ring.TabIndex = 0;
            ring.Role = Role.Button;
            ring.AriaLabel = title;
            ring.OnPointerDown = e => { e.StopPropagation(); _pointerDown = true; };
            ring.OnPointerEnter = _ =>
            {
                _hover = true;
                _timer?.Dispose();
                if (!_open) _timer = Root!.Clock!.Schedule(TimeSpan.FromMilliseconds(300), Open);
            };
            ring.OnPointerLeave = _ => { _hover = _pointerDown = false; if (!_keyboardFocus) Close(); };
            ring.OnFocus = _ =>
            {
                if (_pointerDown)
                {
                    _pointerDown = false;
                    if (_hover) Open();
                    return;
                }
                _keyboardFocus = true;
                Open();
            };
            ring.OnBlur = _ => { _keyboardFocus = _pointerDown = false; if (!_hover) Close(); };
            ring.OnKeyDown = e =>
            {
                if (e.Key != "Escape" || (!_open && _timer == null)) return;
                e.StopPropagation();
                e.PreventDefault();
                Close();
            };
            var result = new Fragment { Children = { ring } };
            if (_open && _ring.Current is { } anchor)
            {
                int width = Math.Clamp((int)Math.Floor((Root?.ViewportSize.Width ?? 660) - 24), 180, 320);
                var card = Box("fa-help-card", T(title, "fa-help-title"), T(help, "fa-help-body"));
                card.Style = $"max-width: {width}px;";
                card.Role = Role.Tooltip;
                result.Children.Add(new C.Popup
                {
                    Class = "fa-tip-popup", DismissOnPointerDownOutside = false, DismissOnFocusOutside = false, DismissOnEscape = false,
                    AnchorRect = anchor.GetBoundingClientRect(), IsOpen = _open, AutoFocus = false,
                    Side = Side.Top, SideOffset = 8, AvoidCollisions = true, CollisionPadding = 12,
                    ZOrder = OverlayZOrder.Tooltip, IsOpenChanged = open => { if (!open) Close(); },
                    Children = new NodeList([card])
                });
            }
            return result;
        }
    }

    protected static Div Branch(string label, bool expanded, Action toggle)
    {
        var button = ActionButton(label, toggle, content: Icons.Make(expanded ? Icons.ArrowDown : Icons.ArrowRight, 14));
        button.Class = expanded ? "fa-branch expanded" : "fa-branch";
        return button;
    }

    protected static Div MissingPreview() => Box("fa-missing-preview", Icons.Make(Icons.Warning, 18));

    protected static Div DependencyCaption(string title, int count, string? subtitle)
    {
        var heading = Box("fa-dependency-heading", Tip(title, T(title, "fa-tool-clipped fa-dependency-title")));
        if (count > 0) heading.Children.Add(T(count.ToString(), "fa-badge badge-neutral"));
        var column = Box("fa-dependency-caption fa-grow", heading);
        if (!string.IsNullOrEmpty(subtitle))
            column.Children.Add(T(subtitle, "fa-tool-clipped fa-tool-muted fa-dependency-path"));
        return column;
    }

    protected static Div ToolWindowHeader(SvgDocument icon, string title, string? help = null, string? status = null, Node? action = null, string iconColor = "var(--fa-accent)")
    {
        var label = SettingsHelpLabel(title, help);
        label.Class = "fa-inline fa-grow fa-tool-title";
        var header = Box("fa-inline", Box("fa-tool-icon", Icons.Make(icon, 16, iconColor)), label);
        if (status != null) header.Children.Add(T(status, "fa-tool-badge"));
        if (action != null) header.Children.Add(action);
        return header;
    }

    protected Div WindowBody(params Node[] children)
    {
        var body = Box(state.RootClass + " fa-tool-body", children);
        body.Ref = _body;
        body.TabIndex = 0;
        if (!_dialog && !string.IsNullOrEmpty(ErrorText)) body.Children.Add(T(ErrorText, "fa-tool-error"));
        body.OnKeyDown = e =>
        {
            if (e.DefaultPrevented) return;
            if (e.Key == "Escape") Escape();
            else if (e.Key == "Enter") Accept();
            else return;
            e.PreventDefault();
        };
        return body;
    }
    protected void CloseDialog(Action finish)
    {
        if (Disposed || _animation?.Closing == true) return;
        if (_animation == null || !state.Animations) finish();
        else _animation.Exit(finish);
    }

    protected Div DialogButton(string label, Action action, bool primary = false, bool danger = false, bool enabled = true)
    {
        var button = ActionButton(label, action, enabled);
        button.Class = "fa-dialog-btn" + (danger ? " danger" : primary ? " primary" : "") + (enabled ? "" : " unavailable");
        if (primary) button.Ref = _defaultButton;
        return button;
    }

    protected Div DialogBody(string title, FireAxeDialogSemantic semantic, string message, Node? extra, params Node[] actions)
    {
        _dialog = true;
        var (icon, tone) = semantic switch
        {
            FireAxeDialogSemantic.Confirm => (Icons.Question, "accent"),
            FireAxeDialogSemantic.Warning => (Icons.Warning, "warning"),
            FireAxeDialogSemantic.Danger => (Icons.Warning, "danger"),
            FireAxeDialogSemantic.Error or FireAxeDialogSemantic.Exception => (Icons.Dismiss, "danger"),
            FireAxeDialogSemantic.Success => (Icons.Enabled, "success"),
            _ => (Icons.Info, "accent")
        };
        var close = ActionButton(Texts.Close, Escape, content: Icons.Make(Icons.Dismiss, 14));
        close.Class = "fa-dialog-close";
        close.OnPointerDown = e => e.StopPropagation();
        var header = Box("fa-dialog-header", T(title, "fa-dialog-title"), close);
        header.OnPointerDown = e =>
        {
            if (e.Button == PointerButtons.Left && !e.DefaultPrevented) HostWindow?.BeginDragMove();
        };
        var scroll = Box("fa-tool-scroll fa-dialog-scroll",
            Box("fa-dialog-row", Box("fa-dialog-badge", Icons.Make(icon, 18)),
                T(message, "fa-dialog-message fa-selectable")));
        if (extra != null) scroll.Children.Add(extra);
        if (!string.IsNullOrEmpty(ErrorText)) scroll.Children.Add(T(ErrorText, "fa-tool-error fa-selectable"));
        var body = WindowBody(header, Box("fa-dialog-content", scroll, Box("fa-dialog-footer", actions)));
        body.Class += " fa-dialog fa-dialog-" + tone;
        body.TabIndex = -1;
        body.OnKeyDownCapture = e =>
        {
            if (_animation?.Closing != true) return;
            e.StopPropagation();
            e.PreventDefault();
        };
        body.OnPointerDownCapture = body.OnClickCapture = e =>
        {
            if (_animation?.Closing != true) return;
            e.StopPropagation();
            e.PreventDefault();
        };
        return body;
    }

    protected virtual void Escape() => HostWindow?.Close();
    protected virtual void Accept() { }
    protected void OpenPage(ulong id) => Run(() => new AwAuiLauncherService(Platform)
        .LaunchUriAsync(new Uri($"https://steamcommunity.com/sharedfiles/filedetails/?id={id}"), Lifetime));
    protected virtual IDialogService? FileDialogs => null;
    protected void Reveal(string path, AppSettings? settings = null) =>
        Run(() => new AwAuiLauncherService(Platform, settings, FileDialogs).RevealAsync(path, Lifetime));
    protected static Node LocateButton(AddonNode? addon, ThumbnailCacheService thumbs, Action<AddonNode> locate,
        bool isSandbox, string? label = null)
    {
        if (addon is not { IsValid: true, IsPendingDeletion: false })
            return Tip(Texts.DeploymentCannotLocate, Icons.Make(Icons.Question, 28));
        var button = ActionButton(label ?? Texts.LocateAddon, () => locate(addon), content:
            AddonCover.For(thumbs, addon, isSandbox, 38));
        button.Class = "fa-tool-locate";
        return Tip(Texts.ToolLocateThumbnailHint, button);
    }

    // Keep the delegates stable across viewport changes. Replacing the items snapshot
    // invalidates changed rows without constructing controls for offscreen items.
    protected sealed class ToolList<T>(Func<T, object> key, Func<T, Node> template, double height)
    {
        private readonly Func<object?, object> _key = item => key((T)item!);
        private readonly Func<object?, Node> _template = item => template((T)item!);
        public C.ItemsRepeater View(System.Collections.IList items, string extraClass = "", ScrollController? scroll = null) =>
            new()
            {
                Class = "fa-tool-scroll fa-tool-list aw-items-repeater--plain " + extraClass,
                ItemsSource = items, ItemKey = _key, ItemHeight = height, ItemTemplate = _template,
                ScrollController = scroll
            };
    }
}
