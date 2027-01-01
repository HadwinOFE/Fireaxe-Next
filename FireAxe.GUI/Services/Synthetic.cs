using FireAxe;

internal static class Synthetic
{
    public static string Prepare(string? path, int count, bool benchmark = false)
    {
        if (count is not (200 or 1000 or 5000)) throw new ArgumentOutOfRangeException(nameof(count));
        var temp = Path.GetFullPath(Path.GetTempPath());
        var parent = Path.Combine(temp, benchmark ? "FireAxeAwAUIBench" : "FireAxeAwAUISpike");
        return PrepareIn(parent, path, count);
    }

    internal static string PrepareIn(string parent, string? path, int count, Func<FileInfo, bool>? allowDeployment = null)
    {
        if (count is < 0 or > 5000) throw new ArgumentOutOfRangeException(nameof(count));
        var dir = new DirectoryInfo(path ?? Path.Combine(parent, Guid.NewGuid().ToString("N")));
        if (!string.Equals(dir.Parent?.FullName, parent, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Use a new direct child of " + parent);
        static void Check(FileSystemInfo item)
        {
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Links are forbidden in the spike directory.");
        }
        Check(Directory.CreateDirectory(parent));
        var marker = Path.Combine(dir.FullName, ".fireaxe-spike");
        if (dir.Exists)
        {
            Check(dir);
            if (dir.EnumerateFileSystemInfos().Any())
            {
                Check(new FileInfo(marker));
                if (File.ReadAllText(marker) != $"synthetic-v1-{count}") throw new IOException("Wrong library marker");
                foreach (var entry in dir.EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
                {
                    if (entry is FileInfo file && file.Attributes.HasFlag(FileAttributes.ReparsePoint)
                        && allowDeployment?.Invoke(file) == true) continue;
                    Check(entry);
                }
                if (!File.Exists(Path.Combine(dir.FullName, AddonRoot.SaveFileName))) throw new IOException("Incomplete library");
                return dir.FullName;
            }
        }
        dir.Create();
        Directory.CreateDirectory(Path.Combine(dir.FullName, "game", "left4dead2", "addons"));
        string[] groups = ["地图 Maps", "武器 Weapons", "角色 Survivors", "感染者 Infected", "界面 HUD", "音效 Audio", "材质 Textures", "脚本 Scripts"];
        var save = new AddonRootSave
        {
            CustomTags = ["HD", "Co-op", "写实", "Campaign"],
            Nodes = count == 0 ? [] : groups.Select((name, g) => new AddonGroupSave
            {
                Id = Guid.NewGuid(), Name = name, IsEnabled = true, CreationTime = DateTime.UtcNow,
                Children = Enumerable.Range(0, count / groups.Length + (g < count % groups.Length ? 1 : 0)).Select(i => new LocalVpkAddonSave
                {
                    Id = Guid.NewGuid(), IsEnabled = (i + g) % 3 != 0, Priority = i % 10,
                    Name = $"{g + 1}-{i + 1:0000} " + (i % 4 == 0
                        ? "Riverside evacuation campaign remastered extended alternate textures and particle effects"
                        : "雨夜求生 · Riverside 夜間作戦"),
                    Tags = [i % 2 == 0 ? "HD" : "写实", i % 3 == 0 ? "Co-op" : "Campaign"],
                    CreationTime = DateTime.UtcNow.AddDays(-i), FormerPublishedFileId = (ulong)(3000000000L + g * 10000 + i)
                }).ToArray()
            }).ToArray()
        };
        AddonRoot.SaveFileToDirectory(dir.FullName, save);
        File.WriteAllText(marker, $"synthetic-v1-{count}");
        return dir.FullName;
    }
}
