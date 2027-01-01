extern alias Gui;

using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;
using Texts = Gui::FireAxe.Resources.Texts;
using GuiViews = Gui::FireAxe.Views;

namespace FireAxe.Core.Tests;

public sealed class AuditGuiUxTests
{
    [Fact]
    public void AutoPushCoalescesSuccessCardsAndPreservesWarnings()
    {
        var queue = new GuiViews.ResultNoticeQueue();
        queue.SetOperation(GuiViews.NoticeOperation.AutoPushWarning, "failed", "reason");
        queue.SetOperation(GuiViews.NoticeOperation.AutoPush, "+1 -0");
        queue.Advance(0, 2, true, false);
        var first = queue[1];
        queue.Advance(500, 2, true, false);
        Assert.True(first.Remaining < first.Duration);
        queue.SetOperation(GuiViews.NoticeOperation.AutoPush, "+0 -2");
        Assert.Equal(2, queue.Count);
        Assert.Equal(GuiViews.NoticeKind.Warning, queue[0].Kind);
        Assert.Equal("reason", queue[0].Details);
        Assert.Same(first, queue[1]);
        Assert.Equal("+0 -2", first.Text);
        Assert.Equal(first.Duration, first.Remaining);
    }

    private static string GuiFile(string directory, string name)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Join(root.FullName, "FireAxe.sln")))
            root = root.Parent ?? throw new DirectoryNotFoundException("FireAxe.sln");
        return Path.Join(root.FullName, "FireAxe.GUI", directory, name);
    }

    [Fact]
    public void GuiRuntimeConfigConservesMemory()
    {
        using var config = System.Text.Json.JsonDocument.Parse(File.ReadAllText(GuiFile("", "runtimeconfig.template.json")));
        Assert.Equal(5, config.RootElement.GetProperty("configProperties").GetProperty("System.GC.ConserveMemory").GetInt32());
    }

    [Theory]
    [InlineData("en", "Dismiss", "Manage Left 4 Dead 2 mods hierarchically by group.")]
    [InlineData("zh-Hans", "不再提示", "以组为单位，层级管理《求生之路 2》模组。")]
    public void AnnouncementAndAboutCopy(string language, string dismiss, string description)
    {
        var culture = CultureInfo.GetCultureInfo(language);
        Assert.Equal(dismiss, Texts.ResourceManager.GetString(nameof(Texts.DismissAnnouncement), culture));
        Assert.Equal(description, Texts.ResourceManager.GetString(nameof(Texts.AppDescription), culture));
    }

    [Fact]
    public void ResourceNamesAndDesignerLookupsAreUniqueAndInSync()
    {
        static string[] Keys(string file) => XDocument.Load(GuiFile("Resources", file)).Root!
            .Elements("data").Select(e => e.Attribute("name")!.Value).Order(StringComparer.Ordinal).ToArray();
        var english = Keys("Texts.resx");
        Assert.Equal(1125, english.Length);
        Assert.Contains("RendererMode", english);
        Assert.Contains("RendererModeHelpTitle", english);
        Assert.Contains("RendererModeHelp", english);
        Assert.Contains("Enum_AppRendererMode_Software", english);
        Assert.Contains("Enum_AppRendererMode_Hardware", english);
        Assert.Contains("RendererRestartRequired", english);
        Assert.Contains("AddonDownloadFailedProblemExplain_ArchiveNotVpk", english);
        Assert.Contains("RemoveFromLibrary", english);
        Assert.Contains("SaveAsArchiveFormat", english);
        Assert.Contains("SaveRawWorkshopFileAs", english);
        Assert.Contains("SaveRawWorkshopFileSucceeded", english);
        Assert.Contains("SaveRawWorkshopFileSucceededAndRemoved", english);
        Assert.Contains("WorkshopNonVpkArchiveProblemTitle", english);
        Assert.Contains("WorkshopNonVpkArchiveSecurityWarningTitle", english);
        Assert.Contains("WorkshopNonVpkArchiveSecurityWarningBody", english);
        Assert.Contains("AutoPushDelayRecommended", english);
        Assert.Contains("PushNoChanges", english);
        Assert.Contains("AutoPushRecoveryStatus", english);
        Assert.Contains("AutoPushNoPreview", english);
        Assert.Contains("AutoPushPauseAction", english);
        Assert.Contains("AutoPushResumeAction", english);
        Assert.Contains("AutoPushRecovery", english);
        Assert.Contains("ZipNameEncoding", english);
        Assert.Contains("ZipNameHint", english);
        Assert.Contains("ZipReuseEncoding", english);
        Assert.DoesNotContain("DiscoveryNextCountdown", english);
        Assert.Contains("DiscoveryViewTree", english);
        Assert.Contains("DiscoveryBackToSelection", english);
        Assert.Distinct(english);
        Assert.Equal(english, Keys("Texts.zh-Hans.resx"));
        string source = File.ReadAllText(GuiFile("Resources", "Texts.Designer.cs"));
        foreach (string pattern in new[] { @"public static string (\w+)\b", """ResourceManager\.GetString\("(\w+)",""" })
            Assert.Equal(english, Regex.Matches(source, pattern).Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal));
        foreach (string removed in new[] { "InvalidUri", "RestartNow", "SaveAddonRootFileSuccess", "WebProxyChangedRestartMessage" })
            Assert.DoesNotContain(removed, english);
    }

    [Theory]
    [InlineData("en", "Security Warning", "malicious executables", "verify the author and source")]
    [InlineData("zh-Hans", "安全风险提示", "恶意可执行文件", "确认作者与来源可信")]
    public void WorkshopArchiveSecurityWarningPrecedesArchiveActions(string language, string title, string risk, string advice)
    {
        var view = File.ReadAllText(GuiFile("Views", "MainAppShell.Workshop.cs"));
        int warning = view.IndexOf("nonVpkArchiveSecurityWarningCard", StringComparison.Ordinal);
        Assert.Contains("if (canSave)", view);
        Assert.True(warning >= 0 && warning < view.IndexOf("GroupActions(Save()", StringComparison.Ordinal));

        var culture = CultureInfo.GetCultureInfo(language);
        Assert.Equal(title, Texts.ResourceManager.GetString(nameof(Texts.WorkshopNonVpkArchiveSecurityWarningTitle), culture));
        var body = Texts.ResourceManager.GetString(nameof(Texts.WorkshopNonVpkArchiveSecurityWarningBody), culture);
        Assert.Contains(risk, body);
        Assert.Contains(advice, body);
    }

    [Theory]
    [InlineData("release.yml")]
    [InlineData("pre-release.yml")]
    public void BothReleaseChannelsPublishRelinkingMaterials(string workflow)
    {
        string yaml = File.ReadAllText(GuiFile("../.github/workflows", workflow));
        Assert.Contains("./scripts/package-lgpl-materials.ps1 -Version", yaml);
        var files = yaml[yaml.LastIndexOf("files: |", StringComparison.Ordinal)..].Split('\n').Select(line => line.Trim());
        const string package = "FireAxe-Next-${{ steps.ver.outputs.version }}-lgpl-relink-materials.zip";
        Assert.Contains(package, files);
        Assert.Contains(package + ".sha256", files);
    }

    [Fact]
    public void AnonymousProbeAcceptsOnlyReadOnlyOptions()
    {
        Assert.True(Gui::FireAxe.RouteDiagnosticsCli.ParseAnonymous([], out var id, out var mode));
        Assert.Equal(2419345608UL, id);
        Assert.Equal(ProxyMode.System, mode);
        Assert.True(Gui::FireAxe.RouteDiagnosticsCli.ParseAnonymous(["--id", "23", "--proxy-mode", "direct"], out id, out mode));
        Assert.Equal(23UL, id);
        Assert.Equal(ProxyMode.Direct, mode);
        foreach (string[] args in new string[][] { ["--id"], ["--id", "0"], ["--proxy-mode", "custom"],
            ["--id", "23", "--id", "24"], ["--out", "file"] })
            Assert.False(Gui::FireAxe.RouteDiagnosticsCli.ParseAnonymous(args, out _, out _));
    }

    [Fact]
    public void SteamApiKeyAndMetadataPriorityHelpCopyMatchConfirmedText()
    {
        var previous = Texts.Culture;
        try
        {
            Texts.Culture = System.Globalization.CultureInfo.GetCultureInfo("zh-Hans");
            Assert.Equal(
                "可选。用于通过 Steam 官方 Web API 获取更完整的工坊详情和依赖信息，也有助于查询未列出的模组。密钥使用 Windows DPAPI 加密后保存在本地，仅发送至 Steam 官方 API。",
                Texts.SteamApiKeyHelp);
            Assert.Equal(
                "按所选顺序查询，跳过禁用的数据源；信息完整后停止，否则继续补全。官方优先模式下，若匿名 Steam 已确认依赖关系，则优先复用该会话查询子依赖。第三方优先模式严格遵循所选顺序。",
                Texts.MetadataPriorityHelp);

            Texts.Culture = System.Globalization.CultureInfo.InvariantCulture;
            Assert.Equal(
                "Optional. Retrieves more complete Workshop details and dependency information through the official Steam Web API, and can help query unlisted items. Your key is encrypted locally using Windows DPAPI and sent only to the official Steam API.",
                Texts.SteamApiKeyHelp);
            Assert.Equal(
                "Enabled sources are queried in the selected order until the required information is complete. Steam-first modes prioritize the existing anonymous session for child dependencies discovered through it. Third-party-first mode strictly follows the selected order.",
                Texts.MetadataPriorityHelp);
        }
        finally
        {
            Texts.Culture = previous;
        }
    }

    [Fact]
    public void IssueTemplatesHaveValidStructureLabelsAndUniqueIds()
    {
        var dir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(GuiFile("Views", "MainAppShell.cs"))!, "..", "..", ".github", "ISSUE_TEMPLATE"));
        var formLabels = new Dictionary<string, string>
        {
            ["bug_report.yml"] = "labels: [\"bug\"]",
            ["workshop_issue.yml"] = "labels: [\"bug\"]",
            ["feature_request.yml"] = "labels: [\"enhancement\"]"
        };
        foreach (var (file, expectedLabel) in formLabels)
        {
            string text = File.ReadAllText(Path.Combine(dir, file));
            Assert.Contains(expectedLabel, text);
            Assert.DoesNotContain("area: workshop", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(" / ", text);
            var ids = Regex.Matches(text, @"(?m)^\s+id:\s*([a-z0-9_]+)\s*$")
                .Select(m => m.Groups[1].Value).ToArray();
            Assert.NotEmpty(ids);
            Assert.Distinct(ids);
            Assert.All(Regex.Matches(text, @"(?m)^\s+label:\s*(.+)$"), m => Assert.Contains(" / ", m.Groups[1].Value));
        }

        string bugText = File.ReadAllText(Path.Combine(dir, "bug_report.yml"));
        var fsBlock = Regex.Match(bugText, @"(?s)id:\s*filesystem\b.*?(?=\r?\n  - type:|\z)").Value;
        Assert.NotEmpty(fsBlock);
        Assert.DoesNotContain("required: true", fsBlock);

        string configText = File.ReadAllText(Path.Combine(dir, "config.yml"));
        Assert.Contains("blank_issues_enabled: true", configText);
        Assert.DoesNotContain("contact_links", configText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("security/advisories/new", configText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("area: workshop", configText, StringComparison.OrdinalIgnoreCase);
    }
}
