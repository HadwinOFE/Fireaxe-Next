using AwAUI;
using AwAUI.Css.Values;
using AwAUI.Desktop;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.AwAUIApp.Services;
using FireAxe.AwAUIApp.Theme;
using FireAxe.AwAUIApp.Views;
using FireAxe.Resources;
using System.IO.Hashing;
using Xunit;

namespace FireAxe.AwAUIApp.Tests;

public sealed class PhaseTwoBTests : IDisposable
{
    private readonly bool _english = AppLocalization.IsEnglish;
    private readonly TestProfile _profile = new();
    private readonly LibrarySession _session;
    private readonly ThumbnailCacheService _thumbs = new();
    private readonly ToolWindowManager _router;
    private readonly AppState _state = new() { Animations = false };
    private readonly IDisposable _block;
    private AddonNode? _located;
    private AddonRoot Library => _session.Library;
    private LibraryTools Tools => new(_session, _state, _thumbs, n => _located = n, _router);

    public PhaseTwoBTests()
    {
        AppLocalization.SetEnglish(false);
        _session = LibrarySession.OpenSandbox(_profile.Paths, 1);
        _block = Library.BlockAutoCheck();
        _router = new(_state, null, _profile.Paths);
    }

    public void Dispose()
    {
        _block.Dispose();
        _session.Dispose();
        _thumbs.Dispose();
        _profile.Dispose();
        AppLocalization.SetEnglish(_english);
    }

    private LocalVpkAddon Mod(string name, bool enabled = true, params (string Name, byte[] Bytes)[] files)
    {
        var addon = AddonNode.Create<LocalVpkAddon>(Library);
        addon.Name = name;
        addon.IsEnabled = enabled;
        if (files.Length == 0) return addon;
        Directory.CreateDirectory(Path.GetDirectoryName(addon.VpkFilePath!)!);
        // A VPK v1 directory with a single embedded archive, no external shards.
        using var writer = new BinaryWriter(File.Create(addon.VpkFilePath!));
        writer.Write(0x55aa1234u);
        writer.Write(1);
        writer.Write(0);
        int offset = 0;
        void Name(string s) => writer.Write(System.Text.Encoding.UTF8.GetBytes(s + "\0"));
        var ordered = new List<byte[]>();
        foreach (var ext in files.GroupBy(f => Path.GetExtension(f.Name)[1..]))
        {
            Name(ext.Key);
            foreach (var dir in ext.GroupBy(f => f.Name[..f.Name.LastIndexOf('/')]))
            {
                Name(dir.Key);
                foreach (var file in dir)
                {
                    Name(Path.GetFileNameWithoutExtension(file.Name));
                    writer.Write(Crc32.HashToUInt32(file.Bytes));
                    writer.Write((ushort)0);
                    writer.Write((ushort)0x7fff);
                    writer.Write(offset);
                    writer.Write(file.Bytes.Length);
                    writer.Write(ushort.MaxValue);
                    offset += file.Bytes.Length;
                    ordered.Add(file.Bytes);
                }
                writer.Write((byte)0);
            }
            writer.Write((byte)0);
        }
        writer.Write((byte)0);
        int length = (int)writer.BaseStream.Position - 12;
        foreach (var bytes in ordered) writer.Write(bytes);
        writer.Seek(8, SeekOrigin.Begin);
        writer.Write(length);
        return addon;
    }

    private RefAddonNode Reference(AddonNode source)
    {
        var reference = AddonNode.Create<RefAddonNode>(Library);
        reference.SourceAddonId = source.Id;
        reference.IsEnabled = true;
        reference.CheckDependenciesSync();
        return reference;
    }

    private static bool Has(HeadlessView v, string text) => v.Elements.Any(e => e.TextContent == text);

    private static Element Named(HeadlessView v, string name) =>
        Assert.Single(v.Elements.Where(e => e.AriaLabel == name).Take(1));

    private static void Click(HeadlessView v, string name)
    {
        v.Click(Named(v, name));
        v.Frame();
    }

