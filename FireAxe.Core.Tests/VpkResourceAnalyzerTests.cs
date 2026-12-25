extern alias Gui;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReactiveUI;
using ReactiveUI.Avalonia;
using SteamDatabase.ValvePak;
using Xunit;
using UsageWindow = Gui::FireAxe.Views.VpkResourceUsageWindow;
using UsageModel = Gui::FireAxe.ViewModels.VpkResourceUsageViewModel;
using JumpMessage = Gui::FireAxe.AddonNodeJumpMessage;

namespace FireAxe.Core.Tests;

[Collection(AvaloniaGuiTestCollection.Name)]
public class VpkResourceAnalyzerTests
{
    private static void Write(string path, params (string Name, byte[] Bytes)[] files)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var package = new Package();
        foreach (var (name, bytes) in files) package.AddFile("assets/" + name, bytes);
        package.Write(path);
    }

    private static void Put(byte[] bytes, int index, int value) => BitConverter.GetBytes(value).CopyTo(bytes, index);

    private static byte[] Texture(int format, int edge = 8, int levels = 1, int flags = 0, int frames = 1, int depth = 1)
    {
        byte[] data = new byte[depth == 1 ? 64 : 80];
        "VTF\0"u8.CopyTo(data);
        Put(data, 4, 7);
        Put(data, 8, depth == 1 ? 1 : 2);
        Put(data, 12, data.Length);
        Put(data, 16, edge | edge << 16);
        Put(data, 20, flags);
        Put(data, 24, frames);
        Put(data, 52, format);
        data[56] = (byte)levels;
        if (depth != 1) data[63] = (byte)depth;
        return data;
    }

    [Fact]
    public void CategoriesAndTextures()
    {
        using var dir = new TempDirectory();
        string path = Path.Combine(dir.Path, "assets.vpk");
        Write(path, ("a.vtf", Texture(13, 5, 3)), ("b.vtf", Texture(15, 8, 4, 0x4100, 3, 2)),
            ("c.vtf", Texture(0, 2048)), ("d.vtf", Texture(2)), ("a.vmt", [1]),
            ("a.phy", [1, 2]), ("a.wav", [3]), ("a.bsp", [4]), ("a.cfg", [5]), ("a.bin", [6]));
        var u = VpkResourceAnalyzer.Analyze(path);
        Assert.False(u.Failed);
        Assert.Equal(new FileInfo(path).Length, u.DiskSizeBytes);
        Assert.True(u.IsMapAddon);
        Assert.Equal(10, u.FileCount);
        Assert.Equal([5, 1, 1, 1, 1, 1], u.Assets.Select(a => a.Count));
        Assert.Equal([273L, 2, 1, 1, 1, 1], u.Assets.Select(a => a.Bytes));
        Assert.Equal(48 + 64 * 36 + 2048 * 2048 * 4 + 192, u.TotalEstimatedVramBytes);
        Assert.Equal(4, u.TextureCount);
        Assert.Equal(2048, u.MaxTextureEdge);
        Assert.Equal(1, u.HighResTextureCount);
        Assert.Equal(2, u.UncompressedTextureCount);
        Assert.Equal(1, u.AnimatedTextureCount);
        Assert.Equal(VpkResourceRiskLevel.Elevated, u.Risk);
        Assert.Equal("RGBA8888", u.TopTextures[0].Format);
        Assert.Equal((long)uint.MaxValue + 2, VpkResourceAnalyzer.Size(new PackageEntry
        {
            FileName = "large", DirectoryName = "assets", TypeName = "bin", Length = uint.MaxValue, SmallData = [1, 2]
        }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(17)]
    [InlineData(64)]
    public void DirectoryPreloadAndEmbeddedDataShareOneHeader(int preload)
    {
        using var dir = new TempDirectory();
        string path = Path.Combine(dir.Path, "preload.vpk");
        var data = Texture(13);
        using (var writer = new BinaryWriter(File.Create(path)))
        {
            writer.Write(0x55aa1234u);
            writer.Write(1u);
            writer.Write(0u);
            writer.Write("vtf\0assets\0good\0"u8);
            writer.Write(0u);
            writer.Write((ushort)preload);
            writer.Write((ushort)0x7fff);
            writer.Write(0u);
            writer.Write(data.Length - preload);
            writer.Write(ushort.MaxValue);
            writer.Write(data, 0, preload);
            writer.Write("bad\0"u8);
            writer.Write(0u);
            writer.Write((ushort)0);
            writer.Write((ushort)0x7fff);
            writer.Write(uint.MaxValue);
            writer.Write(64u);
            writer.Write(ushort.MaxValue);
            writer.Write(new byte[3]);
            int tree = (int)writer.BaseStream.Position - 12;
            writer.Write(data, preload, data.Length - preload);
            writer.Seek(8, SeekOrigin.Begin);
            writer.Write(tree);
        }
        var usage = VpkResourceAnalyzer.Analyze(path);
        Assert.False(usage.Failed);
        Assert.Equal(2, usage.FileCount);
        Assert.Equal(128, usage.Assets[0].Bytes);
        Assert.Equal(32, Assert.Single(usage.TopTextures).Bytes);
    }

    [Fact]
    public void AllSourceFormatsAndInvalidVersions()
    {
        int[] expected = [64, 64, 48, 48, 32, 16, 32, 16, 16, 48, 48, 64, 64, 8, 16, 16,
            64, 32, 32, 32, 8, 32, 32, 64, 128, 128, 64, 64, 192, 256];
        for (int i = 0; i < expected.Length; i++)
            Assert.Equal(expected[i], SourceHeaders.Texture("test", Texture(i, 4))!.Bytes);
        var data = Texture(0);
        foreach (var (index, value) in new[] { (0, 0), (4, 8), (8, 6), (16, 0) })
        {
            var invalid = data.ToArray();
            Put(invalid, index, value);
            Assert.Null(SourceHeaders.Texture("invalid", invalid));
        }
        var mesh = Mesh(0, 1, 30);
        for (int i = 0; i < mesh.Length; i++)
            Assert.Equal(0, SourceHeaders.Triangles(mesh.AsSpan(0, i), default));
    }

    [Fact]
    public async Task AllScopeReportsProgressAndExcludesPending()
    {
        using var dir = new TempDirectory();
        await using var root = new AddonRoot
        {
            TaskScheduler = TaskScheduler.Default, DownloadService = new FakeDownloadService(),
            HttpClient = new HttpClient(new StubHttpMessageHandler()), DirectoryPath = dir.Path
        };
        using var block = root.BlockAutoCheck();
        var addon = AddonNode.Create<LocalVpkAddon>(root);
        addon.Name = "Inactive";
        addon.IsEnabled = false;
        Write(addon.VpkFilePath!, ("a.vtf", Texture(13)));
        Assert.Empty(VpkResourceAnalyzer.Snapshot(root, VpkResourceScope.EnabledOnly));
        var targets = VpkResourceAnalyzer.Snapshot(root, VpkResourceScope.All);
        var progress = new ScanProgress();
        var usage = Assert.Single(await VpkResourceAnalyzer.ScanAsync(targets, progress));
        Assert.Equal(1, usage.TextureCount);
        Assert.Equal(new VpkResourceScanProgress(1, 1), progress.Last);
        var batch = root.Deletions.Begin([addon], DeletionMode.Permanent)!;
        Assert.Empty(VpkResourceAnalyzer.Snapshot(root, VpkResourceScope.All));
        Assert.True(batch.Undo());
        Assert.True((await batch.Completion).Undone);
    }

    private sealed class ScanProgress : IProgress<VpkResourceScanProgress>
    {
        public VpkResourceScanProgress? Last { get; private set; }
        public void Report(VpkResourceScanProgress value) => Last = value;
    }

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

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    public void MultipleStripsPerGroupUsePackedStride(int extension)
    {
        var data = Mesh(extension, 2, 30, strips: 3);
        Assert.Equal(2 * 3 * (10 + 28), SourceHeaders.Triangles(data, default));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(12)]
    [InlineData(16)]
    [InlineData(18)]
    public void InvalidStripFieldsRejectLayout(int offset)
    {
        var data = Mesh(0, 1, 30);
        const int firstStrip = 36 + 8 + 8 + 12 + 9 + 2 * 25;
        data[firstStrip + offset + (offset == 18 ? 0 : offset == 16 ? 1 : 3)] |= 0x80;
        Assert.Equal(0, SourceHeaders.Triangles(data, default));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    public void ModelsAndLodZero(int extension)
    {
        using var dir = new TempDirectory();
        string path = Path.Combine(dir.Path, "model.vpk");
        byte[] mdl = new byte[176], vvd = new byte[64];
        "IDST"u8.CopyTo(mdl);
        Put(mdl, 4, 48);
        Put(mdl, 156, 128);
        "IDSV"u8.CopyTo(vvd);
        Put(vvd, 4, 4);
        Put(vvd, 12, 2);
        Put(vvd, 16, 600);
        Write(path, ("test.mdl", mdl), ("test.vvd", vvd), ("test.dx90.vtx", Mesh(extension, 2, 30)),
            ("test.dx80.vtx", Mesh(0, 1, 300)));
        var u = VpkResourceAnalyzer.Analyze(path);
        Assert.Equal(1, u.ModelCount);
        Assert.Equal(600, u.TotalLod0Vertices);
        Assert.Equal(600, u.MaxModelVertices);
        Assert.Equal(128, u.MaxBoneCount);
        Assert.Equal(76, u.TotalLod0Triangles);
        Assert.Equal(76, Assert.Single(u.TopModels).Triangles);
        Assert.Equal(76, u.MaxModelTriangles);
    }

    [Fact]
    public void InvalidHeadersAreLocalAndRankingsAreBounded()
    {
        using var dir = new TempDirectory();
        string path = Path.Combine(dir.Path, "bad.vpk");
        var broken = Mesh(0, 1, 3);
        Put(broken, 40, int.MaxValue);
        Write(path, ("broken.vtx", broken), ("short.mdl", [1]), ("short.vvd", [2]), ("short.vtf", [3]),
            ("bad.vtf", Texture(30)), ("good.vtf", Texture(15)), ("valid.sw.vtx", Mesh(0, 1, 9)));
        var u = VpkResourceAnalyzer.Analyze(path);
        Assert.False(u.Failed);
        Assert.Equal(64, u.TotalEstimatedVramBytes);
        Assert.Equal(10, u.TotalLod0Triangles);
        Assert.Equal(0, u.TotalLod0Vertices);
        Assert.Equal(0, u.MaxBoneCount);
        for (int i = 1; i <= 10; i++)
        {
            u.Add(new VpkModelUsage("m", 12, i, 0));
            u.Add(new VpkTextureUsage("t", 1, 1, "I8", 1, 100 + i, false));
        }
        Assert.Equal([10, 9, 8, 7, 6], u.TopModels.Select(m => m.Vertices));
        Assert.Equal([10, 9, 8, 7, 6, 5, 4, 3, 2, 1, 0, 0, 0], u.Models.Select(m => m.Vertices));
        Assert.Equal([110L, 109, 108, 107, 106], u.TopTextures.Select(t => t.Bytes));
        Assert.Equal([110L, 109, 108, 107, 106, 105, 104, 103, 102, 101, 64], u.Textures.Select(t => t.Bytes));
    }

    [Fact]
    public void CompositeScoreAndPrimaryFactor()
    {
        var failed = new VpkResourceUsage { Failed = true, TotalEstimatedVramBytes = 256L << 20 };
        Assert.Equal(0, failed.CompositeScore);
        Assert.Equal(VpkResourcePrimaryFactor.None, failed.Composite.PrimaryFactor);

        var vramHeavy = new VpkResourceUsage
        {
            TotalEstimatedVramBytes = 128L << 20,
            MaxTextureEdge = 4096,
            HighResUncompressed = true
        };
        Assert.Equal(VpkResourcePrimaryFactor.Vram, vramHeavy.Composite.PrimaryFactor);
        Assert.Equal(vramHeavy.Composite.VramPoints + vramHeavy.Composite.GeometryPoints
            + vramHeavy.Composite.DiskPoints + vramHeavy.Composite.BonePoints, vramHeavy.CompositeScore);
        Assert.Equal(56, vramHeavy.Composite.VramPoints);
        Assert.Equal(16, vramHeavy.Composite.TextureRiskBonus);

        var geoHeavy = new VpkResourceUsage
        {
            TotalLod0Triangles = 250_000,
            MaxModelTriangles = 100_000
        };
        Assert.Equal(VpkResourcePrimaryFactor.Geometry, geoHeavy.Composite.PrimaryFactor);
        Assert.Equal(54, geoHeavy.Composite.GeometryPoints);

        var diskHeavy = new VpkResourceUsage { DiskSizeBytes = 200L << 20 };
        Assert.Equal(VpkResourcePrimaryFactor.Disk, diskHeavy.Composite.PrimaryFactor);
        Assert.Equal(12, diskHeavy.Composite.DiskPoints);

        var boneHeavy = new VpkResourceUsage { MaxBoneCount = 128 };
        Assert.Equal(VpkResourcePrimaryFactor.Bones, boneHeavy.Composite.PrimaryFactor);
        Assert.Equal(8, boneHeavy.Composite.BonePoints);

        Assert.True(vramHeavy.Composite.ExactScore > geoHeavy.Composite.ExactScore);
        Assert.True(geoHeavy.Composite.ExactScore > diskHeavy.Composite.ExactScore);
        Assert.True(diskHeavy.Composite.ExactScore > boneHeavy.Composite.ExactScore);
    }

    [Fact]
    public async Task ThresholdsAndCancellation()
    {
        Assert.Equal(VpkResourceRiskLevel.Normal, new VpkResourceUsage
        {
            MaxModelTriangles = 49999, TotalLod0Triangles = 119999, TotalEstimatedVramBytes = (64L << 20) - 1,
            MaxBoneCount = 127, MaxTextureEdge = 4095
        }.Risk);
        foreach (var u in new VpkResourceUsage[] { new() { MaxModelTriangles = 50000 }, new() { TotalLod0Triangles = 120000 },
            new() { TotalEstimatedVramBytes = 64L << 20 }, new() { MaxBoneCount = 128 } })
            Assert.Equal(VpkResourceRiskLevel.Elevated, u.Risk);
        foreach (var u in new VpkResourceUsage[] { new() { MaxModelTriangles = 100000 }, new() { TotalLod0Triangles = 250000 },
            new() { TotalEstimatedVramBytes = 128L << 20 }, new() { MaxTextureEdge = 4096 } })
            Assert.Equal(VpkResourceRiskLevel.High, u.Risk);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => VpkResourceAnalyzer.ScanAsync([], token: new(true)));
    }

    [Fact]
    public void UsageWindowOnSta()
    {
        var assembly = typeof(VpkResourceAnalyzerTests).Assembly;
        var context = new IsolatedAvaloniaLoadContext("UsageWindow", assembly.Location);
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                context.LoadFromAssemblyPath(assembly.Location).GetType(typeof(VpkResourceAnalyzerTests).FullName!)!
                    .GetMethod(nameof(Render), BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null);
            }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex.InnerException ?? ex); }
        });
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(25)));
        context.Unload();
        failure?.Throw();
    }

    private static void Render()
    {
        AppBuilder.Configure<Application>().UsePlatformDetect().UseReactiveUI(_ => { }).SetupWithoutStarting();
        Application.Current!.Styles.Add(new Semi.Avalonia.SemiTheme());
        Application.Current.Styles.Add(new Ursa.Themes.Semi.UrsaSemiTheme());
        var load = typeof(UsageModel).Assembly.GetType("CompiledAvaloniaXaml.!XamlLoader")!.GetMethod("TryLoad", [typeof(string)])!;
        Application.Current.Resources.MergedDictionaries.Add((IResourceDictionary)load.Invoke(null,
            ["avares://FireAxe/Assets/CommonResources.axaml"])!);
        using var dir = new TempDirectory();
        var root = new AddonRoot
        {
            TaskScheduler = TaskScheduler.Default, DownloadService = new FakeDownloadService(),
            HttpClient = new HttpClient(new StubHttpMessageHandler()), DirectoryPath = dir.Path
        };
        using var block = root.BlockAutoCheck();
        var group = AddonNode.Create<AddonGroup>(root);
        group.Name = "Survivors";
        group.AddTag("group-tag");
        var a = AddonNode.Create<LocalVpkAddon>(root, group);
        a.Name = "Alpha";
        a.IsEnabled = false;
        Write(a.VpkFilePath!,
            ("a1.vtf", Texture(13, 4096)), ("a2.vtf", Texture(13, 1024)), ("a3.vtf", Texture(13, 512)),
            ("a4.vtf", Texture(13, 256)), ("a5.vtf", Texture(13, 128)), ("a6.vtf", Texture(13, 64)),
            ("a7.vtf", Texture(13, 32)),
            ("m1.dx90.vtx", Mesh(0, 1, 30)), ("m2.dx90.vtx", Mesh(0, 1, 27)), ("m3.dx90.vtx", Mesh(0, 1, 24)),
            ("m4.dx90.vtx", Mesh(0, 1, 21)), ("m5.dx90.vtx", Mesh(0, 1, 18)), ("m6.dx90.vtx", Mesh(0, 1, 15)),
            ("m7.dx90.vtx", Mesh(0, 1, 12)));
        var map = AddonNode.Create<LocalVpkAddon>(root);
        map.Name = "Beta";
        map.IsEnabled = true;
        Write(map.VpkFilePath!, ("map.bsp", [1]), ("map.vtx", Mesh(0, 1, 300)));
        for (int i = 0; i < 2; i++)
        {
            var reference = AddonNode.Create<RefAddonNode>(root);
            reference.SourceAddonId = a.Id;
            reference.IsEnabled = true;
            if (i == 0) reference.AddTag("ref-tag");
        }
        Assert.Equal(2, VpkResourceAnalyzer.Snapshot(root, VpkResourceScope.EnabledOnly).Single(x => x.Addon == a).Entries.Length);
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            var vm = new UsageModel(root);
            var window = new UsageWindow { DataContext = vm, RequestedThemeVariant = theme };
            window.Show();
            for (int i = 0; i < 100 && (vm.Busy || i < 3); i++)
            {
                using var delay = new CancellationTokenSource(15);
                Dispatcher.UIThread.MainLoop(delay.Token);
            }
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, vm.Rows.Length);
            Assert.Equal(0, vm.Sort);
            Assert.Same(a, vm.Rows[0].Target.Addon);
            var preview = window.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Classes.Contains("PreviewLocateButton") && b.DataContext == vm.Rows[0]);
            AddonNode? jumped = null;
            using var subscription = MessageBus.Current.Listen<JumpMessage>().Subscribe(m => jumped = m.Target);
            preview.Command!.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(a, jumped);
            Assert.Contains("DXT1", vm.Selected!.Details);
            // Expandable textures and models.
            Assert.True(vm.Selected.CanExpandTextures);
            Assert.True(vm.Selected.CanExpandModels);
            Assert.Equal(5, vm.Selected.VisibleTextures.Length);
            Assert.Equal(5, vm.Selected.VisibleModels.Length);
            vm.Selected.ToggleTexturesExpanded();
            vm.Selected.ToggleModelsExpanded();
            Assert.Equal(7, vm.Selected.VisibleTextures.Length);
            Assert.Equal(7, vm.Selected.VisibleModels.Length);
            vm.Selected.ToggleTexturesExpanded();
            vm.Selected.ToggleModelsExpanded();
            Assert.Equal(5, vm.Selected.VisibleTextures.Length);
            Assert.Equal(5, vm.Selected.VisibleModels.Length);
            // Switching selection resets expanded state.
            vm.Selected.ToggleTexturesExpanded();
            Assert.Equal(7, vm.Selected.VisibleTextures.Length);
            vm.Selected = vm.Rows[1];
            vm.Selected = vm.Rows[0];
            Assert.Equal(5, vm.Selected.VisibleTextures.Length);
            // Action button alignment check (Locate, Toggle, Copy).
            var actionWrap = window.GetVisualDescendants().OfType<WrapPanel>()
                .First(w => w.Children.OfType<Button>().Count() == 3);
            var actionButtons = actionWrap.Children.OfType<Button>().ToArray();
            Assert.All(actionButtons, b =>
            {
                Assert.Equal(4, b.Margin.Bottom);
                Assert.Equal(VerticalAlignment.Center, b.VerticalAlignment);
            });
            // ScrollViewer clearance and segmented bar bounds check.
            var detailScroll = window.GetVisualDescendants().OfType<ScrollViewer>()
                .First(s => s.Content is StackPanel sp && sp.Margin.Right >= 12);
            Assert.True(((StackPanel)detailScroll.Content!).Margin.Right >= 12);
            var segmentedPanel = window.GetVisualDescendants()
                .First(v => v.GetType().Name == "SegmentedBarPanel") as Panel;
            Assert.NotNull(segmentedPanel);
            Dispatcher.UIThread.RunJobs();
            Assert.True(segmentedPanel!.Bounds.Width > 0);
            foreach (var child in segmentedPanel.Children.Where(c => c.Bounds.Width > 0))
                Assert.True(child.Bounds.Right <= segmentedPanel.Bounds.Width + 0.01);
            // Multi-select tag filtering (group tag, ref tag, untagged, OR/AND, clear, preserve on scan).
            var groupTagItem = vm.TagFilterItems.Single(o => o.Tag == "group-tag");
            var refTagItem = vm.TagFilterItems.Single(o => o.Tag == "ref-tag");
            var untaggedItem = vm.TagFilterItems.Single(o => o.UntaggedOnly);
            groupTagItem.IsSelected = true;
            Assert.Same(a, Assert.Single(vm.Rows).Target.Addon);
            groupTagItem.IsSelected = false;
            refTagItem.IsSelected = true;
            Assert.Same(a, Assert.Single(vm.Rows).Target.Addon);
            refTagItem.IsSelected = false;
            untaggedItem.IsSelected = true;
            Assert.Same(map, Assert.Single(vm.Rows).Target.Addon);
            // OR mode (Match any): group-tag OR Untagged -> both mods.
            vm.TagMatchMode = 0;
            groupTagItem.IsSelected = true;
            Assert.Equal(2, vm.Rows.Length);
            Assert.Contains("2", vm.TagFilterButtonText);
            // AND mode (Match all): group-tag AND ref-tag -> Alpha; adding Untagged -> empty.
            untaggedItem.IsSelected = false;
            refTagItem.IsSelected = true;
            vm.TagMatchMode = 1;
            Assert.Same(a, Assert.Single(vm.Rows).Target.Addon);
            untaggedItem.IsSelected = true;
            Assert.Empty(vm.Rows);
            Assert.True(vm.ShowEmpty);
            // Multi-select state survives Scan().
            untaggedItem.IsSelected = false;
            var rescanTask = vm.Scan();
            for (int i = 0; i < 100 && (vm.Busy || i < 2); i++)
            {
                using var delay = new CancellationTokenSource(15);
                Dispatcher.UIThread.MainLoop(delay.Token);
            }
            Dispatcher.UIThread.RunJobs();
            rescanTask.GetAwaiter().GetResult();
            Assert.True(vm.TagFilterItems.Single(o => o.Tag == "group-tag").IsSelected);
            Assert.True(vm.TagFilterItems.Single(o => o.Tag == "ref-tag").IsSelected);
            Assert.Same(a, Assert.Single(vm.Rows).Target.Addon);
            vm.ClearTagSelection();
            Assert.False(vm.HasSelectedTags);
            Assert.Equal(2, vm.Rows.Length);
            vm.TagMatchMode = 0;
            vm.Selected = null;
            Assert.False(vm.ShowEmpty);
            vm.Selected = vm.Rows[0];
            vm.Toggle();
            Assert.False(vm.Selected.Active);
            Assert.True(vm.Stale);
            Assert.Single(VpkResourceAnalyzer.Snapshot(root, VpkResourceScope.EnabledOnly));
            vm.Toggle();
            Assert.True(vm.Selected.Active);
            Assert.False(a.IsEnabled);
            vm.Sort = 1; // VRAM
            Assert.Same(a, vm.Rows[0].Target.Addon);
            vm.Sort = 2; // Total triangles
            Assert.Same(map, vm.Rows[0].Target.Addon);
            vm.Filter = 2;
            Assert.Same(map, Assert.Single(vm.Rows).Target.Addon);
            vm.Filter = 3;
            Assert.Same(a, Assert.Single(vm.Rows).Target.Addon);
            vm.Search = "Beta";
            Assert.Empty(vm.Rows);
            Assert.True(vm.ShowEmpty);
            vm.Filter = 0;
            Assert.Single(vm.Rows);
            _ = vm.Scan();
            Assert.False(vm.ShowEmpty);
            window.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.False(vm.Busy);
            Assert.Empty(vm.Rows);
            Assert.Null(vm.Selected);
            Assert.Null(window.DataContext);
        }
        root.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
