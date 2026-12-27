<p align="center">
  <img src="Images/AppLogo.png" width="72" height="72" alt="FireAxe Next">
</p>
<h1 align="center">FireAxe Next</h1>
<p align="center"><strong>以组为单位，层级管理《求生之路 2》模组。</strong><br>
拖入 VPK 和压缩包，按组切换模组，集中处理创意工坊更新。</p>
<p align="center">
  <a href="https://github.com/HadwinOFE/Fireaxe-Next/releases/latest"><img src="Images/button-download-zh.svg" width="168" height="45" alt="下载 Windows x64 版"></a>
</p>
<p align="center">
  <a href="#快速开始">快速开始</a> · <a href="https://github.com/ktxiaok/FireAxe">上游项目（ktxiaok/FireAxe）</a> · <a href="README.en.md">English</a>
</p>
<p align="center">
  <img src="https://img.shields.io/badge/Windows-x64-8CA7FF?labelColor=101725" alt="Windows x64"> <a href="https://github.com/HadwinOFE/Fireaxe-Next/releases/latest"><img src="https://img.shields.io/github/v/release/HadwinOFE/Fireaxe-Next?label=Release&amp;color=68E0CB&amp;labelColor=101725" alt="最新发行版"></a> <a href="https://github.com/HadwinOFE/Fireaxe-Next/actions/workflows/ci.yml"><img src="https://github.com/HadwinOFE/Fireaxe-Next/actions/workflows/ci.yml/badge.svg?branch=main" alt="CI"></a> <img src="https://img.shields.io/badge/.NET-10.0-512BD4?labelColor=101725" alt=".NET 10.0"> <img src="https://img.shields.io/badge/Avalonia-12.2.2-8CA7FF?labelColor=101725" alt="Avalonia 12.2.2">
</p>

![FireAxe Next 主界面](Images/MainWindow-zh.png)

## 拖放导入演示

把 `.vpk`、`.zip`、`.rar` 或 `.7z` 拖进窗口即可导入。压缩包里的 VPK 不用提前手动解压。

![从资源管理器拖入 VPK 和压缩包](Images/vpk-import-zh.gif)

## 相比原版 FireAxe，有哪些变化？

| 功能 | 原版 FireAxe | FireAxe Next |
| --- | --- | --- |
| 界面 | 经典布局 | 新瓷砖和属性面板，支持深浅色主题 |
| 本地导入 | 拖放 VPK 是上游需求 | 直接拖入 VPK、ZIP、RAR、7z |
| 工坊模组更新 | 有更新策略 | 集中处理：全部更新、稍后或忽略此版本 |
| 推送反馈 | 成功后手动关弹窗 | 手动推送默认预览，可回退上次部署。也可开启自动推送，合并连续启停操作 |
| 筛选与批量 | 无快捷筛选条与批量操作面板 | 快捷筛选条、结果计数与多选批量操作面板（启停、优先级、标签、移动、冲突忽略等） |
| 依赖与冲突 | 仅列出基础冲突 | 工坊依赖核验、双向依赖树、VPK 冲突忽略与内容对比、重复 VPK 查找和资源占用分析 |
| 代理与更新 | 无热切换代理与应用内自更新 | 代理热切换与三路连接测试、应用内校验自更新（含可选镜像）与软件公告 |