    private void VerifyScrollbars(HeadlessView v)
    {
        var colors = new List<CssScrollbarColor>();
        foreach (bool dark in new[] { true, false })
        {
            _state.Dark = dark;
            FireAxeTheme.ApplyVariant(v.Root.Host, dark);
            _state.NotifyChanged();
            v.Frame();
            v.Frame();
            Assert.Equal(ScrollbarStyle.Overlay, v.Root.Host!.Pipeline.EffectiveScrollbarStyle);
            var elements = v.Elements.Where(e => e.ClassName?.Split(' ').Contains("fa-tool-scroll") == true).ToArray();
            Assert.NotEmpty(elements);
            foreach (var item in elements)
            {
                var style = item.ComputedStyle!;
                Assert.Equal(CssScrollbarWidth.Thin, style.ScrollbarWidth);
                Assert.False(style.ScrollbarColor.IsAuto);
                Assert.Equal(CssColor.Transparent, style.ScrollbarColor.Track);
            }
            colors.Add(elements[0].ComputedStyle!.ScrollbarColor);
        }
        Assert.NotEqual(colors[0].Thumb, colors[1].Thumb);
    }

    private (LocalVpkAddon A, LocalVpkAddon B) Pair()
    {
        var a = Mod("Alpha", true, ("scripts/shared.txt", "one\ntwo\n"u8.ToArray()),
            ("materials/shared.vmt", "key old"u8.ToArray()), ("models/test.phy", [1, 2, 3]),
            ("sound/sample.wav", [3, 4]), ("maps/test.bsp", [2]), ("other/data.bin", [5]));
        var b = Mod("Bravo", true, ("scripts/shared.txt", "one\nthree\n"u8.ToArray()),
            ("materials/shared.vmt", "key new"u8.ToArray()), ("models/test.phy", [1, 2, 3]),
            ("sound/sample.wav", [3, 5]), ("maps/test.bsp", [2]), ("other/data.bin", [9]));
        return (a, b);
    }

    [Fact]
    public void ConflictFiltersBatchCacheAndSideBySideDiff()
    {
        var (a, b) = Pair();
        bool manager = false;
        using var window = new VpkAddonConflictListWindow(Tools, () => manager = true);
        using var view = new HeadlessView(window);
        view.Until(() => window.Result != null);
        Assert.Equal(2, window.Mods.Length);
        Assert.Equal(6, window.Batch.Files.Count);
        VerifyScrollbars(view);
        Click(view, Texts.ConflictIgnoreManager);
        Assert.True(manager);
        Click(view, Texts.LocateAddon);
        Assert.Contains(_located, new AddonNode[] { a, b });
        window.Filter("brAVo", 0);
        Assert.Same(b, Assert.Single(window.Mods));
        foreach (int category in Enumerable.Range(1, 6))
        {
            window.Filter("", category);
            Assert.Single(window.Batch.Files);
        }
        window.Filter("shared", 2);
        Assert.Equal("materials/shared.vmt", Assert.Single(window.Batch.Files).File);
        window.Filter("", 0);
        view.Frame();
        Click(view, Texts.ConflictingFiles);
        Click(view, Texts.ConflictBatchCheck);
        view.Until(() => !window.Batch.Running && window.Batch.Summary != null);
        Assert.Equal(Texts.ConflictBatchSummary.FormatNoThrow(2, 4, 0), window.Batch.Summary);
        Assert.True(window.Batch.Files.Single(f => f.File.EndsWith(".phy")).IsIdentical);
        Assert.True(window.Batch.Files.Single(f => f.File.EndsWith(".wav")).IsDifferent);
        window.Batch.Filter = 2;
        Assert.Equal(2, window.Batch.Files.Count(f => f.Visible));
        window.Batch.Filter = 0;
        foreach (var path in new[] { "scripts/shared.txt", "materials/shared.vmt" })
        {
            window.Filter(path, 0);
            var file = Assert.Single(window.Batch.Files);
            view.Until(() => file.FromCache);
            Assert.True(file.IsDifferent);
            Click(view, path);
            view.Until(() => file.Diff != null && Has(view, path.EndsWith(".txt") ? "three" : "key new"));
            Assert.Contains(file.Diff!.Lines, l => l.Left.Changed && l.Right.Changed);
            Assert.Equal(2, file.Participants.Length);
            var cards = view.Elements.Where(e => e.ClassName?.Contains("fa-conflict-participant") == true)
                .Select(e => e.GetBoundingClientRect()).ToArray();
            Assert.Equal(2, cards.Length);
            Assert.True(cards[0].Width > 0 && cards[0].Right <= cards[1].Left);
            Assert.True(cards[0].Top == cards[1].Top, $"{cards[0]} / {cards[1]}");
            Assert.True(Has(view, file.Diff.LeftName));
            Assert.True(Has(view, file.Diff.RightName));
            Assert.True(Has(view, path.EndsWith(".txt") ? "three" : "key new"));
        }
    }

