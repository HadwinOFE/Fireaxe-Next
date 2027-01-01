using System.Xml.Linq;
using AwAUI.Headless;
using AwAUI.Imaging;
using FireAxe.AwAUIApp.Services;
using FireAxe.AwAUIApp.Views;
using FireAxe.ViewModels;
using Newtonsoft.Json.Linq;
using Xunit;

namespace FireAxe.AwAUIApp.Tests;

public sealed class PhaseFourTests
{
    private static JObject[] Run(int count, params string[] flags)
    {
        using var fixture = new TestProfile();
        using var output = new StringWriter();
        var platform = new HeadlessPlatform();
        bool english = AppLocalization.IsEnglish;
        try
        {
            int exit = Program.Run(["--renderer", "software", "--data-dir", fixture.Paths.RootDirectory,
                "--synthetic-count", count.ToString(), .. flags], output, b => b.UsePlatform(platform));
            Assert.True(exit == 0, output.ToString() + string.Join("\n", Directory.GetFiles(fixture.Paths.LogsDirectory).Select(File.ReadAllText)));
            Assert.Empty(Directory.GetFiles(fixture.Paths.LogsDirectory, "Crash-*.txt"));
            var rows = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(JObject.Parse).ToArray();
            Assert.True(rows[^1].Value<bool>("completed"));
            Assert.Equal(0, (int)rows[^1]["errors"]!);
            return rows;
        }
        finally { AppLocalization.SetEnglish(english); }
    }

    [Theory]
    [InlineData("--bench-startup --bench-memory")]
    [InlineData("--bench-soak-seconds 0")]
    [InlineData("--bench-soak-seconds")]
    [InlineData("--auto-exit-ms 1")]
    [InlineData("--bench-scroll --auto-exit-ms 1")]
    [InlineData("--bench-startup --auto-exit-ms -1")]
    public void RejectsInvalidModes(string command)
    {
        var args = command.Split(' ');
        var bench = new BenchmarkRun(TextWriter.Null);
        Assert.Throws<ArgumentException>(() =>
        {
            for (int i = 0; i < args.Length; i++) bench.Parse(args, ref i);
            bench.Validate(200, false);
        });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(200)]
    public void StartupReportsActualFirstFrameAndEmptyLibrary(int count)
    {
        var rows = Run(count, "--bench-startup", "--auto-exit-ms", "20");
        Assert.False(string.IsNullOrWhiteSpace(rows.Single(x => x.ContainsKey("renderer")).Value<string>("renderer")));
        double previous = 0;
        foreach (var key in new[] { "process_start_ms", "app_init_ms", "data_loaded_ms", "window_shown_ms", "first_frame_ms" })
        {
            double time = (double)rows.Single(x => x.ContainsKey(key))[key]!;
            Assert.True(time >= previous, key);
            previous = time;
        }
        Assert.InRange((int)rows.Single(x => x.ContainsKey("realized_rows"))["realized_rows"]!, count == 0 ? 0 : 1, Math.Min(count, 48));
    }

    private static void CheckMemory(JObject row)
    {
        foreach (var name in new[] { "PrivateMemorySize64", "WorkingSet64", "ManagedGcHeapBytes", "HandleCount" })
            Assert.True((long)row[name]! > 0, name);
        Assert.Equal(0, (int)row["errors"]!);
        Assert.InRange((int)row["realized_rows"]!, 1, 48);
    }

    [Fact]
    public void RenderedSweepsBoundRealizedRowsAndRecordMemory()
    {
        var rows = Run(1000, "--bench-scroll", "--bench-memory");
        var samples = rows.Where(o => o.ContainsKey("sample")).ToArray();
        Assert.Equal(["idle", "post-scroll", "post-GC"], samples.Select(x => x.Value<string>("sample")));
        Assert.All(samples, CheckMemory);
        var sweeps = rows.Where(o => o.ContainsKey("view")).ToArray();
        Assert.Equal(["MediumTile", "Grid"], sweeps.Select(x => x.Value<string>("view")));
        foreach (var row in sweeps)
        {
            Assert.True((int)row["frames"]! >= 240);
            Assert.True((double)row["p50_ms"]! > 0);
            Assert.True((double)row["p95_ms"]! >= (double)row["p50_ms"]!);
            Assert.True((double)row["p99_ms"]! >= (double)row["p95_ms"]!);
            Assert.InRange((double)row["dropped_ratio"]!, 0, 1);
            Assert.InRange((int)row["realized_rows"]!, 1, 48);
        }
    }

    [Fact]
    public void ShortSoakCompletesRealSearchAndFiveWindowCycle()
    {
        var rows = Run(200, "--bench-soak-seconds", "2");
        var samples = rows.Where(o => o.Value<string>("sample") == "soak").ToArray();
        Assert.True(samples.Length >= 3);
        Assert.All(samples, CheckMemory);
        Assert.Equal(0, (int)samples[0]["cycles"]!);
        Assert.True((int)samples[^1]["cycles"]! > 0);
        Assert.True((double)samples[^1]["seconds"]! >= 2);
    }

    // Two lossless 2x2 WebP frames (red then blue, 80 ms), and the blue still.
    private const string Motion = "UklGRoQAAABXRUJQVlA4WAoAAAACAAAAAQAAAQAAQU5JTQYAAAAAAAAAAABBTk1GKAAAAAAAAAAAAAEAAAEAAFAAAAJWUDhMDwAAAC8BQAAABxD9j/4HIqL/AQBBTk1GKAAAAAAAAAAAAAEAAAEAAFAAAAJWUDhMDwAAAC8BQAAABxDR//4HIqL/AQA=";
    private const string Still = "UklGRhwAAABXRUJQVlA4TA8AAAAvAUAAAAcQ0f/+ByKi/wEA";

