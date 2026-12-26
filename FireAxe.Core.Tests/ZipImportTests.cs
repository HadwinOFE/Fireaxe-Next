using System.IO.Hashing;
using System.Text;
using Xunit;

namespace FireAxe.Core.Tests;

public sealed class ZipImportTests
{
    private const string Sample = "【Map】猎人巢穴 Lair of the Hunters";
    private static readonly byte[] SampleBytes = Convert.FromHexString(
        "A1BE4D6170A1BFC1D4C8CBB3B2D1A8204C616972206F66207468652048756E746572732E76706B");
    internal static string CreateSample(string directory) => Archive(directory, new Item(SampleBytes));
    private sealed record Item(byte[] Name, ushort Flags = 0, byte[]? Extra = null,
        byte[]? LocalName = null, byte[]? LocalExtra = null);

    // Stored entries so the tests control the exact bytes of both ZIP headers.
    private static string Archive(string directory, params Item[] items)
    {
        string path = Path.Join(directory, "pack.zip");
        using var writer = new BinaryWriter(File.Create(path));
        var offsets = new List<uint>();
        void WriteHeader(Item item, int index, bool central)
        {
            byte[] name = central ? item.Name : item.LocalName ?? item.Name;
            byte[] extra = (central ? item.Extra : item.LocalExtra ?? item.Extra) ?? [];
            writer.Write(central ? 0x02014b50 : 0x04034b50);
            if (central) writer.Write((ushort)20);
            writer.Write((ushort)20);
            writer.Write(item.Flags);
            writer.Write((ushort)0);
            writer.Write(0);
            writer.Write(Crc32.HashToUInt32([(byte)index]));
            writer.Write(1);
            writer.Write(1);
            writer.Write((ushort)name.Length);
            writer.Write((ushort)extra.Length);
            if (central)
            {
                writer.Write(new byte[10]);
                writer.Write(offsets[index]);
            }
            writer.Write(name);
            writer.Write(extra);
            if (!central) writer.Write((byte)index);
        }
        for (int i = 0; i < items.Length; i++)
        {
            offsets.Add((uint)writer.BaseStream.Position);
            WriteHeader(items[i], i, false);
        }
        uint start = (uint)writer.BaseStream.Position;
        for (int i = 0; i < items.Length; i++) WriteHeader(items[i], i, true);
        uint size = (uint)writer.BaseStream.Position - start;
        writer.Write(0x06054b50);
        writer.Write(0);
        writer.Write((ushort)items.Length);
        writer.Write((ushort)items.Length);
        writer.Write(size);
        writer.Write(start);
        writer.Write((ushort)0);
        return path;
    }

