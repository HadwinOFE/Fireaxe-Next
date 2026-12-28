using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace FireAxe.Core.Tests;

public class Batch4ReleaseReadinessTests
{
    [Theory]
    [InlineData("https://github.com/HadwinOFE/Fireaxe-Next", true, "https://github.com/HadwinOFE/Fireaxe-Next")]
    [InlineData("http://example.com/path?a=1", true, "http://example.com/path?a=1")]
    [InlineData("  https://steamcommunity.com/sharedfiles/filedetails/?id=123  ", true, "https://steamcommunity.com/sharedfiles/filedetails/?id=123")]
    [InlineData(null, false, null)]
    [InlineData("", false, null)]
    [InlineData("   ", false, null)]
    [InlineData("file:///C:/Windows/System32/calc.exe", false, null)]
    [InlineData(@"C:\Windows\System32\cmd.exe", false, null)]
    [InlineData(@"\\server\share\a.exe", false, null)]
    [InlineData("javascript:alert(1)", false, null)]
    [InlineData("ms-settings:developers", false, null)]
    [InlineData("http://", false, null)]
    [InlineData("/releases", false, null)]
    public void WebUriUtils_AllowsOnlyAbsoluteHttpAndHttpsUrls(string? input, bool expectedValid, string? expectedNormalized)
    {
        bool actual = WebUriUtils.TryNormalizeHttpUrl(input, out string? normalized);
        Assert.Equal(expectedValid, actual);
        Assert.Equal(expectedNormalized, normalized);
    }

    [Fact]
    public void CultureLocalizationUtils_ResolvesSupportedAndFallbackCultures()
    {
        Assert.Equal("zh-CN", CultureLocalizationUtils.ResolveSupportedCulture(new CultureInfo("zh-CN")).Name);
        Assert.Equal("zh-Hans", CultureLocalizationUtils.ResolveSupportedCulture(new CultureInfo("zh-Hans")).Name);
        Assert.Equal("zh-Hans", CultureLocalizationUtils.ResolveSupportedCulture(new CultureInfo("zh-TW")).Name);
        Assert.Equal("zh-Hans", CultureLocalizationUtils.ResolveSupportedCulture(new CultureInfo("zh-HK")).Name);
        Assert.Equal("en-US", CultureLocalizationUtils.ResolveSupportedCulture(new CultureInfo("en-US")).Name);
        Assert.Equal("en-GB", CultureLocalizationUtils.ResolveSupportedCulture(new CultureInfo("en-GB")).Name);
        Assert.Equal("en", CultureLocalizationUtils.ResolveSupportedCulture(new CultureInfo("ja-JP")).Name);
        Assert.Equal("en", CultureLocalizationUtils.ResolveSupportedCulture(new CultureInfo("ru-RU")).Name);
        Assert.Equal("en", CultureLocalizationUtils.ResolveSupportedCulture(new CultureInfo("fr-FR")).Name);
        Assert.Equal("en", CultureLocalizationUtils.ResolveSupportedCulture(new CultureInfo("de-DE")).Name);
        Assert.Equal("en", CultureLocalizationUtils.ResolveSupportedCulture(CultureInfo.InvariantCulture).Name);
        Assert.Equal("en", CultureLocalizationUtils.ResolveSupportedCulture(null, new CultureInfo("ja-JP")).Name);

        Assert.Equal("zh-CN", CultureLocalizationUtils.MapToComponentLocale(new CultureInfo("zh-Hans")).Name);
        Assert.Equal("zh-CN", CultureLocalizationUtils.MapToComponentLocale(new CultureInfo("zh-CN")).Name);
        Assert.Equal("en-US", CultureLocalizationUtils.MapToComponentLocale(new CultureInfo("en")).Name);
        Assert.Equal("en-US", CultureLocalizationUtils.MapToComponentLocale(new CultureInfo("en-GB")).Name);
    }

    [Fact]
    public void DirectoryBuildProps_HasSinglePropertyGroupAndValidVersion()
    {
        string repoRoot = FindRepoRoot();
        string propsPath = Path.Join(repoRoot, "Directory.Build.props");
        Assert.True(File.Exists(propsPath));

        var doc = XDocument.Load(propsPath);
        var propertyGroups = doc.Root!.Elements("PropertyGroup").ToList();
        Assert.Single(propertyGroups);

        string? versionText = propertyGroups[0].Element("Version")?.Value.Trim();
        Assert.False(string.IsNullOrWhiteSpace(versionText));
        Assert.Equal("0.8.10", versionText);
        Assert.True(AppVersion.TryParse(versionText, out var parsed));
        Assert.Equal(new AppVersion(0, 8, 10), parsed);
    }

    [Fact]
    public void LightThemeSemanticColors_MeetWcagAaContrast()
    {
        string repoRoot = FindRepoRoot();
        string axamlPath = Path.Join(repoRoot, "FireAxe.GUI", "Assets", "CommonResources.axaml");
        Assert.True(File.Exists(axamlPath));

        var doc = XDocument.Load(axamlPath);
        XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
        var dicts = doc.Descendants()
            .Where(e => e.Name.LocalName == "ResourceDictionary" && e.Attribute(xNs + "Key") is not null)
            .ToDictionary(
                e => e.Attribute(xNs + "Key")!.Value,
                e => e.Elements()
                    .Where(c => c.Name.LocalName == "SolidColorBrush" && c.Attribute(xNs + "Key") is not null)
                    .ToDictionary(c => c.Attribute(xNs + "Key")!.Value, c => c.Value.Trim()));

        foreach (string theme in new[] { "Default", "Light" })
        {
            var colors = dicts[theme];
            string[] surfaces = [colors["color_surface"], colors["color_surface_2"]];
            AssertContrastAtLeast(colors["color_success"], [.. surfaces, colors["color_success_subtle"]], 4.5);
            AssertContrastAtLeast(colors["color_warning"], [.. surfaces, colors["color_warning_subtle"]], 4.5);
            AssertContrastAtLeast(colors["color_danger"], [.. surfaces, colors["color_danger_subtle"]], 4.5);
        }
    }