    [Fact]
    public async Task GifAndWebPCoversValidateAndDecodeEvenWithoutWic()
    {
        using var fixture = new TestProfile();
        using var session = LibrarySession.OpenSandbox(fixture.Paths, 1);
        using var cache = new ThumbnailCacheService();
        using var router = new PhaseThreeRouter();
        var node = session.Library.Nodes[0];
        var image = new AddonNodeCustomizeImageWindow(new(session, new AppState(), cache, _ => { }, router), node);
        using var view = new HeadlessView(image);
        (string File, byte[] Data, int Frames)[] inputs =
        [
            ("test.gif", CoverTests.Gif(), 4), ("animated.webp", Convert.FromBase64String(Motion), 2),
            ("static.webp", Convert.FromBase64String(Still), 1)
        ];
        foreach (var (file, data, frames) in inputs)
        {
            string path = Path.Join(session.Library.DirectoryPath, file);
            File.WriteAllBytes(path, data);
            image.SetImage(path);
            Assert.Equal(file, node.CustomImagePath);
            Assert.NotNull(ThumbnailCacheService.DecodeWithoutWic(path, 1));
            Assert.NotNull(await cache.LoadScaledPngAsync(path, 160, CancellationToken.None));
            var managed = ImageDecoder.DecodeAnimation(data);
            Assert.Equal(frames, managed.FrameCount);
            using var decoder = AnimatedImageDecoder.TryOpen(path);
            if (frames == 1) { Assert.Null(decoder); continue; }
            Assert.NotNull(decoder);
            for (int i = 0; i < frames; i++)
            {
                Assert.True(decoder.TryAdvance(out int delay));
                Assert.Equal(AnimatedImageDecoder.NormalizeDelay((int)managed.Frames[i].Duration.TotalMilliseconds), delay);
                byte[] rgba = managed.RenderFrameRgba(i);
                Assert.Equal(rgba, decoder.Frame.Pixels.SelectMany(p => new[] { p.Red, p.Green, p.Blue, p.Alpha }).ToArray());
            }
        }
        string broken = Path.Join(session.Library.DirectoryPath, "broken.webp");
        File.WriteAllBytes(broken, [0]);
        Assert.Throws<InvalidDataException>(() => image.SetImage(broken));
        Assert.Equal("static.webp", node.CustomImagePath);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Sparse4kAnimationWithinProductionBudgetStillPlays(bool gif)
    {
        using var fixture = new TestProfile();
        byte[] data = gif ? CoverTests.Gif(3840, 2160) : Convert.FromBase64String(Motion);
        // VP8X canvas stores width-1 and height-1 as 24-bit little endian.
        if (!gif) new byte[] { 255, 14, 0, 111, 8, 0 }.CopyTo(data, 24);
        string file = Path.Join(fixture.Paths.CacheDirectory, gif ? "sparse.gif" : "sparse.webp");
        File.WriteAllBytes(file, data);
        using var decoder = AnimatedImageDecoder.TryOpen(file);
        Assert.NotNull(decoder);
        Assert.True(decoder.TryAdvance(out _));
        Assert.True(decoder.TryAdvance(out _));
        Assert.Equal(500, decoder.Frame.Width);
    }

    [Fact]
    public void SelfContainedBundlePreservesReleasePropertiesAndDropsSymbols()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Join(root.FullName, "FireAxe.sln")))
            root = root.Parent ?? throw new DirectoryNotFoundException("FireAxe.sln");
        var project = XDocument.Load(Path.Join(root.FullName, "FireAxe.GUI", "FireAxe.GUI.csproj"));
        var group = project.Descendants("PropertyGroup").Single(g => g.Element("PublishTrimmed") != null);
        Assert.Contains("$(SelfContained)", (string?)group.Attribute("Condition"));
        Assert.Contains("$(PublishSingleFile)", (string?)group.Attribute("Condition"));
        Assert.Equal("true", group.Element("PublishTrimmed")?.Value);
        Assert.Equal("partial", group.Element("TrimMode")?.Value);
        Assert.Equal("true", group.Element("_DefaultValueAttributeSupport")?.Value);
        Assert.Equal("en;zh-Hans", group.Element("SatelliteResourceLanguages")?.Value);
        Assert.Equal("false", project.Descendants("PublishReadyToRunComposite").Single().Value);
        Assert.Equal("true", project.Descendants("IncludeNativeLibrariesForSelfExtract").Single().Value);
        Assert.Equal("true", project.Descendants("BuiltInComInteropSupport").Single().Value);
        var drop = project.Descendants("Target").Single(t => (string?)t.Attribute("BeforeTargets") == "_ComputeFilesToBundle");
        Assert.Contains("$(PublishSingleFile)", (string?)drop.Attribute("Condition"));
        var remove = drop.Descendants("ResolvedFileToPublish").Single();
        Assert.Equal("@(_PdbFilesToRemove)", (string?)remove.Attribute("Remove"));
        var pdbs = drop.Descendants("_PdbFilesToRemove").Single();
        Assert.Equal("@(ResolvedFileToPublish)", (string?)pdbs.Attribute("Include"));
        Assert.Contains(".pdb", (string?)pdbs.Attribute("Condition"));
    }
}
