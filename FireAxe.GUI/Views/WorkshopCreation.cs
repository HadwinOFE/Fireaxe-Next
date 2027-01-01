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

internal static class WorkshopInput
{
    // Core accepts free-form text containing a Workshop URL. These fields expect a single ID or link.
    internal static bool TryParse(string input, out ulong id, bool linkOnly = false)
    {
        id = 0;
        if (!linkOnly && input.All(char.IsAsciiDigit))
            return PublishedFileUtils.TryParsePublishedFileId(input, out id) && id > 0;
        if (input.StartsWith("steamcommunity.com/", StringComparison.OrdinalIgnoreCase))
            input = "https://" + input;
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.Host is not ("steamcommunity.com" or "www.steamcommunity.com") || uri.UserInfo.Length > 0 ||
            uri.AbsolutePath.TrimEnd('/') is not ("/sharedfiles/filedetails" or "/workshop/filedetails")) return false;
        foreach (var query in uri.Query.TrimStart('?').Split('&'))
        {
            if (!query.StartsWith("id=", StringComparison.Ordinal)) continue;
            if (id != 0 || !query[3..].All(char.IsAsciiDigit) ||
                !PublishedFileUtils.TryParsePublishedFileId(query[3..], out id) || id == 0) return false;
        }
        return id > 0;
    }
}

internal sealed class WorkshopClipboard
{
    private string? _last;
    public async Task<ulong?> CheckAsync(string? text, Func<string, Task<bool>> confirm)
    {
        if (text == _last) return null;
        _last = text;
        if (text == null || !WorkshopInput.TryParse(text.Trim(), out var id, linkOnly: true)) return null;
        return await confirm(text) ? id : null;
    }
}