    [Fact]
    public void LocalizationResxFiles_HaveIdenticalKeySets()
    {
        string repoRoot = FindRepoRoot();
        string enPath = Path.Join(repoRoot, "FireAxe.GUI", "Resources", "Texts.resx");
        string zhPath = Path.Join(repoRoot, "FireAxe.GUI", "Resources", "Texts.zh-Hans.resx");

        var enKeys = ReadResxKeys(enPath);
        var zhKeys = ReadResxKeys(zhPath);

        var missingInZh = enKeys.Except(zhKeys).ToList();
        var missingInEn = zhKeys.Except(enKeys).ToList();
        Assert.Empty(missingInZh);
        Assert.Empty(missingInEn);
    }

    private static HashSet<string> ReadResxKeys(string path)
    {
        var doc = XDocument.Load(path);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var data in doc.Root!.Elements("data"))
        {
            string? name = data.Attribute("name")?.Value;
            Assert.False(string.IsNullOrWhiteSpace(name));
            Assert.True(keys.Add(name!), $"Duplicate resx key '{name}' in {path}");
        }
        return keys;
    }

    private static void AssertContrastAtLeast(string fgHex, string[] bgHexes, double minRatio)
    {
        foreach (string bgHex in bgHexes)
        {
            double ratio = ContrastRatio(fgHex, bgHex);
            Assert.True(ratio >= minRatio, $"Contrast between {fgHex} and {bgHex} was {ratio:F2}:1 (< {minRatio:F1}:1).");
        }
    }

    private static double ContrastRatio(string hex1, string hex2)
    {
        double l1 = RelativeLuminance(hex1);
        double l2 = RelativeLuminance(hex2);
        double lighter = Math.Max(l1, l2);
        double darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double RelativeLuminance(string hex)
    {
        string raw = hex.TrimStart('#');
        int offset = raw.Length == 8 ? 2 : 0;
        double r = Linearize(Convert.ToInt32(raw.Substring(offset, 2), 16) / 255.0);
        double g = Linearize(Convert.ToInt32(raw.Substring(offset + 2, 2), 16) / 255.0);
        double b = Linearize(Convert.ToInt32(raw.Substring(offset + 4, 2), 16) / 255.0);
        return 0.2126 * r + 0.7152 * g + 0.0722 * b;
    }

    private static double Linearize(double channel)
        => channel <= 0.03928 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);

    [Fact]
    public void BrandingAndReleaseWorkflows_UseFireAxeNextConsistently()
    {
        string repoRoot = FindRepoRoot();

        var csproj = XDocument.Load(Path.Join(repoRoot, "FireAxe.GUI", "FireAxe.GUI.csproj"));
        var pg = csproj.Root!.Elements("PropertyGroup").First();
        Assert.Equal("FireAxe", pg.Element("AssemblyName")?.Value.Trim());
        Assert.Equal("FireAxe Next", pg.Element("Product")?.Value.Trim());
        Assert.Equal("FireAxe Next", pg.Element("AssemblyTitle")?.Value.Trim());

        string mainWindowAxaml = File.ReadAllText(Path.Join(repoRoot, "FireAxe.GUI", "Views", "MainWindow.axaml"));
        Assert.Contains("StringFormat=FireAxe Next{0}", mainWindowAxaml);
        Assert.Contains("Text=\"FireAxe Next\"", mainWindowAxaml);

        string enAboutApp = ReadResxValue(Path.Join(repoRoot, "FireAxe.GUI", "Resources", "Texts.resx"), "AboutApp");
        string zhAboutApp = ReadResxValue(Path.Join(repoRoot, "FireAxe.GUI", "Resources", "Texts.zh-Hans.resx"), "AboutApp");
        Assert.Equal("About FireAxe Next", enAboutApp);
        Assert.Equal("关于 FireAxe Next", zhAboutApp);

        foreach (string workflow in new[] { "release.yml", "pre-release.yml" })
        {
            string yml = File.ReadAllText(Path.Join(repoRoot, ".github", "workflows", workflow));
            Assert.Contains("FireAxe Next ${{ steps.ver.outputs.tag }}", yml);
            Assert.Contains("FireAxe-Next-${{ steps.ver.outputs.version }}-win-x64.zip", yml);
            Assert.Contains("Rename-Item -Path \"publish/win-x64/FireAxe.exe\" -NewName \"FireAxeNext.exe\"", yml);
        }

        string ciYml = File.ReadAllText(Path.Join(repoRoot, ".github", "workflows", "ci.yml"));
        Assert.Contains("Rename-Item -Path \"publish/win-x64/FireAxe.exe\" -NewName \"FireAxeNext.exe\"", ciYml);
    }

    private static string ReadResxValue(string path, string key)
    {
        var doc = XDocument.Load(path);
        var element = doc.Root!.Elements("data").FirstOrDefault(e => e.Attribute("name")?.Value == key);
        Assert.NotNull(element);
        return element!.Element("value")!.Value;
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
