extern alias Gui;

using System.Reflection;
using System.Security.Cryptography;
using Xunit;
using App = Gui::FireAxe.App;
using Settings = Gui::FireAxe.AppSettings;
using Migration = Gui::FireAxe.DocumentDirectoryMigration;

namespace FireAxe.Core.Tests;

public sealed class DocumentDirectoryMigrationTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private string Legacy => Path.Join(_temp.Path, "FireAxe");
    private string Target => Path.Join(_temp.Path, "FireAxe Next");
    private string Source => Path.Join(Legacy, Settings.SettingsFileName);
    private string Destination => Path.Join(Target, Settings.SettingsFileName);
    private static string Rules(string path) => Path.Join(path, Settings.CustomVpkAddonConflictIgnoringFilesDirectoryName);
    internal static Settings Open(string directory) =>
        (Settings)Activator.CreateInstance(typeof(Settings), BindingFlags.NonPublic | BindingFlags.Instance,
            null, [directory, null], null)!;

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CopiesOnlyEligibleFilesAndImportsRules(bool withSettings)
    {
        var rules = Directory.CreateDirectory(Rules(Legacy)).FullName;
        if (withSettings) File.WriteAllText(Source, """{"ShowQuickFilterBar":false}""");
        File.WriteAllText(Path.Join(rules, "rules.txt"), "models/test.vmt");
        foreach (var name in new[] { "x.tmp", "x.BAK", "x.broken-123.txt" })
        {
            File.WriteAllText(Path.Join(rules, name), "skip");
            File.WriteAllText(Path.Join(Legacy, name), "skip");
        }
        Directory.CreateDirectory(Path.Join(Legacy, "Logs"));
        File.WriteAllText(Path.Join(Legacy, "Logs", "Log.txt"), "skip");
        Directory.CreateDirectory(Path.Join(rules, "sub"));
        File.WriteAllText(Path.Join(rules, "sub", "hidden.txt"), "skip");
        var before = Directory.GetFiles(Legacy, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, path => (Bytes: File.ReadAllBytes(path), Time: File.GetLastWriteTimeUtc(path)));

        var result = Migration.MigrateIfNeeded(Legacy, Target);
        Assert.Equal(withSettings, result.SettingsCopied);
        Assert.False(result.SettingsMigrationFailed);
        Assert.Empty(result.Warnings);
        Assert.Equal(1, result.CopiedIgnoreFilesCount);
        Assert.Equal(withSettings ? 2 : 1, Directory.GetFiles(Target, "*", SearchOption.AllDirectories).Length);
        Assert.False(Directory.Exists(Path.Join(Target, "Logs")));
        if (withSettings) Assert.Equal(before[Source].Bytes, File.ReadAllBytes(Destination));
        using var settings = Open(Target);
        Assert.Equal(!withSettings, settings.ShowQuickFilterBar);
        Assert.True(settings.HasMigratedLegacyConflictIgnoreFiles);
        Assert.Equal(["models/test.vmt"], settings.CustomVpkConflictIgnoreRules);
        Assert.Equal("models/test.vmt", File.ReadAllText(Path.Join(Rules(Target), "rules.txt")));
        foreach (var (path, original) in before)
        {
            Assert.Equal(original.Bytes, File.ReadAllBytes(path));
            Assert.Equal(original.Time, File.GetLastWriteTimeUtc(path));
        }
    }

    [Fact]
    public void ExistingSettingsPreventRuleResurrection()
    {
        Directory.CreateDirectory(Rules(Legacy));
        File.WriteAllText(Path.Join(Rules(Legacy), "old.txt"), "*");
        File.WriteAllText(Source, "{}");
        Directory.CreateDirectory(Target);
        File.WriteAllText(Destination, """{"ShowQuickFilterBar":false}""");
        var result = Migration.MigrateIfNeeded(Legacy, Target);
        Assert.False(result.SettingsCopied);
        Assert.False(Directory.Exists(Rules(Target)));
        Assert.Equal("""{"ShowQuickFilterBar":false}""", File.ReadAllText(Destination));
    }

    [Fact]
    public void MissingOrEquivalentSourceHasNoSideEffects()
    {
        Assert.False(Migration.MigrateIfNeeded(Legacy, Target).SettingsCopied);
        Assert.False(Directory.Exists(Target));
        Directory.CreateDirectory(Legacy);
        File.WriteAllText(Source, "{}");
        var result = Migration.MigrateIfNeeded(Legacy, Path.Join(Legacy, "."));
        Assert.False(result.SettingsCopied);
        Assert.False(result.SettingsMigrationFailed);
        Assert.Single(Directory.GetFiles(Legacy));
    }

    [Fact]
    public void LockedSettingsProtectOnlyTheAffectedPathUntilRetry()
    {
        Directory.CreateDirectory(Legacy);
        File.WriteAllText(Source, "{}");
        using (File.Open(Source, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = Migration.MigrateIfNeeded(Legacy, Target);
            Assert.True(result.SettingsMigrationFailed);
            Assert.IsAssignableFrom<IOException>(result.SettingsError);
            Assert.Empty(Directory.GetFiles(Target));
            var property = typeof(App).GetProperty(nameof(App.InitialMigrationResult))!;
            var previous = property.GetValue(null);
            try
            {
                property.SetValue(null, result);
                using var settings = Open(Target);
                Assert.False(settings.CanSave);
                Assert.False(settings.RequestSave);
                Assert.False(settings.TrySave());
                Assert.False(File.Exists(Destination));
                using var unrelated = Open(_temp.Path);
                Assert.True(unrelated.CanSave);
            }
            finally { property.SetValue(null, previous); }
        }
        Assert.True(Migration.MigrateIfNeeded(Legacy, Target).SettingsCopied);
        Assert.Equal("{}", File.ReadAllText(Destination));
    }

    [Fact]
    public void LockedRuleDoesNotBlockOtherFilesOrReplaceExistingRule()
    {
        Directory.CreateDirectory(Rules(Legacy));
        Directory.CreateDirectory(Rules(Target));
        foreach (var name in new[] { "a.txt", "b.txt", "c.txt" })
            File.WriteAllText(Path.Join(Rules(Legacy), name), "old");
        File.WriteAllText(Path.Join(Rules(Target), "b.txt"), "new");
        File.WriteAllText(Source, "{}");
        using var locked = File.Open(Path.Join(Rules(Legacy), "a.txt"), FileMode.Open, FileAccess.Read, FileShare.None);
        var result = Migration.MigrateIfNeeded(Legacy, Target);
        Assert.Single(result.Warnings);
        Assert.True(result.SettingsCopied);
        Assert.Equal(1, result.CopiedIgnoreFilesCount);
        Assert.Equal("new", File.ReadAllText(Path.Join(Rules(Target), "b.txt")));
        Assert.Equal("old", File.ReadAllText(Path.Join(Rules(Target), "c.txt")));
        Assert.Empty(Directory.GetFiles(Rules(Target), "*.tmp"));
    }

    [Fact]
    public void CurrentUserSecretsSurviveCopy()
    {
        if (!OperatingSystem.IsWindows()) return;
        VerifyCurrentUserSecrets();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private void VerifyCurrentUserSecrets()
    {
        var store = new ProtectedSecretStore("test",
            bytes => ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser),
            bytes => ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser));
        store.LoadSerialized("test-key");
        var key = store.Serialize();
        store.LoadSerialized("test-password");
        var password = store.Serialize();
        Directory.CreateDirectory(Legacy);
        File.WriteAllText(Source, $$"""{"SteamApiKey":"{{key}}","WebProxyCredentialPassword":"{{password}}"}""");
        Assert.True(Migration.MigrateIfNeeded(Legacy, Target).SettingsCopied);
        using var settings = Open(Target);
        Assert.Equal("test-key", settings.SteamApiKey);
        Assert.False(settings.Proxy.DecryptionFailed);
        var secret = (ProtectedSecretStore)typeof(ProxySettings).GetField("_secret", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(settings.Proxy)!;
        Assert.Equal("test-password", secret.PlainText);
    }
}
