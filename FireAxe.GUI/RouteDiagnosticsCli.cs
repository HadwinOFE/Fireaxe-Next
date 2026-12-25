using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe;

internal static class RouteDiagnosticsCli
{
    internal static bool ParseAnonymous(string[] args, out ulong id, out ProxyMode mode)
    {
        id = 2419345608;
        mode = ProxyMode.System;
        var seen = new HashSet<string>();
        for (int i = 0; i < args.Length; i += 2)
        {
            if (i + 1 == args.Length || !seen.Add(args[i])) return false;
            string value = args[i + 1];
            switch (args[i])
            {
                case "--id" when ulong.TryParse(value, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out id) && id != 0:
                    break;
                case "--proxy-mode" when value is "system" or "direct":
                    mode = value == "direct" ? ProxyMode.Direct : ProxyMode.System;
                    break;
                default: return false;
            }
        }
        return true;
    }

    internal static async Task<int> TestAnonymousAsync(string[] args)
    {
        if (!ParseAnonymous(args, out ulong id, out var mode))
        {
            Console.Error.WriteLine("Usage: --test-steam-anonymous [--id <workshopId>] [--proxy-mode system|direct]");
            return 2;
        }
        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            Console.WriteLine($"SteamKit2 {SteamKitAnonymousMetadataSource.AssemblyVersion}");
            using var routes = new ProxyGenerationProvider(new ProxyRoute(mode, null), AppSettingsExtensions.UserAgent);
            using var lease = routes.Acquire();
            using var source = new SteamKitAnonymousMetadataSource();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var result = (await source.GetPublishedFileDetailsAsync([id], lease, false, timeout.Token))[id];
            // SteamKitAnonymousMetadataSource validates the Steam CDN allowlist before returning a file.
            if (!result.IsSucceeded || result.Content.IsCollection || !Uri.TryCreate(result.Content.FileUrl, UriKind.Absolute, out var file))
            {
                Console.Error.WriteLine($"Steam3 {id}: {result.FailureKind?.ToString() ?? result.Status.ToString()} {result.FailureReason} (no valid file URL)");
                return 1;
            }
            Console.WriteLine($"Workshop {id}: {result.Content.Title}");
            Console.WriteLine($"file_url host: {file.Host}");
            Console.WriteLine($"Elapsed: {timer.ElapsedMilliseconds} ms");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Steam3 query failed ({ex.GetType().Name}).");
            return 1;
        }
    }

    public static int Run(string[] args)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch (IOException) { }

        if (!RouteDiagnosticsCliParser.TryParse(args, out var options, out bool showHelp, out string? error))
        {
            Console.Error.WriteLine($"参数错误：{error}");
            PrintUsage();
            return 2;
        }

        if (showHelp || options is null)
        {
            PrintUsage();
            return 0;
        }

        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };
        Console.CancelKeyPress += onCancel;

        try
        {
            var profiles = new List<RouteProfileResult>();

            if (options.RunMode is RouteDiagnosticsRunMode.Both or RouteDiagnosticsRunMode.Direct)
            {
                Console.Error.WriteLine($"[1] 正在测试直连路线（共 {options.SampleIds.Count} 个公开样本）...");
                using var directProvider = new ProxyGenerationProvider(
                    new ProxyRoute(ProxyMode.Direct, null),
                    AppSettingsExtensions.UserAgent);
                profiles.Add(WorkshopRouteDiagnostics.RunProfileAsync(
                    "直连",
                    ProxyMode.Direct,
                    directProvider,
                    options.SampleIds,
                    options.IncludeThirdParty,
                    cts.Token).GetAwaiter().GetResult());
            }

            if (options.RunMode is RouteDiagnosticsRunMode.Both or RouteDiagnosticsRunMode.Proxy)
            {
                string label = options.ProxyProfileMode == ProxyMode.Custom ? "自定义代理" : "系统代理";
                var route = options.ProxyProfileMode == ProxyMode.Custom
                    ? new ProxyRoute(ProxyMode.Custom, options.CustomProxyEndpoint)
                    : new ProxyRoute(ProxyMode.System, null);
                string proxyUser = options.ProxyProfileMode == ProxyMode.Custom
                    ? Environment.GetEnvironmentVariable("FIREAXE_DIAG_PROXY_USER") ?? ""
                    : "";
                string proxyPass = options.ProxyProfileMode == ProxyMode.Custom
                    ? Environment.GetEnvironmentVariable("FIREAXE_DIAG_PROXY_PASS") ?? ""
                    : "";

                Console.Error.WriteLine($"[2] 正在测试{label}路线（共 {options.SampleIds.Count} 个公开样本）...");
                using var proxyProvider = new ProxyGenerationProvider(
                    route,
                    AppSettingsExtensions.UserAgent,
                    proxyUser,
                    proxyPass);
                profiles.Add(WorkshopRouteDiagnostics.RunProfileAsync(
                    label,
                    options.ProxyProfileMode,
                    proxyProvider,
                    options.SampleIds,
                    options.IncludeThirdParty,
                    cts.Token).GetAwaiter().GetResult());
            }

            var report = new WorkshopRouteDiagnosticReport(
                DateTimeOffset.UtcNow,
                options.IspLabel,
                options.SampleIds,
                profiles);
            string markdown = WorkshopRouteDiagnostics.FormatMarkdownReport(report);

            if (!string.IsNullOrWhiteSpace(options.OutputPath))
            {
                string fullOut = Path.GetFullPath(options.OutputPath);
                string? dir = Path.GetDirectoryName(fullOut);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                FileSystemUtils.AtomicWriteAllText(fullOut, markdown);
                Console.Error.WriteLine($"诊断报告已写入：{fullOut}");
            }

            Console.WriteLine(markdown);
            return 0;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("诊断已取消。");
            return 130;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"诊断执行失败 ({ex.GetType().Name})：{ex.Message}");
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
            """
            FireAxe Next 国内工坊四维度网络诊断 CLI（无 GUI、只读、不写设置）

            用法：
              FireAxeNext.exe --diagnose-routes [选项]
              dotnet run --project FireAxe.GUI -- --diagnose-routes [选项]

            选项：
              --isp <名称>             标注当前运营商/网络环境（例如：电信 / 联通 / 移动）
              --ids <id1,id2,...>      指定公开 L4D2 工坊 ID（逗号分隔；默认使用 2121557118）
              --mode <both|direct|proxy>
                                       选择检测路线：both（默认对比直连与代理）| direct | proxy
              --proxy-mode <system|custom>
                                       代理路线类型：system（默认跟随系统代理）| custom
              --proxy <http://host[:port]>
                                       指定自定义 HTTP 代理地址（自动启用 custom；勿带用户名密码）
                                       如需代理认证，请通过环境变量 FIREAXE_DIAG_PROXY_USER /
                                       FIREAXE_DIAG_PROXY_PASS 传入，不会写入日志或报告
              --include-thirdparty     同时附带对比测试可选第三方元数据源（默认关闭）
              --out <文件路径>         将脱敏后的 Markdown 报告额外写入指定文件
              --help, -h               显示本帮助并退出
            """);
    }
}