internal sealed partial class NewWorkshopAddonWindow(AppState state, Func<ulong, Window?, CancellationToken, Task<bool>> review,
    Action<bool> close, string initial = "") : ToolWindowContent(state)
{
    private readonly Ref<Element> _field = new();
    private string _input = initial;
    private bool _busy;
    internal static ulong[] Parse(string input)
    {
        var result = new List<ulong>();
        foreach (var part in input.Split([' ', '\t', '\r', '\n', ',', ';', '，', '；'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!WorkshopInput.TryParse(part, out var id)) return [];
            if (!result.Contains(id)) result.Add(id);
        }
        return [.. result];
    }

    protected override void OnMount()
    {
        base.OnMount();
        Root!.RequestAfterLayout(() => { _field.Current?.Focus(); (_field.Current as InputElement)?.SelectAll(); });
    }
    protected override void Escape() => CloseDialog(() => close(false));
    protected override void Accept() => Run(ReviewAsync);
    private async Task ReviewAsync()
    {
        if (_busy) return;
        var ids = Parse(_input);
        if (ids.Length == 0) { ErrorText = Texts.InvalidPublishedFileIdMessage; return; }
        _busy = true;
        Refresh();
        try
        {
            for (int i = 0; i < ids.Length; i++)
            {
                _input = string.Join(", ", ids.Skip(i));
                if (!await review(ids[i], HostWindow, Lifetime) || Disposed) return;
            }
            CloseDialog(() => close(true));
        }
        finally { _busy = false; }
    }
    protected override Node Build() => DialogBody(Texts.WorkshopAddon, FireAxeDialogSemantic.Confirm, Texts.ItemId,
        Box("fa-dialog-extra", new Input
        {
            Ref = _field, Class = "fa-tool-field", Id = "idInput", AriaLabel = Texts.ItemId,
            Value = _input, Placeholder = Texts.WorkshopAddonPlaceholder, ReadOnly = _busy,
            OnInput = e => { _input = e.Value; ErrorText = null; Refresh(); }
        }, T(Texts.WorkshopIdExample, "fa-tool-muted")),
        T(_busy ? Texts.Creating : ""), DialogButton(Texts.Cancel, Escape), DialogButton(Texts.Create, Accept, primary: true, enabled: !_busy));
}

internal sealed partial class NewWorkshopCollectionWindow(LibrarySession session, AppState state, AddonGroup? parent,
    Action<AddonGroup?> close, string initial = "") : ToolWindowContent(state)
{
    private readonly Ref<Element> _field = new();
    private Func<object?, Node>? _template;
    private bool _busy;
    private string _input = initial;
    private string _title = "";
    internal bool IncludeLinked { get; private set; } = true;
    internal ulong[] Items { get; private set; } = [];
    internal HashSet<ulong> Selected { get; } = [];
    internal string? Error => ErrorText;
    private static string NetworkMessage(NetworkError reason, System.Net.HttpStatusCode? status)
        => Texts.WorkshopNetworkHint.FormatNoThrow(ProxyDraft.Explain(reason, status));

    private static string? Explain(WorkshopCollectionFetchResult result, GetPublishedFileDetailsResult details)
    {
        if (details.IsSucceeded && !details.Content.IsCollection) return Texts.CollectionIsMod;
        if (result.Status == WorkshopCollectionFetchStatus.NetworkError)
            return NetworkMessage(result.FailureReason ?? NetworkError.Network, result.FailureStatus);
        if (result.Status == WorkshopCollectionFetchStatus.NotFoundOrPrivate ||
            details.Status == GetPublishedFileDetailsResultStatus.InvalidPublishedFileId) return Texts.CollectionPrivate;
        if (result.Status == WorkshopCollectionFetchStatus.InvalidResponse) return Texts.CollectionInvalidResponse;
        if (result.Status == WorkshopCollectionFetchStatus.Empty) return Texts.CollectionEmpty;
        if (details.FailureReason is { } reason) return NetworkMessage(reason, details.FailureStatus);
        return details.IsSucceeded ? null : Texts.CollectionNoDetails;
    }

    protected override void OnMount()
    {
        base.OnMount();
        Root!.RequestAfterLayout(() => { _field.Current?.Focus(); (_field.Current as InputElement)?.SelectAll(); });
    }
    protected override void Escape() => close(null);
    protected override void Accept()
    {
        if (_busy) return;
        if (Items.Length == 0) Run(() => FetchAsync(_input));
        else if (Selected.Count > 0) Run(ImportAsync);
    }
    private void Reset()
    {
        Items = [];
        Selected.Clear();
        ErrorText = null;
        Refresh();
    }
    internal async Task FetchAsync(string value)
    {
        if (_busy || Disposed) return;
        Reset();
        if (!WorkshopInput.TryParse(value.Trim(), out var id))
        {
            ErrorText = Texts.InvalidCollectionIdMessage;
            Refresh();
            return;
        }
        var root = session.Library;
        var token = Lifetime;
        _busy = true;
        Refresh();
        try
        {
            using var lease = root.ProxyGenerations?.Acquire();
            var http = lease?.Http ?? root.HttpClient;
            var items = WorkshopCollectionUtils.GetWorkshopCollectionContentDetailedAsync(id, IncludeLinked, http, token);
            var details = PublishedFileUtils.GetPublishedFileDetailsAsync(id, http, root.SteamApiKey, token,
                metadataOptions: root.MetadataOptions(lease));
            await Task.WhenAll(items, details);
            if (token.IsCancellationRequested || !root.IsValid || parent is { IsValid: false }) return;
            ErrorText = Explain(await items, await details);
            if (ErrorText != null) return;
            _title = PublishedFileUtils.PrepareTitleForLocalName((await details).Content.Title);
            Items = (await items).ItemIds.Distinct().ToArray();
            Selected.UnionWith(Items);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            var failure = NetworkFailure.Classify(ex);
            ErrorText = NetworkMessage(failure.Reason, failure.Status);
        }
        finally { _busy = false; Refresh(); }
    }

    internal Task ImportAsync()
    {
        if (Disposed || _busy || Selected.Count == 0 || !session.Library.IsValid || parent is { IsValid: false }) return Task.CompletedTask;
        var group = AddonNode.Create<AddonGroup>(session.Library, parent);
        group.Name = group.Parent.GetUniqueChildName(_title);
        foreach (var id in Items.Where(Selected.Contains))
        {
            var addon = AddonNode.Create<WorkshopVpkAddon>(session.Library, group);
            addon.Name = group.GetUniqueChildName(Texts.UnnamedWorkshopAddon);
            addon.RequestAutoSetName = true;
            addon.PublishedFileId = id;
        }
        session.Library.Save();
        close(group);
        return Task.CompletedTask;
    }

    private Node Item(object? value)
    {
        var id = (ulong)value!;
        return Box("fa-tool-row", Check(id.ToString(), Selected.Contains(id), next =>
        {
            if (next) Selected.Add(id); else Selected.Remove(id);
            Refresh();
        }), ActionButton(Texts.OpenWorkshopPage, () => OpenPage(id)));
    }

    protected override Node Build()
    {
        var page = Box("fa-tool-page", ToolWindowHeader(Icons.Steam, Texts.WorkshopCollection),
            Box("fa-settings-card", T(Texts.CollectionId), new Input
            {
                Ref = _field, Id = "idInput", AriaLabel = Texts.CollectionId, Class = "fa-tool-field",
                Value = _input, Placeholder = Texts.WorkshopCollectionPlaceholder, ReadOnly = _busy,
                OnInput = e => { _input = e.Value; Reset(); }
            }, T(Texts.WorkshopIdExample, "fa-tool-muted"),
            Check(Texts.IncludeLinkedCollections, IncludeLinked, on => { IncludeLinked = on; Reset(); }, !_busy)));
        if (Items.Length > 0)
        {
            page.Children.Add(Box("fa-wrap", T($"{_title} ({Selected.Count}/{Items.Length})"),
                ActionButton(Texts.RequiredSelectAll, () => { Selected.UnionWith(Items); Refresh(); }),
                ActionButton(Texts.RequiredSelectNone, () => { Selected.Clear(); Refresh(); })));
            page.Children.Add(new C.ItemsRepeater
            {
                Class = "fa-tool-scroll fa-tool-list", ItemHeight = 46, ItemsSource = Items.Cast<object>().ToArray(),
                ItemKey = static item => item!, ItemTemplate = _template ??= Item
            });
        }
        return WindowBody(page, Box("fa-tool-footer", T(_busy ? Texts.Creating : ""), ActionButton(Texts.Cancel, Escape),
            ActionButton(Items.Length > 0 ? Texts.Import : Texts.Create, Accept, !_busy && (Items.Length == 0 || Selected.Count > 0), true)));
    }
}