分组、引用、优先级和 VPK 冲突检测延续自原版；已有模组库的处理方式见[从原版 FireAxe 迁移](#从原版-fireaxe-迁移)。

上游讨论：[VPK 拖放 #36](https://github.com/ktxiaok/FireAxe/issues/36) · [工坊更新 #52](https://github.com/ktxiaok/FireAxe/issues/52) · [推送提示 #46](https://github.com/ktxiaok/FireAxe/issues/46)

## 下载与安装

1. 打开 [GitHub Releases](https://github.com/HadwinOFE/Fireaxe-Next/releases/latest)，在 **Assets** 中下载 `FireAxe-Next-<版本>-win-x64.zip` 和同版本的 `.zip.sha256`。不要下载 `Source code`，那是源码。
2. 按下方步骤核对 SHA-256。校验通过后解压，运行 `FireAxeNext.exe`。

<details>
<summary>如何校验下载？遇到 SmartScreen 提醒怎么办？</summary>

发布包未做代码签名，Windows 可能显示 SmartScreen 提醒。先确认下载来自本项目的 GitHub Releases，再在下载目录打开 PowerShell，将下面的文件名换成实际下载的 ZIP：

```powershell
Get-FileHash .\FireAxe-Next-0.8.8-win-x64.zip -Algorithm SHA256
```

将输出的 Hash 与同版本 `.zip.sha256` 文件开头的校验值对比，忽略大小写。对不上就不要运行。校验值只能确认下载包与发布方公布的哈希一致，不等同于代码签名。

</details>

自 v0.8.7 起，应用支持下载更新、核对 SHA-256 并自动替换重启。v0.8.8 新增后台下载，可重开更新窗口查看进度，下载完成后再选择重启。正式版 ZIP 提供 GitHub 构建来源证明（Attestation）。

**系统要求：** Windows x64，推荐 Windows 11。不支持 Windows 7 / 8.1。Windows 10 用户请先核对 [.NET 10 支持的版本](https://learn.microsoft.com/zh-cn/dotnet/core/install/windows)。推送时需要写入游戏的 `left4dead2/addons` 和 `left4dead2/addonlist.txt`，并创建符号链接，推荐使用 NTFS。只有建链接权限不足时，才需要按提示开启 [Windows 开发者模式](https://learn.microsoft.com/zh-cn/windows/advanced-settings/developer-mode)或以管理员身份重启后再推送。

## 快速开始

1. **建一个模组库。** 新建一个单独的文件夹，例如 `D:\L4D2-Mods`。不要把游戏的 `left4dead2/addons` 当作模组库。
2. **打开库，设置游戏路径。** 在「文件 → 打开目录」选中模组库，再到「文件 → 设置」填写游戏路径。
3. **加入模组。** 把本地 `.vpk` 或 `.zip`、`.rar`、`.7z` 压缩包拖进窗口。若 ZIP 文件名有多种解读，请按路径预览选择正确的编码。添加创意工坊模组时，右键选择「新建 → 创意工坊模组」，粘贴链接或填写 ID。
4. **启用并推送。** 勾选要玩的模组及其所在分组，点击「推送」或在主窗口按 `Ctrl+P`，在默认开启的预览中核对变更并确认。若游戏已经运行，进入游戏的「附加内容」菜单刷新模组。

### 启停后自动推送

默认使用手动推送。要自动同步，先手动核对并推送已有变更，再在「文件 → 设置」打开「自动推送」。每次主动启停模组、分组或依赖后，FireAxe 会从最后一次有效操作起等待一段时间，再合并推送。默认和推荐等待时间为 2000 ms，范围为 200–5000 ms。更改数值后点击「应用」或按 Enter。启停后又改回原状，不会写入游戏目录。

- **暂停和恢复**　主窗口聚焦时，紫色「推送」左侧的循环箭头会缓慢转动，失焦后停转。点击箭头暂停自动推送，再点暂停图标恢复。已开始的推送会先安全完成。暂停期间有待推送的启停变更时，按钮变为橙色。
- **立即推送**　点击「推送」或按 `Ctrl+P` 可立即处理通过核验的启停变更。暂停期间执行一次，之后仍然暂停。此时没有变更会显示「没有要新增或移除的项」，即使已关闭推送成功通知。自动推送成功通知会列出本次变化、已推送模组总数和总大小。
- **处理其他变更**　导入、改名、调整优先级和后台下载不会触发推送。文件缺失时请先补齐，再主动恢复。若还有其他待确认的差异，请关闭自动推送，手动预览并推送。

自动模式下，包括暂停期间，部署预览和手动回退均不可用。关闭自动推送后会恢复原来的预览设置，有有效快照时可回退最近一次部署。状态栏的「已同步」表示游戏目录已更新，运行中的游戏可能仍需刷新附加内容。

## 三种常用玩法

### 给不同玩法各建一套模组

把战役地图、武器皮肤和整活模组分开，想换一套时按组启用。用「仅启用／禁用所有分组」可以保留组内每个模组的勾选；同一个模组也可以用引用放进多套搭配，不占第二份文件。推送用符号链接接入游戏，也不用把整个库再复制一遍。用快捷筛选条找出目标模组，多选后即可在批量操作面板中统一启停、调整优先级、修改标签或移动模组。

### 补齐地图分包，按自己的节奏更新

FireAxe Next 会检查作者在工坊声明的依赖，列出缺失分包，确认后再下载。库里已有的分包会复用；作者未声明的分包需要手动添加。工坊更新可集中处理，也可以稍后再更或忽略当前版本。已下载的工坊模组可转为本地模组。在双向「模组依赖树」中，你可以查看前置依赖和被谁依赖、定位关联模组或清理失效依赖。

### 进游戏前先找冲突

VPK 冲突列表会标出多个模组中路径相同的文件。可批量核对内容是否一致，也可选取两项并排查看文本差异。按文件类别筛选后，可直接在列表中将模组设为优先或禁用。对于预期内的冲突，可忽略整个模组，或用通配符设置全局忽略路径。

<details>
<summary>查看下载列表与 VPK 冲突列表</summary>

![主窗口与下载列表](Images/MainWindowAndDownloadListWindow-zh.png)

![VPK 冲突列表](Images/VpkConflictListWindow-zh.png)

</details>

## 从原版 FireAxe 迁移

FireAxe Next 延续了 [ktxiaok 的 FireAxe](https://github.com/ktxiaok/FireAxe)，沿用 `.addonroot` 模组库格式。从原版 FireAxe 或 FireAxe Next v0.8.6 及更早版本升级时，若启动时 `Documents\FireAxe Next` 中没有 `Settings.json`，Next 会自动从 `Documents\FireAxe` 复制 `Settings.json` 和 VPK 冲突忽略清单，原目录保持不变。在同一台电脑上使用同一 Windows 账号时，DPAPI 加密的 Steam API 密钥和代理密码可直接沿用。

先关闭原版，再启动 Next，通常可以直接打开原库。**第一次用 Next 保存前，建议备份整个库目录和设置文件**。不要让两个版本同时操作同一个库；如果要退回原版，请用备份。

## 常见问题

<details>
<summary>已经在 Steam 订阅的模组，需要退订吗？</summary>

FireAxe Next 不会替你退订。可以用「工具 → 创意工坊 VPK 查找器」把已订阅的模组迁到自己的库中。确认迁移完成后，可取消原订阅，避免游戏同时加载两份。

</details>

<details>
<summary>推送后，为什么游戏里没有出现模组？</summary>

先确认模组和它所在的每一级分组都已启用，并且推送没有报错。游戏已经打开时，到「附加内容」菜单刷新模组。若推送失败，检查游戏路径、目录写入权限和符号链接支持，再到「帮助 → 打开日志目录」查看具体原因。

</details>

<details>
<summary>怎么分享一套模组，或者把库搬到另一台电脑？</summary>

导出 `.addonroot` 可以分享模组清单和分组配置，**不包含 VPK 文件**。接收方需另行获取对应文件。搬迁自己的库时，则直接复制完整库目录，保留其中的 `.addonroot` 和模组文件。

</details>

<details>
<summary>删除后还能撤销吗？</summary>

普通删除会把文件移到 Windows 回收站。使用 **Shift+Delete** 确认永久删除后，可在 8 秒内点击「撤销」。倒计时结束、关闭通知、切换库或退出程序都会提交删除；在模组选择窗口发起的删除也会在关闭该窗口时执行。

</details>

<details>
<summary>创意工坊或 GitHub 连接不畅怎么办？</summary>

在「设置」中可随时切换直连、系统代理或自定义 HTTP 代理（支持身份验证），无需重启。连接测试分三行显示 Steam API、预览图 CDN 和模组文件 CDN 的结果，也可运行 `FireAxeNext.exe --diagnose-routes` 排查连接问题。

工坊默认连接 Steam。若公开接口漏掉未列出的物品，可在「设置」中启用 Steam 匿名查询（SteamKit2），无需个人账号或 API 密钥。也可启用第三方工坊信息源，它只接收物品 ID。两项均默认关闭，模组文件仍仅从 Steam 官方 CDN 下载。GitHub 下载可选官方直连、`gh-proxy.com`、`ghfast.top` 或自定义 HTTPS 镜像前缀。

</details>

<details>
<summary>Steam API 密钥必须填写吗？会上传日志吗？</summary>

密钥可选。Steam API 密钥和代理密码用 Windows DPAPI 按当前用户在本机加密。剪贴板中的工坊链接仅在本机识别，剪贴板内容不会上传。本项目不收集使用情况遥测，也不会自动上传日志。日志保存在 `Documents\FireAxe Next\Logs`。

启动时默认静默检查 GitHub Releases 更新并从公开的 GitHub Gist 获取公告。可在「设置」中关闭，仍可从「帮助」菜单手动检查更新或获取公告。即使选择了 GitHub 下载镜像，版本信息和 SHA-256 校验值也优先从 GitHub 官方获取。仅在官方校验源不可达且经你明确确认后，才会使用镜像校验值。

</details>

## 反馈与贡献

- 遇到问题请提交 [Issue](https://github.com/HadwinOFE/Fireaxe-Next/issues)，附上程序版本、Windows 版本、发生问题的步骤和脱敏后的日志片段。
- 安全问题请通过 [私密报告](SECURITY.md) 提交。参与开发请看 [CONTRIBUTING.md](CONTRIBUTING.md)。
- 感谢 [原版 FireAxe](https://github.com/ktxiaok/FireAxe) 的作者 ktxiaok 和各位贡献者。本项目使用 [Apache 2.0](LICENSE) 许可；第三方署名见 [NOTICE](NOTICE)。