    [Fact]
    public void ThreeWayConfigDiffSelectsPairAndPerModIgnoreKeepsPeers()
    {
        const string path = "scripts/sample.cfg";
        var a = Mod("Alpha", true, (path, "alpha"u8.ToArray()));
        Mod("Bravo", true, (path, "bravo"u8.ToArray()));
        Mod("Charlie", true, (path, "charlie"u8.ToArray()));
        using var window = new VpkAddonConflictListWindow(Tools, () => { });
        using var view = new HeadlessView(window);
        view.Until(() => window.Batch.Files.Count == 1 && Has(view, a.Name));
        var file = Assert.Single(window.Batch.Files);
        Click(view, Texts.ConflictingFiles);
        Click(view, path);
        view.Until(() => file.Diff != null && Has(view, Texts.ConflictDiffRight));
        Assert.True(file.ShowSelectors);
        int next = Enumerable.Range(0, 3).Single(i => i != file.LeftIndex && i != file.RightIndex);
        file.RightIndex = next;
        view.Until(() => file.Diff?.RightName == file.DiffNames[next]);
        Assert.Equal(file.DiffNames[file.LeftIndex], file.Diff!.LeftName);
        Click(view, Texts.ConflictingAddons);
        Click(view, a.Name);
        Click(view, Texts.ConflictIgnoreOnly);
        view.Until(() => window.Mods.Length == 2);
        Assert.DoesNotContain(a, window.Mods);
        Assert.Contains(path, a.ConflictIgnoringFiles);
        Assert.Empty(_session.Settings.CustomVpkConflictIgnoreRules);
        Assert.Equal(2, Assert.Single(window.Batch.Files).Participants.Length);
    }

    [Fact]
    public void ResolutionRechecksTiedReferencesAndPersistsGlobalAndModExclusions()
    {
        var (a, b) = Pair();
        var reference = Reference(a);
        using var window = new VpkAddonConflictListWindow(Tools, () => { });
        using var view = new HeadlessView(window);
        view.Until(() => window.Result?.HasConflict == true);
        window.Prefer(a);
        view.Until(() => window.Result?.HasConflict == false);
        Assert.True(a.Priority > b.Priority);
        Assert.Equal(a.Priority, reference.Priority);
        a.Priority = reference.Priority = b.Priority;
        window.Scan();
        view.Until(() => window.Result?.HasConflict == true);
        window.Disable(a);
        view.Until(() => window.Result?.HasConflict == false);
        Assert.False(reference.IsEnabled);
        Assert.False(a.IsEnabled);
        Click(view, Texts.Enable);
        view.Until(() => window.Result?.HasConflict == true);
        Assert.True(reference.IsEnabled);
        window.IgnoreGlobal("scripts/shared.txt");
        view.Until(() => window.Batch.Files.Count == 5);
        using var saved = new AppSettings(_profile.Paths);
        Assert.Contains("scripts/shared.txt", saved.CustomVpkConflictIgnoreRules);
        window.Ignore(b);
        view.Until(() => window.Result?.HasConflict == false);
        Assert.True(b.IsConflictCheckIgnored);
        Assert.Empty(a.Problems.OfType<VpkAddonConflictProblem>());
    }

