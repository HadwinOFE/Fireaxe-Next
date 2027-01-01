using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Xunit;

namespace FireAxe.Core.Tests;

public sealed class Batch5ArchitectureTests : IDisposable
{
    private readonly string _tempDir;

    public Batch5ArchitectureTests()
    {
        _tempDir = Path.Join(Path.GetTempPath(), "FireAxe_Batch5Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore best-effort cleanup errors.
        }
    }

    [Fact]
    public void CentralPackageManagement_IsEnabledAndProjectsOmitInlineVersions()
    {
        string repoRoot = FindRepoRoot();
        string packagesPropsPath = Path.Join(repoRoot, "Directory.Packages.props");
        Assert.True(File.Exists(packagesPropsPath));

        var propsDoc = XDocument.Load(packagesPropsPath);
        string? cpmFlag = propsDoc.Root!
            .Elements("PropertyGroup")
            .Elements("ManagePackageVersionsCentrally")
            .FirstOrDefault()?.Value.Trim();
        Assert.Equal("true", cpmFlag, ignoreCase: true);

        var packageVersions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pv in propsDoc.Descendants("PackageVersion"))
        {
            string? id = pv.Attribute("Include")?.Value;
            string? version = pv.Attribute("Version")?.Value;
            Assert.False(string.IsNullOrWhiteSpace(id));
            Assert.False(string.IsNullOrWhiteSpace(version));
            Assert.True(packageVersions.Add(id!), $"Duplicate PackageVersion for '{id}'.");
        }

        string[] projectRelPaths =
        [
            Path.Join("FireAxe.Core", "FireAxe.Core.csproj"),
            Path.Join("FireAxe.GUI", "FireAxe.GUI.csproj"),
            Path.Join("FireAxe.Core.Tests", "FireAxe.Core.Tests.csproj"),
            Path.Join("FireAxe.GUI.Tests", "FireAxe.GUI.Tests.csproj")
        ];

        bool sharpCompressInCore = false;
        bool sharpCompressInGui = false;

        foreach (string relPath in projectRelPaths)
        {
            var projDoc = XDocument.Load(Path.Join(repoRoot, relPath));
            foreach (var pr in projDoc.Descendants("PackageReference"))
            {
                string? id = pr.Attribute("Include")?.Value;
                Assert.False(string.IsNullOrWhiteSpace(id));
                Assert.Null(pr.Attribute("Version"));
                Assert.Contains(id!, packageVersions);

                if (string.Equals(id, "SharpCompress", StringComparison.OrdinalIgnoreCase))
                {
                    if (relPath.StartsWith("FireAxe.Core" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        sharpCompressInCore = true;
                    }
                    else if (relPath.StartsWith("FireAxe.GUI" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        sharpCompressInGui = true;
                    }
                }
            }
        }

        Assert.True(sharpCompressInCore);
        Assert.False(sharpCompressInGui);
    }

    [Theory]
    [InlineData("pack/mod.vpk", new[] { "pack", "mod.vpk" })]
    [InlineData(@"/pack\sub\./mod.vpk", new[] { "pack", "sub", "mod.vpk" })]
    [InlineData("pack/sub/../mod.vpk", new[] { "pack", "mod.vpk" })]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("../evil.vpk", null)]
    [InlineData("pack/../../evil.vpk", null)]
    [InlineData(@"C:\evil.vpk", null)]
    [InlineData("C:/pack/evil.vpk", null)]
    [InlineData("pack/mod.vpk:zone", null)]
    [InlineData("pack/bad|name.vpk", null)]
    public void SanitizeArchiveEntryPath_BlocksTraversalAndDrivePrefixesAndNormalizesSeparators(
        string entryKey, string[]? expected)
    {
        string[]? actual = ArchiveVpkExtractor.SanitizeArchiveEntryPath(entryKey);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ExtractVpkFiles_UnwrapsSingleSharedTopFolderAndReportsProgress()
    {
        string zipPath = Path.Join(_tempDir, "single_top.zip");
        byte[] vpk1 = [1, 2, 3, 4];
        byte[] vpk2 = [5, 6, 7, 8, 9];

        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "SharedRoot/a.vpk", vpk1);
            WriteZipEntry(zip, "SharedRoot/Sub/b.vpk", vpk2);
            WriteZipEntry(zip, "SharedRoot/readme.txt", "ignored"u8.ToArray());
        }

        string targetDir = Path.Join(_tempDir, "out_single_top");
        var progressEvents = new List<(int Processed, int Total)>();

        var outcome = ArchiveVpkExtractor.ExtractVpkFiles(
            zipPath,
            targetDir,
            (processed, total) => progressEvents.Add((processed, total)));

        Assert.True(outcome.HasVpkEntries);
        Assert.Equal(2, outcome.ExtractedFileCount);
        Assert.Empty(outcome.UnsafeEntryKeys);
        Assert.Empty(outcome.SkippedFileNames);
        Assert.Empty(outcome.FailedEntryNames);
        Assert.False(outcome.IsTotalBytesLimitExceeded);

