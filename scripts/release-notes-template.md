FireAxe Next 用来管理《求生之路 2》的创意工坊模组和本地 VPK。以下是 {{tag}}（{{date}}）的更新内容和安装说明。

## 本版亮点

{{zh}}

## 下载与校验

1. 下载 `{{portable}}` 和对应的 `.sha256` 校验文件。
2. 在下载目录打开 PowerShell，执行下方命令。将结果与校验文件中的第一串字符完整比对，忽略大小写。
3. 确认来源可信且校验值一致后，解压并运行 `FireAxeNext.exe`，无需单独安装 .NET。

```powershell
Get-FileHash .\{{portable}} -Algorithm SHA256
```

从 v0.8.7 起可在应用内检查更新、校验并重启。更早版本需手动下载解压。正式版便携包提供 GitHub 构建来源证明。若要替换并重新链接 SteamKit2，请下载 `{{materials}}` 和对应的 `.sha256` 文件，参阅 [LGPL 重新链接说明]({{repo}}/blob/{{tag}}/docs/LGPL-RELINKING.md)。

## 系统要求与已知限制

- Windows 10/11 x64，推荐 NTFS。推送需要在游戏的 `left4dead2/addons` 中创建符号链接并写入 `left4dead2/addonlist.txt`。
- 建链权限不足时，可按[微软指南](https://learn.microsoft.com/zh-cn/windows/advanced-settings/developer-mode)开启开发者模式，或以管理员身份重启应用。
- 设置与日志保存在 `Documents\FireAxe Next\`。首次升级时会从 `Documents\FireAxe\` 复制已有设置，保留原目录。
- 默认检查 GitHub Releases 更新并从公开 Gist 获取公告，可在设置中关闭。下载镜像可选，校验信息优先从官方获取，官方不可达时须经确认才使用镜像校验。
- Steam 匿名查询和第三方数据源默认关闭。模组 VPK 只从 Steam 官方 CDN 下载。可选的 Steam API 密钥使用 Windows DPAPI 在本地加密，仅发送至 Steam 官方 API。
- 程序未签名。如遇 SmartScreen 提醒，请核对来源、SHA-256 和构建来源证明。校验值无法证明发布者身份，来源存疑或校验失败时请勿运行。

请在 [Issues]({{repo}}/issues) 选择对应表单，附上应用和 Windows 版本、复现步骤及脱敏日志片段。可通过「帮助 → 打开日志目录」找到日志，工坊问题可使用「复制诊断信息」。请隐去用户名、完整路径、密钥、令牌和代理凭据。安全漏洞请按 [SECURITY.md]({{repo}}/blob/{{tag}}/SECURITY.md) 私密报告。

**English · What's new, installation and known limitations**

FireAxe Next manages Left 4 Dead 2 Workshop mods and local VPKs. Here are the changes and installation instructions for {{tag}} ({{date}}).

## Highlights

{{en}}

## Download & Verify

1. Download `{{portable}}` and its matching `.sha256` file.
2. Run the command below in PowerShell from the download folder. Compare the entire hash with the first value in the checksum file, ignoring case.
3. Once you trust the source and the hash matches, extract the ZIP and run `FireAxeNext.exe`. No separate .NET installation is required.

```powershell
Get-FileHash .\{{portable}} -Algorithm SHA256
```

Versions starting with v0.8.7 support verified in-app updates and restart. For earlier versions, download and extract the ZIP manually. GitHub build provenance is available for the stable portable package. To replace and relink SteamKit2, download `{{materials}}` and its `.sha256` file and follow the [LGPL relinking instructions]({{repo}}/blob/{{tag}}/docs/LGPL-RELINKING.md).

## System requirements & known limitations

- Windows 10/11 x64. NTFS is recommended. Push needs permission to create symbolic links in `left4dead2/addons` and write to `left4dead2/addonlist.txt`.
- If link creation fails due to permissions, [enable Developer Mode](https://learn.microsoft.com/en-us/windows/advanced-settings/developer-mode) or restart the app as administrator.
- Settings and logs are stored in `Documents\FireAxe Next\`. On first upgrade, the app copies existing settings from `Documents\FireAxe\` and keeps the original directory.
- Update checks on GitHub Releases and announcements from a public Gist are enabled by default. You can disable them in Settings. Download mirrors are optional. Checksum verification uses official sources first and requires confirmation before falling back to a mirror.
- Anonymous Steam queries and third-party sources are off by default. VPKs come only from Steam’s official CDN. Windows DPAPI protects the optional Steam API key locally. The app sends it only to the official Steam API.
- The executable is unsigned. If SmartScreen warns you, check the source, SHA-256 and build provenance. A hash alone cannot identify the publisher. Do not run the app if the source is unclear or the hash differs.

## Feedback & Security

Use the appropriate [issue form]({{repo}}/issues) and include the app and Windows versions, reproduction steps and a redacted log excerpt from **Help → Open Log Directory** or **Copy Diagnostics** for Workshop problems. Remove usernames, full paths, keys, tokens and proxy credentials. Report vulnerabilities privately as described in [SECURITY.md]({{repo}}/blob/{{tag}}/SECURITY.md).

{{footer}}
