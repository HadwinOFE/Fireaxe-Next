using FireAxe.AwAUIApp.Platform;
using FireAxe.ViewModels;
using Newtonsoft.Json.Linq;

namespace FireAxe.AwAUIApp.Services;

// Runs inside the actual single-file host. Never open an existing library or use
// settings from the supplied profile, even when the command is run repeatedly.
internal static class TrimSmoke
{
    internal static void Run(SandboxProfilePaths parent, TextWriter output)
    {
        var profile = new SandboxProfilePaths(Path.Join(parent.RootDirectory, $"trim-{Guid.NewGuid():N}"));
        var settings = Path.Join(profile.SettingsDirectory, AppSettings.SettingsFileName);
        File.WriteAllText(settings, """
            {"AddonNodeListItemViewKind":"SmallTile","DismissedAnnouncementIds":[" trim "],
             "SteamApiKey":"","FutureOption":{"value":42}}
            """);
        using (var app = new AppSettings(profile))
        {
            if (!app.CanSave || app.AddonNodeListItemViewKind != AddonNodeListItemViewKind.SmallTile ||
                app.RendererMode != AppRendererMode.Software)
                throw new InvalidDataException("Settings load");
            app.AddonNodeListItemViewKind = AddonNodeListItemViewKind.LargeTile;
            app.RendererMode = AppRendererMode.Hardware;
            app.Save();
        }
        var saved = JObject.Parse(File.ReadAllText(settings));
        if ((string?)saved["AddonNodeListItemViewKind"] != "LargeTile" ||
            (string?)saved["RendererMode"] != "Hardware" ||
            (string?)saved["DismissedAnnouncementIds"]?[0] != "trim" ||
            (int?)saved["FutureOption"]?["value"] != 42 || saved["SteamApiKey"] == null)
            throw new InvalidDataException("Settings save");

        using var cache = new ThumbnailCacheService();
        cache.EnsureSandboxCovers(profile.CacheDirectory);
        using (var session = LibrarySession.OpenSandbox(profile, 0))
        using (session.Library.BlockAutoCheck())
        {
            var root = session.Library;
            if (session.Settings.AddonNodeListItemViewKind != AddonNodeListItemViewKind.LargeTile ||
                session.Settings.RendererMode != AppRendererMode.Hardware)
                throw new InvalidDataException("Settings reload");
            var group = AddonNode.Create<AddonGroup>(root);
            group.Name = "Group";
            var local = AddonNode.Create<LocalVpkAddon>(root, group);
            local.Name = "Local";
            var workshop = AddonNode.Create<WorkshopVpkAddon>(root, group);
            workshop.Name = "Workshop";
            workshop.PublishedFileId = 123456789;
            var original = workshop.GetImageCacheFilePath();
            File.Copy(cache.SampleCovers[0], original);
            if (cache.ResolveCoverPath(workshop, true) != original ||
                ThumbnailCacheService.DecodeWithoutWic(original, 1) is not { Width: 1, Height: 1 } ||
                WindowsThumbnail.Decode(File.ReadAllBytes(original), 64) is not { Width: 64, Height: 64 })
                throw new InvalidDataException("Extensionless workshop original or in-memory WIC");
            var reference = AddonNode.Create<RefAddonNode>(root);
            reference.Name = "Reference";
            reference.SourceAddonId = local.Id;
            root.Save();
        }
        using (var session = LibrarySession.OpenSandbox(profile, 0))
        {
            if (session.Library.Nodes is not [AddonGroup group, RefAddonNode reference] ||
                group.Children is not [LocalVpkAddon local, WorkshopVpkAddon { PublishedFileId: 123456789 }] ||
                reference.ActualSourceAddon != local || local.Name != "Local")
                throw new InvalidDataException("Node load");
            session.Library.Save();
            var save = AddonRoot.LoadFileFromDirectory(session.Library.DirectoryPath);
            if (save?.Nodes is not [AddonGroupSave { Children: [LocalVpkAddonSave, WorkshopVpkAddonSave] }, RefAddonNodeSave])
                throw new InvalidDataException("Node save");
        }

        if (WindowsThumbnail.Decode(cache.SampleCovers[0], 64) is not { Width: 64, Height: 64, Pixels.Length: 16384 })
            throw new InvalidDataException("WIC PNG");
        Check("two.gif", "R0lGODlhAwABAIEAAAAAAP8AAAD/AAAA/yH5BAUIAAAALAAAAAABAAEAAAICTAEAIfkEBQgAAAAsAQAAAAEAAQAAAgJUAQA7", true);
        Check("two.webp", "UklGRoQAAABXRUJQVlA4WAoAAAACAAAAAQAAAQAAQU5JTQYAAAAAAAAAAABBTk1GKAAAAAAAAAAAAAEAAAEAAFAAAAJWUDhMDwAAAC8BQAAABxD9j/4HIqL/AQBBTk1GKAAAAAAAAAAAAAEAAAEAAFAAAAJWUDhMDwAAAC8BQAAABxDR//4HIqL/AQA=", true);
        Check("still.webp", "UklGRhwAAABXRUJQVlA4TA8AAAAvAUAAAAcQ0f/+ByKi/wEA", false);
        output.WriteLine("Settings, Group/Local/Workshop/Reference, WIC, GIF, animated and static WebP passed.");

        void Check(string name, string data, bool animated)
        {
            var path = Path.Join(profile.CacheDirectory, name);
            File.WriteAllBytes(path, Convert.FromBase64String(data));
            if (ThumbnailCacheService.DecodeWithoutWic(path, 1) is not { Width: 1, Height: 1, Pixels.Length: 4 })
                throw new InvalidDataException($"Skia thumbnail: {name}");
            using var decoder = AnimatedImageDecoder.TryOpen(path);
            if (animated ? decoder == null || !decoder.TryAdvance(out _) || !decoder.TryAdvance(out _) : decoder != null)
                throw new InvalidDataException($"Animation: {name}");
        }
    }
}