    private static byte[] UnicodeField(byte[] raw, byte[] unicode, byte version = 1, bool wrongCrc = false)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write((ushort)0x7075);
        writer.Write((ushort)(unicode.Length + 5));
        writer.Write(version);
        writer.Write(Crc32.HashToUInt32(raw) ^ (wrongCrc ? 1u : 0u));
        writer.Write(unicode);
        return bytes.ToArray();
    }

    [Fact]
    public void MixedFlagsAndUnicodeFieldsRespectDeclaredNamesAndRejectBrokenEfs()
    {
        using var temp = new TempDirectory();
        var raw = "fallback.vpk"u8.ToArray();
        var tagged = "🎯中文.vpk"u8.ToArray();
        var other = "other.vpk"u8.ToArray();
        string zip = Archive(temp.Path,
            new(tagged, 0x800, UnicodeField(tagged, "ignored.vpk"u8.ToArray())),
            new(raw, Extra: UnicodeField(raw, "新名字.vpk"u8.ToArray())),
            new(raw, Extra: UnicodeField(raw, "ignored.vpk"u8.ToArray(), wrongCrc: true)),
            new(other, Extra: UnicodeField(other, "ignored.vpk"u8.ToArray(), version: 2)),
            new("plain.vpk"u8.ToArray(), Extra: UnicodeField("plain.vpk"u8.ToArray(), [0xff])),
            new("a�.vpk"u8.ToArray(), 0x800),
            new(SampleBytes),
            new("未标记.vpk"u8.ToArray()),
            new([0xff, .. ".vpk"u8], 0x800),
            new("local.vpk"u8.ToArray(), LocalExtra: UnicodeField("local.vpk"u8.ToArray(), "本地头.vpk"u8.ToArray())));
        string target = Path.Join(temp.Path, "out");
        var result = ArchiveVpkExtractor.ExtractVpkFiles(zip, target);
        string[] expected = ["🎯中文", "新名字", "fallback", "other", "plain", "a�", Sample, "未标记", "本地头"];
        Assert.Equal(expected.Length, result.ExtractedFileCount);
        Assert.Single(result.FailedEntryNames);
        for (int i = 0; i < expected.Length; i++)
            Assert.Equal((byte)(i == 8 ? 9 : i), Assert.Single(File.ReadAllBytes(Path.Join(target, expected[i] + ".vpk"))));
        Assert.False(File.Exists(Path.Join(target, "ignored.vpk")));
    }

    [Fact]
    public async Task ExplicitChoicesArePerEntryAndReuseIsScopedToOneArchive()
    {
        using var temp = new TempDirectory();
        string library = Directory.CreateDirectory(Path.Join(temp.Path, "lib")).FullName;
        await using var root = Open(library, "");
        using var block = root.BlockAutoCheck();
        static byte[] Bytes(int page, string value) => CodePagesEncodingProvider.Instance.GetEncoding(page)!.GetBytes(value);
        string zip = Archive(temp.Path,
            new(SampleBytes), new(Bytes(932, "マップ.vpk")), new(Bytes(54936, "地图🎯.vpk")),
            new(Bytes(437, "café.vpk")), new("🗺️.vpk"u8.ToArray(), 0x800),
            new(Bytes(437, "café2.vpk")));
        int prompts = 0;
        var result = await new AddonImportQueue(root).DropAsync(null, [zip], chooseName: request =>
        {
            Assert.Equal("pack.zip", request.Archive);
            prompts++;
            var desired = Assert.Single(request.Options, o => o.Path == Sample + ".vpk"
                || o.Path is "マップ.vpk" or "地图🎯.vpk" or "café.vpk");
            return Task.FromResult<ZipNameSelection?>(new(desired.CodePage, desired.CodePage == 437));
        });
        Assert.Empty(result!.FailedArchiveNames);
        Assert.Empty(result.FailedFileNames);
        Assert.InRange(prompts, 3, 4);
        Assert.Equal(6, result.Import!.SuccessCount);
        foreach (string name in new[] { Sample, "マップ", "地图🎯", "café", "🗺️", "café2" })
            Assert.True(File.Exists(Path.Join(library, "pack", name + ".vpk")), name);
    }

    [Fact]
    public async Task CancellingAmbiguityDoesNotWriteEarlierEntriesOrRenameExistingMods()
    {
        using var temp = new TempDirectory();
        string library = Directory.CreateDirectory(Path.Join(temp.Path, "lib")).FullName;
        await using var root = Open(library, "");
        using var block = root.BlockAutoCheck();
        var existing = AddonNode.Create<LocalVpkAddon>(root);
        existing.Name = "我的�名称";
        File.WriteAllBytes(existing.FullFilePath, [42]);
        string zip = Archive(temp.Path, new("first.vpk"u8.ToArray()), new(SampleBytes));
        var imports = new AddonImportQueue(root);
        var result = await imports.DropAsync(null, [zip], chooseName: prompt =>
        {
            Assert.Equal(Sample + ".vpk", prompt.Options[0].Path);
            Assert.Contains(prompt.Options, o => o.CodePage == 437);
            return Task.FromResult<ZipNameSelection?>(null);
        });
        Assert.Empty(result!.FailedArchiveNames);
        Assert.Null(result.Import);
        Assert.Same(existing, Assert.Single(root.Nodes));
        Assert.Equal("我的�名称", existing.Name);
        Assert.Equal(42, Assert.Single(File.ReadAllBytes(existing.FullFilePath)));
        Assert.False(Directory.Exists(Path.Join(library, "pack")));
    }

    [Fact]
    public void DecodedNamesCannotEscapeOverwriteOrAlias()
    {
        using var temp = new TempDirectory();
        var raw = "alias.vpk"u8.ToArray();
        string zip = Archive(temp.Path, new("/absolute.vpk"u8.ToArray()), new(@"\\host\unc.vpk"u8.ToArray()),
            new("C:drive.vpk"u8.ToArray()), new("x:ads.vpk"u8.ToArray()), new("aux.VPK"u8.ToArray()),
            new("COM1.txt/file.vpk"u8.ToArray()), new("a/../b.vpk"u8.ToArray()),
            new(raw, Extra: UnicodeField(raw, "../escape.vpk"u8.ToArray())),
            new("A/café.vpk"u8.ToArray(), 0x800), new("a/CAFE\u0301.vpk"u8.ToArray(), 0x800),
            new("B/one.vpk"u8.ToArray()), new("b/ONE.vpk"u8.ToArray()));
        string target = Path.Join(temp.Path, "out");
        var result = ArchiveVpkExtractor.ExtractVpkFiles(zip, target);
        Assert.Equal(8, result.UnsafeEntryKeys.Count);
        Assert.Equal(2, result.SkippedFileNames.Count);
        Assert.Equal(2, result.ExtractedFileCount);
        Assert.Equal(8, Assert.Single(File.ReadAllBytes(Path.Join(target, "A", "café.vpk"))));
        Assert.Equal(10, Assert.Single(File.ReadAllBytes(Path.Join(target, "B", "one.vpk"))));
        Assert.False(File.Exists(Path.Join(temp.Path, "escape.vpk")));
    }

    [Fact]
    public void ExistingDecomposedNameIsNotDuplicated()
    {
        using var temp = new TempDirectory();
        string target = Directory.CreateDirectory(Path.Join(temp.Path, "out")).FullName;
        string existing = Path.Join(target, "CAFE\u0301.vpk");
        File.WriteAllBytes(existing, [97]);
        var zip = Archive(temp.Path, new Item("café.vpk"u8.ToArray(), 0x800));
        var result = ArchiveVpkExtractor.ExtractVpkFiles(zip, target);
        Assert.Equal("café.vpk", Assert.Single(result.SkippedFileNames));
        Assert.Equal(existing, Assert.Single(Directory.GetFiles(target)));
        Assert.Equal(97, Assert.Single(File.ReadAllBytes(existing)));
    }

    [Fact]
    public void ReparsePointAndCancelledExtractionLeaveExistingDataIntact()
    {
        using var temp = new TempDirectory();
        string target = Directory.CreateDirectory(Path.Join(temp.Path, "out")).FullName;
        string other = Directory.CreateDirectory(Path.Join(temp.Path, "other")).FullName;
        Directory.CreateSymbolicLink(Path.Join(target, "linked"), other);
        var path = Archive(temp.Path, new("linked/out.vpk"u8.ToArray()), new("ok.vpk"u8.ToArray()));
        var result = ArchiveVpkExtractor.ExtractVpkFiles(path, target);
        Assert.Single(result.UnsafeEntryKeys);
        Assert.Empty(Directory.GetFileSystemEntries(other));
        string previous = Path.Join(target, "ok.vpk.extracting");
        File.WriteAllText(previous, "mine");
        using var stop = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => ArchiveVpkExtractor.ExtractVpkFiles(path,
            target, (_, _) => stop.Cancel(), cancellationToken: stop.Token));
        Assert.Equal("mine", File.ReadAllText(previous));
        Assert.Equal(1, Assert.Single(File.ReadAllBytes(Path.Join(target, "ok.vpk"))));
    }

    [Fact]
    public void ConflictingHeadersFailBeforeExtraction()
    {
        using var temp = new TempDirectory();
        string target = Path.Join(temp.Path, "out");
        string zip = Archive(temp.Path, new("good.vpk"u8.ToArray()),
            new("one.vpk"u8.ToArray(), LocalName: "two.vpk"u8.ToArray()));
        Assert.Throws<InvalidDataException>(() => ArchiveVpkExtractor.ExtractVpkFiles(zip, target));
        Assert.False(Directory.Exists(target));
    }

    // Tiny independent RAR4 (stored) and 7z (libarchive) fixtures. Each holds sample.vpk = 0x2A.
    [Theory]
    [InlineData(".rar", "526172211A0700CF907300000D00000000000000D1F27400802A000100000001000000025B26B9090000215014300A002000000073616D706C652E76706B2A04B07B00000700")]
    [InlineData(".7z", "377ABCAF271C0003A81887D90B000000000000005400000000000000C6E2D3D8001541FBFFFFFFE00000000104060001090B00070B01000123030101055D000080000C0100080A015B26B90900000501111700730061006D0070006C0065002E00760070006B000000140A01000000056936C0D501150601002080A4810000")]
    public void OtherArchiveFormatsKeepTheirNativeReader(string extension, string hex)
    {
        using var temp = new TempDirectory();
        string archive = Path.Join(temp.Path, "sample" + extension);
        File.WriteAllBytes(archive, Convert.FromHexString(hex));
        string target = Path.Join(temp.Path, "out");
        Assert.Equal(1, ArchiveVpkExtractor.ExtractVpkFiles(archive, target).ExtractedFileCount);
        Assert.Equal(42, Assert.Single(File.ReadAllBytes(Path.Join(target, "sample.vpk"))));
    }

    [Fact]
    public void BadPayloadIsNeverPublishedAndOnlyOurStagingFileIsRemoved()
    {
        using var temp = new TempDirectory();
        string zip = Archive(temp.Path, new Item("bad.vpk"u8.ToArray()));
        using (var stream = File.OpenWrite(zip))
        {
            stream.Position = 30 + "bad.vpk".Length;
            stream.WriteByte(42);
        }
        string target = Directory.CreateDirectory(Path.Join(temp.Path, "out")).FullName;
        string other = Path.Join(target, "bad.vpk.extracting");
        File.WriteAllText(other, "keep");
        var result = ArchiveVpkExtractor.ExtractVpkFiles(zip, target);
        Assert.Equal("bad.vpk", Assert.Single(result.FailedEntryNames));
        Assert.Equal(other, Assert.Single(Directory.GetFiles(target)));
        Assert.Equal("keep", File.ReadAllText(other));
        string fresh = Path.Join(target, "new");
        Assert.Single(ArchiveVpkExtractor.ExtractVpkFiles(zip, fresh).FailedEntryNames);
        Assert.False(Directory.Exists(fresh));
        Assert.Equal(other, Assert.Single(Directory.GetFileSystemEntries(target)));
    }

    [Fact]
    public void ConflictingUnicodeExtraFieldsAreNotGuessed()
    {
        using var temp = new TempDirectory();
        var raw = "fallback.vpk"u8.ToArray();
        string zip = Archive(temp.Path, new Item(raw, Extra: UnicodeField(raw, "A.vpk"u8.ToArray()),
            LocalExtra: UnicodeField(raw, "B.vpk"u8.ToArray())));
        string target = Path.Join(temp.Path, "out");
        Assert.Throws<InvalidDataException>(() => ArchiveVpkExtractor.ExtractVpkFiles(zip, target));
        Assert.False(Directory.Exists(target));
    }

    private static AddonRoot Open(string directory, string game) => new()
    {
        TaskScheduler = TaskScheduler.Default, DirectoryPath = directory, GamePath = game,
        HttpClient = new HttpClient(new StubHttpMessageHandler()), DownloadService = new FakeDownloadService()
    };

    [Fact]
    public async Task LegacyChineseDropPersistsAndPushesTheActualFile()
    {
        using var temp = new TempDirectory();
        string library = Directory.CreateDirectory(Path.Join(temp.Path, "中文库")).FullName;
        string game = Path.Join(temp.Path, "game");
        Directory.CreateDirectory(GamePathUtils.GetAddonsPath(game));
        string zip = Archive(temp.Path, new Item(SampleBytes));
        string file = Path.Join(library, "pack", Sample + ".vpk");
        Guid id;
        await using (var root = Open(library, game))
        using (root.BlockAutoCheck())
        {
            var result = await new AddonImportQueue(root).DropAsync(null, [zip]);
            Assert.Equal(1, result!.Import!.SuccessCount);
            var mod = Assert.Single(root.GetDescendants().OfType<LocalVpkAddon>());
            Assert.Equal(Sample, mod.Name);
            Assert.Equal(file, mod.FullFilePath);
            Assert.True(File.Exists(file));
            Assert.Single(root.Nodes).IsEnabled = true;
            mod.IsEnabled = true;
            Assert.True(mod.IsEnabledInHierarchy);
            id = mod.Id;
            AddonRoot.SaveFileToDirectory(library, root.CreateSave());
        }
        await using var reopened = Open(library, game);
        using var block = reopened.BlockAutoCheck();
        reopened.LoadSave(AddonRoot.LoadFileFromDirectory(library)!);
        var restored = Assert.Single(reopened.GetDescendants().OfType<LocalVpkAddon>());
        Assert.Equal(id, restored.Id);
        Assert.True(restored.IsEnabledInHierarchy);
        Assert.Equal(file, restored.VpkFilePath);
        var before = Assert.Single((await reopened.InspectDeploymentAsync()).Items);
        Assert.Equal(DeploymentChangeKind.ToAdd, before.Change);
        Assert.Contains(Sample, before.Name);
        Assert.Equal(file, before.Target);
        Assert.Empty(reopened.Push().FailedItems);
        var report = await reopened.InspectDeploymentAsync();
        Assert.Equal((0, 0, 1), (report.ToAdd, report.ToRemove, report.Unchanged));
        var linked = Assert.Single(report.Items);
        Assert.Equal(file, linked.Target);
        Assert.Equal(file, File.ResolveLinkTarget(linked.LinkPath!, true)!.FullName);
    }
}
