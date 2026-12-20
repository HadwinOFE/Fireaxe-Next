using Newtonsoft.Json.Linq;
using Serilog;
using System;
using System.Net.Http;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe;

public static class AppGlobal
{
    public const string GitHubApiUrl = "https://api.github.com/repos/HadwinOFE/Fireaxe-Next";

    public const string GithubReleasesUrl = "https://github.com/HadwinOFE/Fireaxe-Next/releases";

    public const string GithubRepoLink = "https://github.com/HadwinOFE/Fireaxe-Next";

    public const string UpstreamGithubRepoLink = "https://github.com/ktxiaok/FireAxe";

    public const string License = "Apache-2.0 license";

    public static Version Version => typeof(AppGlobal).Assembly.GetName().Version!;

    public static string VersionString => Version.ToString(3);

    public const string ExportedAssetsDirectoryName = "ExportedAssets";

    public static string ExportedAssetsDirectoryPath => System.IO.Path.Join(AppContext.BaseDirectory, ExportedAssetsDirectoryName);

    public static Stream OpenExportedAsset(string relativePath)
    {
        var assembly = typeof(AppGlobal).Assembly;
        var suffix = "." + relativePath.Replace('/', '.').Replace('\\', '.');
        var name = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.Ordinal));
        if (name is null)
        {
            throw new FileNotFoundException($"Embedded asset not found: {relativePath}");
        }
        return assembly.GetManifestResourceStream(name)!;
    }

    public static AppVersion CurrentAppVersion
    {
        get
        {
            var info = typeof(AppGlobal).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (AppVersion.TryParse(info, out var parsed))
            {
                return parsed;
            }
            var v = Version;
            return new AppVersion(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    public static bool PreferChinese => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh";

    public static Task<AppUpdateCheckResult> CheckUpdateAsync(HttpClient httpClient, bool includePrerelease,
        GitHubMirrorMode mirrorMode, string? customMirrorPrefix, CancellationToken cancellationToken)
        => AppUpdateChecker.CheckAsync(httpClient, GitHubApiUrl, CurrentAppVersion, includePrerelease,
            mirrorMode, customMirrorPrefix, cancellationToken);
}
