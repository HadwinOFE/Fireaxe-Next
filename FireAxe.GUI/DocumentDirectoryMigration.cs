using System;
using System.Collections.Generic;
using System.IO;

namespace FireAxe;

public sealed record DocumentDirectoryMigrationResult(
    string TargetDirectoryPath, bool SettingsCopied, Exception? SettingsError,
    int CopiedIgnoreFilesCount, IReadOnlyList<Exception> Warnings)
{
    public bool SettingsMigrationFailed => SettingsError != null;
}

public static class DocumentDirectoryMigration
{
    public static DocumentDirectoryMigrationResult MigrateIfNeeded() =>
        MigrateIfNeeded(App.GetLegacyDocumentDirectoryPath(), App.GetDocumentDirectoryPath());

    public static DocumentDirectoryMigrationResult MigrateIfNeeded(string legacyDirectoryPath, string targetDirectoryPath)
    {
        var legacy = Path.TrimEndingDirectorySeparator(Path.GetFullPath(legacyDirectoryPath));
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDirectoryPath));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var settings = Path.Join(target, AppSettings.SettingsFileName);
        if (legacy.Equals(target, comparison) || target.StartsWith(legacy + Path.DirectorySeparatorChar, comparison)
            || !Directory.Exists(legacy) || File.Exists(settings))
            return new(target, false, null, 0, []);

        var warnings = new List<Exception>();
        Exception? error = null;
        bool copied = false;
        int count = 0;
        try
        {
            if (IsLink(legacy) || (Directory.Exists(target) && IsLink(target)))
                return new(target, false, null, 0, []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(target, false, ex, 0, []);
        }

        try
        {
            var source = Path.Join(legacy, AppSettings.SettingsFileName);
            if (IsRegularFile(source))
            {
                Copy(source, settings, warnings);
                copied = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex;
        }

        var rules = Path.Join(legacy, AppSettings.CustomVpkAddonConflictIgnoringFilesDirectoryName);
        var destination = Path.Join(target, AppSettings.CustomVpkAddonConflictIgnoringFilesDirectoryName);
        try
        {
            if (Directory.Exists(rules) && !IsLink(rules)
                && (!Directory.Exists(destination) || !IsLink(destination)))
            {
                foreach (var file in Directory.EnumerateFiles(rules, "*", SearchOption.TopDirectoryOnly))
                {
                    var name = Path.GetFileName(file);
                    var output = Path.Join(destination, name);
                    if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
                        || name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)
                        || name.Contains(".broken-", StringComparison.OrdinalIgnoreCase)
                        || File.Exists(output)) continue;
                    try
                    {
                        if (!IsRegularFile(file)) continue;
                        Copy(file, output, warnings);
                        count++;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        warnings.Add(ex);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add(ex);
        }
        return new(target, copied, error, count, warnings.AsReadOnly());
    }

    private static bool IsRegularFile(string path)
    {
        // File.Exists also returns false for access errors. Preserve write protection in that case.
        try { return (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0; }
        catch (FileNotFoundException) { return false; }
    }

    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static void Copy(string source, string target, List<Exception> warnings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = target + ".migrate.tmp";
        try
        {
            File.Delete(temp);
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                input.CopyTo(output);
                output.Flush(true);
            }
            File.Move(temp, target, overwrite: false);
        }
        catch
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { warnings.Add(ex); }
            throw;
        }
    }
}