    [Fact]
    public async Task IgnoreManagerHandlesReferencesLegacyAndSandboxRules()
    {
        var addon = Mod("Ignore");
        var reference = Reference(addon);
        addon.AddConflictIgnoringFile("materials/a.vmt");
        using var window = new VpkConflictIgnoreManagerWindow(Tools);
        using var view = new HeadlessView(window);
        Assert.Same(addon, Assert.Single(window.Legacy));
        window.Convert(addon);
        view.Frame();
        Assert.Empty(addon.ConflictIgnoringFiles);
        Assert.Contains(reference, window.Rows);
        Assert.Contains(addon, window.Rows);
        VerifyScrollbars(view);
        var thumbnails = view.Elements.Where(e => e.AriaLabel == Texts.LocateAddon && e.ClassName?.Contains("fa-tool-locate") == true).ToArray();
        Assert.True(thumbnails.Length == 2, string.Join(", ", view.Elements.Where(e => e.AriaLabel != null)
            .Select(e => $"{e.ClassName}: {e.AriaLabel}")));
        view.Click(thumbnails[Array.IndexOf(window.Rows, reference)]);
        Assert.Same(reference, _located);
        window.SetIgnored([reference], false);
        Assert.False(addon.IsConflictCheckIgnored);
        Assert.Empty(window.Rows);
        window.SetIgnored([reference], true);
        Assert.True(addon.IsConflictCheckIgnored);
        Click(view, Texts.ConflictIgnoreRules);
        window.AddRules([" ./models/**/a?.mdl", "# ignored", "MODELS/**/A?.MDL", "sound/"]);
        Assert.Equal(2, window.Rules.Length);
        Assert.True(Library.VpkAddonConflictCheckSettings.IgnoringFileSet.ShouldIgnore("models/a1.mdl"));
        Assert.True(Library.VpkAddonConflictCheckSettings.IgnoringFileSet.ShouldIgnore(
            CommonVpkAddonConflictIgnoringFiles.HalfLife2.First()));
        var path = Path.Join(_profile.Paths.RootDirectory, "rules.txt");
        await window.ExportAsync(path);
        window.RemoveRules(window.Rules);
        Assert.Empty(window.Rules);
        await window.ImportAsync([path]);
        Assert.Equal(["models/**/a?.mdl", "sound/"], window.Rules);
        await Assert.ThrowsAsync<IOException>(() => window.ImportAsync([Path.Join(_profile.Paths.RootDirectory, "..", "bad.txt")]));
        await Assert.ThrowsAsync<IOException>(() => window.ExportAsync(Path.ChangeExtension(path, ".json")));
        window.RemoveRules(["sound/"]);
        Assert.False(Library.VpkAddonConflictCheckSettings.IgnoringFileSet.ShouldIgnore("sound/random.wav"));
    }

    [Fact]
    public void LegacyDirectoryImportsOnceAndKeepsOriginal()
    {
        using var profile = new TestProfile();
        var dir = Directory.CreateDirectory(Path.Join(profile.Paths.SettingsDirectory, "CustomVpkAddonConflictIgnoringFiles"));
        string path = Path.Join(dir.FullName, "custom.TXT");
        File.WriteAllText(path, "./models/\n# comment\n*.bik");
        File.WriteAllText(Path.Join(dir.FullName, "README.txt"), "*");
        using (var first = new AppSettings(profile.Paths))
        {
            Assert.True(first.HasMigratedLegacyConflictIgnoreFiles);
            Assert.Equal(["models/", "*.bik"], first.CustomVpkConflictIgnoreRules);
            first.CustomVpkConflictIgnoreRules = ["*.ini"];
            first.Save();
        }
        using var second = new AppSettings(profile.Paths);
        Assert.Equal(["*.ini"], second.CustomVpkConflictIgnoreRules);
        Assert.Contains("*.bik", File.ReadAllText(path));
    }

    // Packed VTX layout from the Core analyzer fixture.
    private static void Put(byte[] data, int offset, int value) => BitConverter.GetBytes(value).CopyTo(data, offset);

    private static byte[] Mesh(int extension, int bodies, int indices, int strips = 1)
    {
        int groupSize = 25 + extension, stripSize = 27 + extension;
        int chunk = 8 + 12 + 9 + 2 * (groupSize + strips * stripSize);
        byte[] data = new byte[36 + bodies * (8 + chunk)];
        Put(data, 0, 7);
        Put(data, 28, bodies);
        Put(data, 32, 36);
        for (int i = 0; i < bodies; i++)
        {
            int body = 36 + 8 * i, model = 36 + bodies * 8 + chunk * i;
            Put(data, body, 1);
            Put(data, body + 4, model - body);
            Put(data, model, 1);
            Put(data, model + 4, 8);
            Put(data, model + 8, 1);
            Put(data, model + 12, 12);
            Put(data, model + 20, 2);
            Put(data, model + 24, 9);
            for (int j = 0; j < 2; j++)
            {
                int group = model + 29 + j * groupSize;
                int strip = model + 29 + 2 * groupSize + j * strips * stripSize;
                Put(data, group + 16, strips);
                Put(data, group + 20, strip - group);
                for (int k = 0; k < strips; k++, strip += stripSize)
                {
                    Put(data, strip, indices);
                    Put(data, strip + 4, k * indices);
                    Put(data, strip + 8, indices);
                    data[strip + 18] = (byte)(j + 1);
                }
            }
        }
        return data;
    }


