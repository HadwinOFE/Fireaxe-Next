namespace FireAxe.AwAUIApp.Views;

internal sealed partial class MainAppShell
{
    private readonly Dictionary<WorkshopVpkAddon, (int Attempts, DateTimeOffset NextTryTime)> _autoRedownloadBackoff = [];
    private IDisposable? _maintenance;
    private int _ticksToBackup;

    private void ScheduleMaintenance()
    {
        if (_disposed) return;
        _maintenance = Root!.Clock!.Schedule(TimeSpan.FromSeconds(5), () =>
        {
            if (_disposed) return;
            if (!_closed && !_leaving)
            {
                if (--_ticksToBackup <= 0)
                {
                    BackUpIfNeed();
                    _ticksToBackup = 12;
                }
                AutoRedownload();
            }
            ScheduleMaintenance();
        });
    }

    private void AutoRedownload()
    {
        if (_closed || !_session.Online)
        {
            return;
        }
        if (!_session.Settings.IsAutoRedownload)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var seen = new HashSet<WorkshopVpkAddon>();
        foreach (var addonNode in _session.Library.GetDescendants())
        {
            if (addonNode is not WorkshopVpkAddon workshopVpkAddon)
            {
                continue;
            }
            seen.Add(workshopVpkAddon);

            if (workshopVpkAddon.VpkFilePath != null)
            {
                // The file is back: forget the retry state.
                _autoRedownloadBackoff.Remove(workshopVpkAddon);
                continue;
            }

            if (workshopVpkAddon.Problems.OfType<AddonDownloadFailedProblem>().Any(p => p.BlocksAutoRedownload)) continue;

            int attempts = 1;
            if (_autoRedownloadBackoff.TryGetValue(workshopVpkAddon, out var state))
            {
                if (now < state.NextTryTime)
                {
                    continue;
                }
                attempts = state.Attempts + 1;
            }

            // Auto redownload is an explicit opt-in, so it downloads directly
            // instead of only marking the item as download-required.
            _ = workshopVpkAddon.CheckDownloadAsync(forceDownload: true);

            // Back off exponentially: a persistently failing item must not be
            // retried on every 5-second tick and saturate the connection.
            TimeSpan delay = attempts switch
            {
                1 => TimeSpan.FromSeconds(30),
                2 => TimeSpan.FromMinutes(2),
                3 => TimeSpan.FromMinutes(10),
                _ => TimeSpan.FromMinutes(30),
            };
            _autoRedownloadBackoff[workshopVpkAddon] = (attempts, now + delay);
        }

        // Prune state for addons that no longer exist.
        if (_autoRedownloadBackoff.Count > 0)
        {
            var stale = new List<WorkshopVpkAddon>();
            foreach (var addon in _autoRedownloadBackoff.Keys)
            {
                if (!seen.Contains(addon))
                {
                    stale.Add(addon);
                }
            }
            foreach (var addon in stale)
            {
                _autoRedownloadBackoff.Remove(addon);
            }
        }
    }

    private void BackUpIfNeed()
    {
        if (!_session.Settings.IsFileBackupEnabled)
        {
            return;
        }
        try
        {
            _session.Library.BackUpIfNeed(_session.Settings.MaxRetainedBackupFileCount, _session.Settings.FileBackupIntervalMinutes);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Exception occurred during periodic backup.");
        }
    }

}