        Assert.Equal(vpk1, File.ReadAllBytes(Path.Join(targetDir, "a.vpk")));
        Assert.Equal(vpk2, File.ReadAllBytes(Path.Join(targetDir, "Sub", "b.vpk")));
        Assert.False(File.Exists(Path.Join(targetDir, "readme.txt")));
        Assert.False(Directory.Exists(Path.Join(targetDir, "SharedRoot")));
        Assert.Equal([(0, 2), (1, 2), (2, 2)], progressEvents);
    }

    [Fact]
    public void ExtractVpkFiles_PreservesMultipleTopFoldersAndSkipsExistingFiles()
    {
        string zipPath = Path.Join(_tempDir, "multi_top.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "GroupA/a.vpk", [10, 20]);
            WriteZipEntry(zip, "GroupB/b.vpk", [30, 40]);
        }

        string targetDir = Path.Join(_tempDir, "out_multi_top");
        string existingPath = Path.Join(targetDir, "GroupA", "a.vpk");
        Directory.CreateDirectory(Path.GetDirectoryName(existingPath)!);
        byte[] originalBytes = [99, 98, 97];
        File.WriteAllBytes(existingPath, originalBytes);

        var outcome = ArchiveVpkExtractor.ExtractVpkFiles(zipPath, targetDir);

        Assert.True(outcome.HasVpkEntries);
        Assert.Equal(1, outcome.ExtractedFileCount);
        Assert.Equal([Path.Join("GroupA", "a.vpk")], outcome.SkippedFileNames);
        Assert.Equal(originalBytes, File.ReadAllBytes(existingPath));
        Assert.Equal(new byte[] { 30, 40 }, File.ReadAllBytes(Path.Join(targetDir, "GroupB", "b.vpk")));
    }

    [Fact]
    public void ExtractVpkFiles_BlocksUnsafePathsAndCleansUpEmptyTargetDirectory()
    {
        string zipPath = Path.Join(_tempDir, "unsafe.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "../../escape1.vpk", [1, 2]);
            WriteZipEntry(zip, "C:/escape2.vpk", [3, 4]);
        }

        string targetDir = Path.Join(_tempDir, "out_unsafe");
        var outcome = ArchiveVpkExtractor.ExtractVpkFiles(zipPath, targetDir);

        Assert.True(outcome.HasVpkEntries);
        Assert.Equal(0, outcome.ExtractedFileCount);
        Assert.Equal(["../../escape1.vpk", "C:/escape2.vpk"], outcome.UnsafeEntryKeys);
        Assert.False(Directory.Exists(targetDir));
        Assert.False(File.Exists(Path.Join(_tempDir, "escape1.vpk")));
        Assert.False(File.Exists(Path.Join(Path.GetDirectoryName(_tempDir)!, "escape1.vpk")));
    }

    [Fact]
    public void ExtractVpkFiles_ThrowsWhenInspectedEntriesExceedLimit()
    {
        string zipPath = Path.Join(_tempDir, "too_many.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "1.vpk", [1]);
            WriteZipEntry(zip, "2.vpk", [2]);
            WriteZipEntry(zip, "3.vpk", [3]);
        }

        var limits = new ArchiveVpkExtractionLimits(
            maxInspectedEntries: 2,
            maxSingleEntryExtractedBytes: 1024,
            maxTotalExtractedBytes: 4096);

        Assert.Throws<InvalidDataException>(() =>
            ArchiveVpkExtractor.ExtractVpkFiles(zipPath, Path.Join(_tempDir, "out_too_many"), limits: limits));
    }

    [Fact]
    public void ExtractVpkFiles_EnforcesSingleEntryLimitAndCleansTempFile()
    {
        string zipPath = Path.Join(_tempDir, "single_limit.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "oversize.vpk", new byte[300]);
            WriteZipEntry(zip, "small.vpk", [7, 8, 9]);
        }

        string targetDir = Path.Join(_tempDir, "out_single_limit");
        var limits = new ArchiveVpkExtractionLimits(
            maxInspectedEntries: 100,
            maxSingleEntryExtractedBytes: 128,
            maxTotalExtractedBytes: 1024);

        var outcome = ArchiveVpkExtractor.ExtractVpkFiles(zipPath, targetDir, limits: limits);

        Assert.False(outcome.IsTotalBytesLimitExceeded);
        Assert.Equal(1, outcome.ExtractedFileCount);
        Assert.Equal(["oversize.vpk"], outcome.FailedEntryNames);
        Assert.False(File.Exists(Path.Join(targetDir, "oversize.vpk")));
        Assert.False(File.Exists(Path.Join(targetDir, "oversize.vpk.extracting")));
        Assert.Equal(new byte[] { 7, 8, 9 }, File.ReadAllBytes(Path.Join(targetDir, "small.vpk")));
    }

    [Fact]
    public void ExtractVpkFiles_EnforcesTotalBytesLimitAndAbortsRemainingEntries()
    {
        string zipPath = Path.Join(_tempDir, "total_limit.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "first.vpk", new byte[100]);
            WriteZipEntry(zip, "second.vpk", new byte[100]);
            WriteZipEntry(zip, "third.vpk", new byte[10]);
        }

        string targetDir = Path.Join(_tempDir, "out_total_limit");
        var limits = new ArchiveVpkExtractionLimits(
            maxInspectedEntries: 100,
            maxSingleEntryExtractedBytes: 150,
            maxTotalExtractedBytes: 150);

        var outcome = ArchiveVpkExtractor.ExtractVpkFiles(zipPath, targetDir, limits: limits);

        Assert.True(outcome.IsTotalBytesLimitExceeded);
        Assert.Equal(1, outcome.ExtractedFileCount);
        Assert.Equal(["second.vpk", "third.vpk"], outcome.FailedEntryNames);
        Assert.True(File.Exists(Path.Join(targetDir, "first.vpk")));
        Assert.False(File.Exists(Path.Join(targetDir, "second.vpk")));
        Assert.False(File.Exists(Path.Join(targetDir, "second.vpk.extracting")));
        Assert.False(File.Exists(Path.Join(targetDir, "third.vpk")));
    }

    [Fact]
    public void ProtectedSecretStore_EncryptsDecryptsAndMigratesLegacyPlainText()
    {
        static byte[] XorTransform(byte[] data) => data.Select(b => (byte)(b ^ 0x5A)).ToArray();

        Assert.False(ProtectedSecretStore.IsLegacyPlainSecret(null));
        Assert.False(ProtectedSecretStore.IsLegacyPlainSecret(""));
        Assert.False(ProtectedSecretStore.IsLegacyPlainSecret("dpapi:abc"));
        Assert.True(ProtectedSecretStore.IsLegacyPlainSecret("plain-secret"));

        var trimmedStore = new ProtectedSecretStore("API key", XorTransform, XorTransform, trimPlainText: true);
        trimmedStore.LoadSerialized("  legacy-key  ");
        Assert.Equal("legacy-key", trimmedStore.PlainText);
        Assert.False(trimmedStore.HasUndecryptable);

        string serialized = trimmedStore.Serialize();
        Assert.StartsWith(ProtectedSecretStore.ProtectedPrefix, serialized, StringComparison.Ordinal);

        var reloaded = new ProtectedSecretStore("API key", XorTransform, XorTransform, trimPlainText: true);
        reloaded.LoadSerialized(serialized);
        Assert.Equal("legacy-key", reloaded.PlainText);
        Assert.False(reloaded.HasUndecryptable);

        var untrimmedStore = new ProtectedSecretStore("proxy password", XorTransform, XorTransform, trimPlainText: false);
        untrimmedStore.SetPlainText("  keep-spaces  ");
        Assert.Equal("  keep-spaces  ", untrimmedStore.PlainText);
    }

    [Fact]
    public void ProtectedSecretStore_PreservesUndecryptableCiphertextUntilExplicitlyChangedOrCleared()
    {
        static byte[] ProtectOk(byte[] data) => data.Select(b => (byte)(b ^ 0x33)).ToArray();
        static byte[] UnprotectFail(byte[] _) => throw new InvalidOperationException("DPAPI key unavailable.");

        string foreignCiphertext = ProtectedSecretStore.ProtectedPrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes("foreign"));
        var store = new ProtectedSecretStore("API key", ProtectOk, UnprotectFail, trimPlainText: true);

        store.LoadSerialized(foreignCiphertext);
        Assert.Equal("", store.PlainText);
        Assert.True(store.HasUndecryptable);
        Assert.Equal(foreignCiphertext, store.UndecryptableSerialized);
        Assert.Equal(foreignCiphertext, store.Serialize());

        // Clearing explicitly drops the preserved undecryptable ciphertext.
        var (changedOnClear, hadUndecryptableOnClear) = store.SetPlainText("");
        Assert.False(changedOnClear);
        Assert.True(hadUndecryptableOnClear);
        Assert.False(store.HasUndecryptable);
        Assert.Equal("", store.Serialize());

        // Reloading and replacing with a new key drops the undecryptable ciphertext and protects the new value.
        store.LoadSerialized(foreignCiphertext);
        var (changedOnReplace, hadUndecryptableOnReplace) = store.SetPlainText("  new-key  ");
        Assert.True(changedOnReplace);
        Assert.True(hadUndecryptableOnReplace);
        Assert.Equal("new-key", store.PlainText);
        Assert.False(store.HasUndecryptable);
        Assert.StartsWith(ProtectedSecretStore.ProtectedPrefix, store.Serialize(), StringComparison.Ordinal);

        // Protection failure must never emit plaintext.
        var brokenProtectStore = new ProtectedSecretStore(
            "API key",
            _ => throw new InvalidOperationException("Protect failed."),
            ProtectOk);
        brokenProtectStore.SetPlainText("secret-value");
        Assert.Equal("", brokenProtectStore.Serialize());
    }

    private static void WriteZipEntry(ZipArchive archive, string entryName, byte[] data)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Fastest);
        using var stream = entry.Open();
        stream.Write(data, 0, data.Length);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Join(dir.FullName, "Directory.Build.props")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root containing Directory.Build.props.");
    }
}