    [Fact]
    public async Task RealUsageBreakdownTagsScopeAndCopy()
    {
        byte[] tex = new byte[64], mdl = new byte[176], vvd = new byte[64];
        "VTF\0"u8.CopyTo(tex);
        Put(tex, 4, 7);
        Put(tex, 8, 1);
        Put(tex, 12, 64);
        Put(tex, 16, 4096 | 4096 << 16);
        Put(tex, 24, 1);
        tex[56] = 1;
        "IDST"u8.CopyTo(mdl);
        Put(mdl, 4, 48);
        Put(mdl, 156, 128);
        "IDSV"u8.CopyTo(vvd);
        Put(vvd, 4, 4);
        Put(vvd, 12, 2);
        Put(vvd, 16, 600);
        var map = Mod("Map", true, ("materials/a.vtf", tex), ("models/b.mdl", mdl),
            ("models/b.vvd", vvd), ("models/b.dx90.vtx", Mesh(0, 2, 30)), ("sound/c.wav", [3]),
            ("maps/d.bsp", [1]), ("scripts/e.cfg", [4]), ("other/f.bin", [5]));
        map.AddTag("red");
        map.AddTag("blue");
        var other = Mod("Large", false, ("scripts/a.cfg", new byte[4096]));
        other.AddTag("red");
        using var window = new VpkResourceUsageWindow(Tools);
        using var view = new HeadlessView(window);
        var model = window.Model;
        view.Until(() => !model.Busy && model.Rows.Length != 0);
        var row = Assert.Single(model.Rows);
        Assert.Equal(0, model.Scope);
        Assert.Equal(4096 * 4096 * 4L, row.Usage.TotalEstimatedVramBytes);
        Assert.Equal(76, row.Usage.TotalLod0Triangles);
        Assert.Equal(600, row.Usage.TotalLod0Vertices);
        Assert.Equal(128, row.Usage.MaxBoneCount);
        Assert.True(row.High && row.CompositeScore > 0);
        Assert.All(row.AssetLegend, item => Assert.False(item.Empty));
        Assert.Contains(VpkResourceUsageRow.Size(0), model.Summary);
        Assert.Contains(VpkResourceUsageRow.Size(new FileInfo(map.VpkFilePath!).Length), model.Summary);
        var segments = view.Elements.Where(e => e.ClassName?.Contains("fa-usage-segment") == true)
            .Select(e => e.GetBoundingClientRect()).ToArray();
        Assert.Equal(6, segments.Length);
        Assert.All(segments, s => Assert.True(s.Width > 0 && s.Height > 0));
        var largest = Enumerable.Range(0, 6).MaxBy(row.Ratio);
        Assert.True(segments[largest].Width > segments[5].Width,
            string.Join(", ", segments.Select((r, i) => $"{row.Ratio(i):P1} {r.Width}px")));
        VerifyScrollbars(view);
        Click(view, Texts.DependencyLocate);
        Assert.Same(map, _located);
        Click(view, Texts.Disable);
        Assert.False(map.IsEnabled);
        Assert.True(model.Stale);
        Assert.Contains(view.Elements, e => e.ClassName?.Contains("fa-usage-off") == true);
        Click(view, Texts.Enable);
        Assert.True(map.IsEnabled);
        var rescan = model.ChangeScope(1);
        view.Until(() => rescan.IsCompleted);
        Assert.True(rescan.IsCompletedSuccessfully);
        view.Frame();
        Assert.Contains(model.Rows, r => r.Target.Addon == other);
        model.Sort = 5;
        Assert.Same(other, model.Rows[0].Target.Addon);
        model.TagFilterItems.Single(t => t.Tag == "red").IsSelected = true;
        model.TagFilterItems.Single(t => t.Tag == "blue").IsSelected = true;
        Assert.Equal(2, model.Rows.Length);
        model.TagMatchMode = 1;
        Assert.Same(map, Assert.Single(model.Rows).Target.Addon);
        model.ClearTagSelection();
        model.Search = "Large";
        Assert.Same(other, Assert.Single(model.Rows).Target.Addon);
        view.Frame();
        Assert.True(await window.CopySummary());
        Assert.Equal(model.Selected!.Details, await view.Root.Platform.Clipboard.GetTextAsync());
    }

