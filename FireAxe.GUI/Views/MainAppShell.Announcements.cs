using System.Text.Json;
using System.Text.Json.Serialization;
using AwAUI;
using AwAUI.Controls.Primitives;
using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.AwAUIApp.Theme;
using FireAxe.Resources;
using FireAxe.Views;
using FireAxe.ViewModels;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

[JsonSerializable(typeof(string[]))]
internal sealed partial class AnnouncementJson : JsonSerializerContext;

internal sealed partial class MainAppShell
{
    private readonly Queue<AppAnnouncement> _announcements = new();
    private readonly HashSet<string> _dismissed = new(StringComparer.Ordinal);
    private bool _collapsed;
    private string Dismissals => Path.Combine(_session.Profile.SettingsDirectory, "dismissed-announcements.json");

    private int _announcementRequest;

    private IReadOnlyList<AppAnnouncement> ReadLocalFeed(bool manual)
    {
        var feed = Path.Combine(_session.Profile.CacheDirectory, "announcements.json");
        if (!manual && File.Exists(Dismissals))
        {
            SandboxProfilePaths.RejectLink(Dismissals);
            _dismissed.UnionWith(JsonSerializer.Deserialize(File.ReadAllText(Dismissals), AnnouncementJson.Default.StringArray) ?? []);
        }
        if (!File.Exists(feed)) return [];
        SandboxProfilePaths.RejectLink(feed);
        var json = File.ReadAllText(feed);
        using var parsed = JsonDocument.Parse(json);
        if (!parsed.RootElement.TryGetProperty("schemaVersion", out var schema) || schema.GetInt32() != 1)
            throw new InvalidDataException(Texts.FailedToGetAnnouncements);
        return AppAnnouncementService.ParseAnnouncements(json, AppGlobal.CurrentAppVersion,
            DateTimeOffset.UtcNow, !_state.English);
    }

    internal void ReadAnnouncements(bool manual) => _ = ReadAnnouncementsAsync(manual);

    internal async Task ReadAnnouncementsAsync(bool manual, Func<Task<AppAnnouncementFetchResult>>? fetch = null)
    {
        int request = ++_announcementRequest;
        try
        {
            IReadOnlyList<AppAnnouncement> items;
            if (_session.IsSandbox) items = ReadLocalFeed(manual);
            else
            {
                var settings = _session.Settings;
                var result = await (fetch?.Invoke() ?? AppAnnouncementService.FetchDetailedAsync(
                    settings.Routes, AppGlobal.CurrentAppVersion, !_state.English, settings.GitHubMirrorMode,
                    settings.CustomGitHubMirrorPrefix, _lifetime.Token));
                if (_disposed || request != _announcementRequest) return;
                if (!result.Succeeded) throw new InvalidDataException(Texts.FailedToGetAnnouncements);
                items = result.Announcements;
                _dismissed.UnionWith(settings.DismissedAnnouncementIds);
            }
            if (items.Count == 0) { if (manual) Notify(Texts.NoActiveAnnouncements, NoticeKind.Info); return; }
            if (manual) _announcements.Clear();
            var seen = _announcements.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var item in items)
                if ((manual || !_dismissed.Contains(item.Id)) && seen.Add(item.Id)) _announcements.Enqueue(item);
            _collapsed = false;
            Invalidate();
        }
        catch (Exception)
        {
            if (_disposed || request != _announcementRequest || !manual) return;
            await RetryAnnouncementsAsync(request, fetch);
        }
    }

    private async Task RetryAnnouncementsAsync(int request, Func<Task<AppAnnouncementFetchResult>>? fetch)
    {
        try
        {
            if (await _toolWindows.ShowDialogAsync<bool>(new("announcement-retry", Texts.CheckForAnnouncements, 520, 160, 320, 120, CompactDialog: true),
                close => new FireAxeDialogContent(_state, Texts.CheckForAnnouncements, Texts.FailedToGetAnnouncements,
                    FireAxeDialogSemantic.Error, close, proceed: Texts.Retry, dismiss: Texts.Cancel), _lifetime.Token) && !_disposed && request == _announcementRequest)
                await ReadAnnouncementsAsync(true, fetch);
        }
        catch (OperationCanceledException) { }
    }

    private void DismissAnnouncement()
    {
        if (!_announcements.TryDequeue(out var item)) return;
        if (!_session.IsSandbox) _session.Settings.DismissAnnouncement(item.Id);
        else if (_dismissed.Add(item.Id)) Guard(() =>
        {
            var temp = Dismissals + "." + Guid.NewGuid().ToString("N");
            using (var output = File.Open(temp, FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(output, _dismissed.ToArray(), AnnouncementJson.Default.StringArray);
            File.Move(temp, Dismissals, true);
        });
        _collapsed = false;
        Invalidate();
    }

    private Node? Announcement()
    {
        if (!_announcements.TryPeek(out var current)) return null;
        var body = Box("fa-stack fa-grow");
        if (!string.IsNullOrEmpty(current.Title)) body.Children.Add(Heading(current.Title));
        if (!_collapsed && current.Body.Length > 0) body.Children.Add(Value(current.Body));
        var banner = Box("fa-banner " + current.Severity, Button("fa-nav-btn", Texts.Details,
            () => { _collapsed = !_collapsed; Invalidate(); }, Icons.Make(_collapsed ? Icons.ArrowRight : Icons.Announcement, 20)), body);
        banner.Id = "announcementBanner";
        if (current.LinkUrl is { Length: > 0 } url)
            banner.Children.Add(ActionButton(current.LinkText ?? Texts.Details, () => Launch(null, new Uri(url))));
        banner.Children.Add(ActionButton(Texts.DismissAnnouncement, DismissAnnouncement));
        return banner;
    }
}
