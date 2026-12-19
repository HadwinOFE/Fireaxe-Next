using SteamDatabase.ValvePak;
using Xunit;

namespace FireAxe.Core.Tests;

public sealed class AuditSecurityHardeningTests
{
    [Theory]
    [InlineData("localhost")]
    [InlineData("LOCALHOST.")]
    [InlineData("sub.localhost")]
    [InlineData("0.0.0.0")]
    [InlineData("0.23.45.67")]
    [InlineData("127.0.0.2")]
    [InlineData("127.1")]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.254")]
    [InlineData("192.168.1.1")]
    [InlineData("169.254.169.254")]
    [InlineData("[::]")]
    [InlineData("[::1]")]
    [InlineData("[fc00::1]")]
    [InlineData("[fdff::2]")]
    [InlineData("[fe80::1]")]
    [InlineData("[febf::1]")]
    [InlineData("[::ffff:127.0.0.1]")]
    [InlineData("[::ffff:c0a8:101]")]
    public void LocalHostLiteralsAreRejected(string host)
    {
        var uri = new Uri($"https://{host}/");
        Assert.False(ConnectionDiagnostics.IsPublicHost(uri));
        Assert.False(ConnectionDiagnostics.IsSteamFile(uri));
        Assert.False(ConnectionDiagnostics.IsPublicSteamPreview(uri));
    }

    [Theory]
    [InlineData("172.15.255.255")]
    [InlineData("172.32.0.0")]
    [InlineData("192.169.1.1")]
    [InlineData("[2001:db8::1]")]
    [InlineData("[::ffff:8.8.8.8]")]
    [InlineData("unresolvable.invalid")]
    public void NonLocalLiteralsAndNamesDoNotNeedDns(string host)
        => Assert.True(ConnectionDiagnostics.IsPublicHost(new Uri($"https://{host}/")));

    [Theory]
    [InlineData("https://other.invalid/file")]
    [InlineData("http://cdn.steamusercontent.com/file")]
    [InlineData("https://user@cdn.steamusercontent.com/file")]
    [InlineData("https://127.0.0.1/file")]
    public async Task DefaultFilePolicyRejectsBeforeAnyRequest(string url)
    {
        using var dir = new TempDirectory();
        await using var server = new NetworkTransportTests.Server();
        using var routes = new ProxyGenerationProvider(server.Route, "Tests/1");
        using var lease = routes.Acquire();
        using var transport = new DownloaderTransport(new());
        var error = await Assert.ThrowsAsync<NetworkFailure>(() =>
            transport.ProbeLengthAsync(lease, new Uri(url), default));
        Assert.Equal(NetworkError.InvalidContent, error.Reason);
        await using var service = new DownloadService(new(), routes);
        using var item = service.Download(url, Path.Join(dir.Path, "test.vpk"));
        await item.WaitAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(NetworkError.InvalidContent, Assert.IsType<NetworkFailure>(item.Exception).Reason);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task PrepareRedownloadReportsOccupiedPartial()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var dir = new TempDirectory();
        using var routes = new ProxyGenerationProvider(new(ProxyMode.Direct, null), "Tests/1");
        await using var service = new DownloadService(new(), routes);
        string path = Path.Join(dir.Path, "mod.vpk");
        using (File.Create(ResumeRecord.Partial(path)))
            Assert.ThrowsAny<IOException>(() => service.PrepareRedownload(path));
        service.PrepareRedownload(path);
        Assert.Empty(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public void RejectsOversizedAddonEntriesBeforeAllocatingTheirContents()
    {
        using var dir = new TempDirectory();
        string path = Path.Join(dir.Path, "mod.vpk");
        using (var writer = new Package())
        {
            writer.AddFile("addoninfo.txt", "\"AddonInfo\" { \"addontitle\" \"Example\" }"u8.ToArray());
            writer.AddFile("addonimage.jpg", [1, 2, 3]);
            writer.Write(path);
        }
        using var pak = new Package();
        pak.Read(path);
        Assert.Equal("Example", VpkUtils.GetAddonInfo(pak)?.Title);
        Assert.Equal(new byte[] { 1, 2, 3 }, VpkUtils.GetAddonImage(pak));
        pak.FindEntry("addoninfo.txt")!.Length = 2 * 1024 * 1024 + 1;
        pak.FindEntry("addonimage.jpg")!.Length = 32 * 1024 * 1024 + 1;
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Null(VpkUtils.GetAddonInfo(pak));
        Assert.Null(VpkUtils.GetAddonImage(pak));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 2 * 1024 * 1024);
    }

    [Fact]
    public void ExcessiveEntryCountAcrossGroupsIsNotCached()
    {
        using var dir = new TempDirectory();
        string path = Path.Join(dir.Path, "many.vpk");
        // Write a VPK v1 directory directly to avoid building 200,001 payloads in memory.
        using (var writer = new BinaryWriter(File.Create(path)))
        {
            writer.Write(0x55aa1234u);
            writer.Write(1u);
            writer.Write(0u);
            void Group(string extension, int count)
            {
                writer.Write(System.Text.Encoding.ASCII.GetBytes(extension + "\0 \0"));
                for (int i = 0; i < count; i++)
                {
                    writer.Write(System.Text.Encoding.ASCII.GetBytes($"{i}\0"));
                    writer.Write(0u); // CRC
                    writer.Write((ushort)0); // Preload bytes
                    writer.Write((ushort)0x7fff); // Embedded data
                    writer.Write(0u); // Offset
                    writer.Write(0u); // Length
                    writer.Write(ushort.MaxValue);
                }
                writer.Write((ushort)0); // End of files and directories
            }
            Group("txt", 100_000);
            Group("vmt", 100_001);
            writer.Write((byte)0);
            uint treeSize = (uint)writer.BaseStream.Position - 12;
            writer.Seek(8, SeekOrigin.Begin);
            writer.Write(treeSize);
        }
        using (var pak = new Package())
        {
            pak.Read(path);
            Assert.Equal(VpkArchiveCache.MaxEntriesPerArchive + 1, pak.Entries!.Values.Sum(group => group.Count));
        }
        var result = VpkArchiveCache.InspectOrRead(path);
        Assert.True(result.Exists);
        Assert.False(result.IsValid);
        Assert.Null(result.Files);
        Assert.False(VpkArchiveCache.TryGetCachedFiles(path, out _));
    }
}
