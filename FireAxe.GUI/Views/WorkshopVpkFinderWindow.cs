using AwAUI;
using AwAUI.UI;
using AwAUI.Platform;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.Resources;
using FireAxe.ViewModels;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

internal sealed partial class WorkshopVpkFinderWindow(LibraryTools tools, Func<AddonGroup?> currentGroup)
    : LibraryToolWindow(tools)
{
    private sealed class Item(ulong id, string file, CancellationToken token) : IDisposable
    {
        internal readonly CancellationTokenSource Work = CancellationTokenSource.CreateLinkedTokenSource(token);
        internal readonly ulong Id = id;
        internal readonly string File = file;
        internal string? Title;
        internal bool Failed;
        public void Dispose() { Work.Cancel(); Work.Dispose(); }
    }
    private readonly Dictionary<ulong, Item> _items = [];
    private readonly SemaphoreSlim _requests = new(4);
    private ToolList<Item>? _list;
    private string _search = "";
    internal int Count => _items.Count;
    private Dictionary<ulong, WorkshopVpkAddon> _matches = [];

    internal int FindFromDirectory(string path)
    {
        if (!Live) return 0;
        string directory = Tools.Session.CheckImportPath(path);
        int count = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        _matches = Library.GetDescendants().OfType<WorkshopVpkAddon>().Where(a => a.PublishedFileId.HasValue && !a.IsPendingDeletion)
            .GroupBy(a => a.PublishedFileId!.Value).ToDictionary(group => group.Key, group => group.First());
        foreach (var file in Directory.EnumerateFiles(directory, "*.vpk", options))
        {
            if (!PublishedFileUtils.TryParsePublishedFileId(Path.GetFileNameWithoutExtension(file), out var id)
                || _items.ContainsKey(id)) continue;
            var item = new Item(id, file, Lifetime);
            _items.Add(id, item);
            count++;
            _ = TitleAsync(item);
        }
        Refresh();
        return count;
    }

    private async Task TitleAsync(Item item)
    {
        var token = item.Work.Token;
        try
        {
            await _requests.WaitAsync(token);
            try
            {
                using var lease = Tools.Session.Online ? Settings.Routes.Acquire() : null;
                var details = await PublishedFileUtils.GetPublishedFileDetailsAsync(item.Id,
                    lease?.Http ?? Tools.Session.OfflineHttpClient, Settings.EffectiveSteamApiKey, token,
                    metadataOptions: lease == null ? null : Settings.MetadataOptions(lease));
                if (details.IsSucceeded) item.Title = details.Content.Title;
                else item.Failed = true;
            }
            finally { _requests.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception) { item.Failed = true; }
        Post(Refresh);
    }

    internal void Create()
    {
        if (!Live || _items.Count == 0) return;
        Persist(() =>
        {
            using var batch = Library.BeginBatchMutation();
            foreach (var item in _items.Values)
            {
                var addon = AddonNode.Create<WorkshopVpkAddon>(Library, currentGroup());
                addon.Name = addon.Parent.GetUniqueChildName(item.Title != null
                    ? PublishedFileUtils.PrepareTitleForLocalName(item.Title) : Texts.UnnamedWorkshopAddon);
                addon.RequestAutoSetName = item.Title == null;
                addon.PublishedFileId = item.Id;
            }
        });
        if (ErrorText == null) Escape();
    }

    protected override void Cleanup()
    {
        foreach (var item in _items.Values) item.Dispose();
        _items.Clear();
    }

    private Node Row(Item item)
    {
        var row = Box("fa-tool-row", T(item.Id.ToString(), "fa-tool-badge fa-selectable"),
            Caption(item.Failed ? Texts.HintFailedGetTitle : item.Title ?? Texts.HintGettingTitle, item.File));
        if (_matches.TryGetValue(item.Id, out var node)) row.Children.Add(Thumbnail(node));
        row.Children.Add(ActionButton(Texts.OpenWebsite, () => OpenPage(item.Id)));
        row.Children.Add(ActionButton(Texts.Remove, () => { if (_items.Remove(item.Id)) item.Dispose(); Refresh(); }));
        return row;
    }

    protected override Node Build()
    {
        var rows = _items.Values.Where(item => item.File.Contains(_search, StringComparison.OrdinalIgnoreCase)
            || item.Title?.Contains(_search, StringComparison.OrdinalIgnoreCase) == true).ToArray();
        return WindowBody(ToolWindowHeader(Icons.Search, Texts.WorkshopVpkFinder, Texts.ToolHelpWorkshopVpkFinder,
            action: Box("fa-inline", ActionButton(Texts.FindFromDirectory, () => Run(async () =>
            {
                var pick = await new AwAuiFilePicker(Platform).PickFolderAsync(Texts.FindFromDirectory, Lifetime);
                if (pick.Error != null) throw pick.Error;
                if (pick.IsOk && pick.Value != null) FindFromDirectory(pick.Value);
            })), ActionButton(Texts.Create, Create, Count > 0, true))),
            Box("fa-inline", SearchBox(Texts.Search, _search, text => { _search = text; Refresh(); }, true)),
            rows.Length == 0 ? Empty(Icons.Search, Texts.ToolEmptyWorkshopVpkFinder)
                : (_list ??= new(i => i.Id, Row, 62)).View(rows));
    }
}