    [Fact]
    public void ScansCanBeCancelledBeforeTheFirstReadAndRestarted()
    {
        var a = Mod("A", true, ("scripts/sample.cfg", [1, 2]));
        var b = Mod("B", false);
        File.Copy(a.VpkFilePath!, b.VpkFilePath!);
        using (var usage = new VpkResourceUsageWindow(Tools))
        {
            var model = usage.Model;
            void Cancel() { if (model.Busy) model.Cancel(); }
            model.Changed += Cancel;
            using var view = new HeadlessView(usage);
            view.Until(() => !model.Busy);
            Assert.Empty(model.Rows);
            model.Changed -= Cancel;
            Click(view, Texts.UsageScan);
            view.Until(() => !model.Busy && model.Rows.Length > 0);
            Assert.Same(a, Assert.Single(model.Rows).Target.Addon);
        }
        using (var duplicates = new VpkDuplicateFinderWindow(Tools))
        {
            var model = duplicates.Model;
            void Cancel() { if (model.Busy) model.Cancel(); }
            model.Changed += Cancel;
            using var view = new HeadlessView(duplicates);
            Click(view, Texts.VpkDuplicateStart);
            view.Until(() => !model.Busy && model.HasReport);
            Assert.True(model.Report!.WasCancelled);
            Assert.Contains(Texts.VpkDuplicateCancelled, model.Summary!);
            model.Changed -= Cancel;
            Click(view, Texts.VpkDuplicateRestart);
            view.Until(() => !model.Busy && model.Report?.WasCancelled == false);
            Assert.Single(model.Report!.Groups);
        }
    }

    [Fact]
    public void DuplicateScanIsOnDemandIncludesDisabledAndKeepsFiles()
    {
        var a = Mod("First", true, ("scripts/x.txt", "same"u8.ToArray()));
        var b = Mod("Second", false);
        File.Copy(a.VpkFilePath!, b.VpkFilePath!);
        Mod("Distinct", true, ("scripts/x.txt", "else"u8.ToArray()));
        using var window = new VpkDuplicateFinderWindow(Tools);
        using var view = new HeadlessView(window);
        Assert.Null(window.Model.Report);
        Assert.True(Has(view, Texts.VpkDuplicateIdle));
        Click(view, Texts.VpkDuplicateStart);
        view.Until(() => window.Model.HasReport && Has(view, b.Name));
        var report = window.Model.Report!;
        Assert.Equal(1, report.DuplicateGroupCount);
        Assert.Equal(2, report.DuplicateFileCount);
        Assert.Equal(new FileInfo(a.VpkFilePath!).Length, report.ReclaimableBytes);
        Assert.NotEmpty(report.SkippedFiles);
        Assert.Contains(Texts.VpkDuplicateSkipped.FormatNoThrow(report.SkippedFiles.Length), window.Model.Summary!);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(a.VpkFilePath!))),
            report.Groups[0].Sha256);
        VerifyScrollbars(view);
        Click(view, Texts.DependencyLocate);
        Assert.Same(a, _located);
        Click(view, Texts.Enable);
        Assert.True(b.IsEnabled);
        Assert.True(File.Exists(a.VpkFilePath) && File.Exists(b.VpkFilePath));
        window.Model.Search = "second";
        Assert.Single(window.Model.Groups);
        window.Model.Search = "absent";
        Assert.Equal(Texts.VpkDuplicateNoMatch, window.Model.Prompt);
    }

    [Fact]
    public void TreeNavigatesBothDirectionsFiltersFocusAndBrokenLinks()
    {
        var a = Mod("Alpha");
        var b = Mod("Bravo");
        var c = Mod("Charlie", false);
        var d = Mod("Delta", false);
        a.AddDependentAddon(b.Id);
        b.AddDependentAddon(a.Id);
        c.AddDependentAddon(d.Id);
        var missing = Guid.NewGuid();
        d.AddDependentAddon(missing);
        using var tree = new AddonDependencyTreeWindow(Tools);
        using var view = new HeadlessView(tree);
        var model = tree.Model;
        Assert.Equal(0, model.Direction);
        Assert.True(model.CanClean);
        Assert.Equal(1, model.MissingCount);
        VerifyScrollbars(view);
        Click(view, Texts.DependencyForward);
        Assert.Equal(1, model.Direction);
        Click(view, Texts.DependencyReverse);
        Assert.Equal(0, model.Direction);
        Click(view, Texts.DependencyLocate);
        Assert.NotNull(_located);

        var parent = model.VisibleRows[0];
        void Key(PhysicalKey key) { view.Window.TypeKey(key); view.Frame(); }
        view.Elements.First(e => e.ClassName?.Contains("fa-tool-page") == true && e.AriaLabel == Texts.DependencyTree).Focus();
        Key(PhysicalKey.ArrowDown);
        Assert.Same(parent, tree.Selected);
        Key(PhysicalKey.ArrowRight);
        Assert.True(parent.IsExpanded);
        Key(PhysicalKey.ArrowRight);
        Assert.Same(parent, tree.Selected!.Parent);
        Key(PhysicalKey.ArrowUp);
        Assert.Same(parent, tree.Selected);
        Key(PhysicalKey.ArrowLeft);
        Assert.False(parent.IsExpanded);
        Assert.True(parent.IsEnabledState);
        Click(view, Texts.Disable);
        Assert.True(parent.IsDisabledState);
        Click(view, Texts.Enable);
        Assert.True(parent.IsEnabledState);
        model.Filter = 1;
        Assert.DoesNotContain(model.VisibleRows, r => r.Id == missing || r.Addon == d);
        Assert.Contains(model.VisibleRows, r => r.Addon == b);
        model.Filter = 2;
        Assert.Contains(model.VisibleRows, r => r.Id == missing && r.IsMissing);
        Assert.Contains(model.VisibleRows, r => r.Addon == a);
        model.Search = "not found";
        Assert.True(model.IsEmpty);
        tree.FocusOn(new(a));
        view.Frame();
        Assert.True(model.HasFocus);
        Assert.True(Has(view, model.FocusText));
        Assert.Equal(0, model.Filter);
        Assert.Contains(model.VisibleRows, row => row.IsCycle && !row.CanExpand);
        Click(view, Texts.DependencyLibrary);
        Assert.False(model.HasFocus);
        Assert.Equal((1, 1), tree.CleanBroken());
        Assert.False(model.CanClean);
        Assert.False(d.ContainsDependentAddon(missing));
    }

    [Fact]
    public void LargeDependencyTreeVirtualizesAndFollowsKeyboardSelection()
    {
        var dependency = Mod("Shared");
        for (int i = 0; i < 160; i++) Mod($"Consumer {i}").AddDependentAddon(dependency.Id);
        using var tree = new AddonDependencyTreeWindow(Tools);
        using var view = new HeadlessView(tree);
        tree.FocusOn(new(dependency));
        view.Frame();
        var rows = tree.Model.VisibleRows;
        Assert.Equal(161, rows.Count);
        int MountedRows() => view.Elements.Count(e => e.AriaLabel == Texts.DependencyLocate);
        Assert.InRange(MountedRows(), 1, 30);
        view.Elements.First(e => e.ClassName?.Contains("fa-tool-page") == true && e.AriaLabel == Texts.DependencyTree).Focus();
        for (int i = 0; i <= 24; i++)
        {
            view.Window.TypeKey(PhysicalKey.ArrowDown);
            view.Frame();
        }
        Assert.Same(rows[24], tree.Selected);
        Assert.True(Has(view, rows[24].Name));
        Assert.False(Has(view, rows[0].Name));
        Assert.InRange(MountedRows(), 1, 30);
    }

    [Fact]
    public void TreeUnlinkRequiresCurrentSourceAndRespectsBothSyncChoices()
    {
        var source = Mod("Source");
        var other = Mod("Dependency");
        source.AddDependentAddon(other.Id);
        var local = Reference(source);
        var second = Reference(source);
        using var tree = new AddonDependencyTreeWindow(Tools);
        using var view = new HeadlessView(tree);
        tree.FocusOn(new(other));
        view.Frame();
        Assert.True(Has(view, Texts.DependencySync));
        var edge = tree.Model.VisibleRows.Single(r => r.Addon == local).Link!;
        tree.Unlink(edge, DependencyUnlinkMode.DirectOnly);
        Assert.True(local.ContainsDependentAddon(other.Id));
        tree.Unlink(edge, DependencyUnlinkMode.DisableRefSyncAndRemove);
        Assert.False(local.IsDependenciesSyncEnabled);
        Assert.False(local.ContainsDependentAddon(other.Id));
        Assert.True(source.ContainsDependentAddon(other.Id));
        tree.Unlink(tree.Model.VisibleRows.Single(r => r.Addon == second).Link!, DependencyUnlinkMode.RemoveFromSource);
        Assert.False(source.ContainsDependentAddon(other.Id));
        Assert.False(second.ContainsDependentAddon(other.Id));
        Assert.True(second.IsDependenciesSyncEnabled);
    }

    [Fact]
    public void EmptyProblemListShowsClearStatusAndHint()
    {
        using var problems = new AddonProblemListWindow(Tools, Library.Check);
        using var list = new HeadlessView(problems);
        Assert.True(Has(list, Texts.NoProblemFound));
        Assert.True(Has(list, Texts.ToolEmptyProblemList));
    }

    [Fact]
    public void ProblemGroupsShowProductionDescriptionsAndLiveChecks()
    {
        var a = Mod("Conflict");
        var b = Mod("Dependency");
        var c = Mod("Archive");
        a.SetProblem(new VpkAddonConflictProblem(a));
        _session.Settings.IsAutoEnableDependenciesOnCheck = false;
        b.SetProblem(new AddonDependencyProblem(b));
        var archive = new WorkshopNonVpkArchiveProblem(c)
        {
            Url = "https://example.invalid/workshop.zip", FilePath = "fixture.zip",
            Exception = new WorkshopNonVpkArchiveException("ZIP", "fixture")
        };
        c.SetProblem(archive);
        bool observed = false;
        using var window = new AddonProblemListWindow(Tools, Library.Check);
        using var view = new HeadlessView(window);
        VerifyScrollbars(view);
        foreach (var type in new[] { typeof(WorkshopNonVpkArchiveProblem), typeof(AddonDependencyProblem), typeof(VpkAddonConflictProblem) })
            Assert.True(Has(view, AddonProblemTypeExplanations.Get(type)));
        Assert.True(Has(view, Texts.ProblemsFoundWithCount.FormatNoThrow(Library.ProblemCount)));
        Click(view, Texts.WorkshopNonVpkArchiveProblemTitle);
        Assert.True(Has(view, ObjectExplanationManager.Default.Get(archive)));
        Assert.Contains("example.invalid", ObjectExplanationManager.Default.Get(archive));
        Click(view, Texts.LocateAddon);
        Assert.Same(c, _located);
        Click(view, Texts.AddonEnabled);
        Assert.False(c.IsEnabled);
        Click(view, Texts.ProblematicAddons);
        Assert.True(Has(view, a.Name));
        a.InvalidateProblem<VpkAddonConflictProblem>();
        view.Until(() => !Has(view, a.Name));
        Library.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AddonRoot.CheckTask) && window.Checking) observed = true;
        };
        Click(view, Texts.Check);
        Assert.True(observed);
        view.Until(() => !window.Checking && !Has(view, Texts.Checking));
    }

    [Fact]
    public void AllSixRoutesShareTheWindowManagerAndCloseOnRootSwitch()
    {
        var item = Mod("Focus");
        using var icon = IconLoader.TryLoadAppIcon();
        var router = new ToolWindowManager(_state, icon, _profile.Paths);
        using var shell = new MainAppShell(_session, _state, router, (_, _) => { });
        var platform = new HeadlessPlatform();
        using var builder = AwAppBuilder.Create().UsePlatform(platform).UseSoftwareRenderer()
            .UseShutdownMode(ShutdownMode.OnExplicitShutdown).UseSynchronizationContext(false)
            .UseStyleSheet(AwAUI.Themes.Fluent.FluentTheme.StyleSheet).UseStyleSheet(FireAxeTheme.CreateStyleSheet());
        var app = new WindowTests.TestApplication(router, platform, (main, windows) =>
        {
            shell.OpenConflictListWindow();
            shell.OpenConflictListWindow();
            shell.OpenConflictIgnoreManager();
            shell.OpenResourceUsage();
            shell.OpenDuplicateFinder();
            shell.OpenProblemListWindow();
            shell.OpenDependencyTreeWindow(item);
            var tree = Assert.IsType<AddonDependencyTreeWindow>(windows.Find("dependency-tree")!.Content);
            Assert.Same(item, tree.Model.FocusAddon);
            shell.OpenDependencyTreeWindow();
            Assert.False(tree.Model.HasFocus);
            Assert.Equal(7, windows.Windows.Count);
            var children = windows.Windows.Where(w => w != main).ToArray();
            foreach (bool dark in new[] { false, true })
            {
                _state.Dark = dark;
                _state.NotifyChanged();
                Assert.All(children, w =>
                {
                    Assert.Same(icon, w.Icon);
                    Assert.Same(main, w.Owner);
                    Assert.Equal(dark ? WindowTheme.Dark : WindowTheme.Light, w.Theme);
                    Assert.Equal(ScrollbarStyle.Overlay, w.Host!.Pipeline.EffectiveScrollbarStyle);
                    Assert.Equal(main.TitleBarColor, w.TitleBarColor);
                });
            }
            router.CloseForRoot(Library);
            Assert.All(children, w => Assert.True(w.IsClosed));
            Assert.False(main.IsClosed);
        });
        Assert.Equal(0, builder.RunApplication(app, []));
        app.ThrowIfFailed();
    }
}
