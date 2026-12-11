<div align="center">
  <img src="Images/readme-hero-zh.svg" width="100%" alt="FireAxe Next：《求生之路 2》模组管理器，现代续作">
  <br><br>
  <p><strong>用分组管理《求生之路 2》模组，而不是在一堆文件里翻找</strong></p>
  <p>创意工坊下载、冲突检测与一键推送，单文件即可运行。</p>
  <p>
    <a href="https://github.com/HadwinOFE/Fireaxe-Next/releases/latest"><img src="Images/button-download-zh.svg" width="168" height="45" alt="下载最新版"></a>
    <a href="https://github.com/HadwinOFE/Fireaxe-Next/releases"><img src="Images/button-releases-zh.svg" width="168" height="45" alt="查看全部版本"></a>
    <a href="https://github.com/HadwinOFE/Fireaxe-Next/issues"><img src="Images/button-issues-zh.svg" width="168" height="45" alt="提交问题反馈"></a>
    <a href="https://github.com/ktxiaok/FireAxe"><img src="Images/button-upstream-zh.svg" width="168" height="45" alt="访问上游 FireAxe 项目"></a>
  </p>
  <p>
    <a href="LICENSE"><img src="https://img.shields.io/badge/License-Apache_2.0-F0762B?labelColor=101725" alt="Apache-2.0 许可证"></a>
    <img src="https://img.shields.io/badge/.NET-10.0-512BD4?labelColor=101725" alt=".NET 10">
    <img src="https://img.shields.io/badge/Avalonia-12.1.6-8CA7FF?labelColor=101725" alt="Avalonia 12.1.6">
    <a href="https://github.com/HadwinOFE/Fireaxe-Next/releases"><img src="https://img.shields.io/github/v/release/HadwinOFE/Fireaxe-Next?include_prereleases=true&label=Release&color=68E0CB&labelColor=101725" alt="最新版本"></a>
  </p>
</div>

<p align="center">
  <a href="README.md">English</a> · <strong>简体中文</strong> · <a href="#特性">特性</a> · <a href="#界面预览">界面预览</a> · <a href="#入门">入门</a> · <a href="#常见问题">常见问题</a> · <a href="CHANGELOG.md">更新记录</a>
</p>

## FireAxe 的现代化延续

FireAxe Next 是 [FireAxe](https://github.com/ktxiaok/FireAxe)（作者 ktxiaok）的现代化延续，一个用于管理《求生之路 2》创意工坊模组与本地 VPK 的开源图形化工具。它保留了原版以“组”为核心的工作流，并带来现代化界面（Avalonia 12.1.6 + Semi + Ursa 2.3.2 + ReactiveUI）、面向大型模组库的列表虚拟化、拖拽导入、框选、约 90 MB 的单文件发布，以及只报告更新、绝不在后台静默下载文件的工坊检查。

<table>
  <tr>
    <td width="50%" valign="top">
      <h3>01 · 分组、标签与游玩方案</h3>
      <p>通过“组”对模组进行层级化管理，组即磁盘上的真实目录。每个模组可设置标签、优先级与依赖；引用模组则能把整套游玩方案一键切换。工坊模组带 Steam 来源徽章，分组可显示递归的启用/总数计数，还可框选模组并用 Ctrl/Shift 扩选。</p>
    </td>
    <td width="50%" valign="top">
      <h3>02 · 工坊下载与诚实的检查</h3>
      <p>下载创意工坊物品与合集，支持并行分块与断点续传；合集链接会被路由到合集流程，不再被误下为假 VPK。检查是只读的：物品只会被标记为“需要下载”“存在更新”或“无法获取详情”，下载永远由你手动触发。打开目录或检查全部后会汇总可用的工坊更新——全部更新、稍后再说，或忽略该版本，之后可在工具菜单里管理已忽略的更新。还可填入 Steam API 密钥，让被公开接口误报的物品也能可靠检查；密钥（与代理密码一样）以 DPAPI 加密存储。</p>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <h3>03 · VPK 冲突检测</h3>
      <p>读取全部已启用 VPK 的文件清单，在进游戏之前就报出同优先级下的同名文件冲突。检测结果带缓存，重复检查依然很快。</p>
    </td>
    <td width="50%" valign="top">
      <h3>04 · 一键推送</h3>
      <p>推送通过 NTFS 符号链接把已启用模组接入游戏，并按全局优先级重写 <code>addonlist.txt</code>，完成后报告链接文件数与总大小。不用复制几个 GB 的文件，取消推送同样干净。</p>
    </td>
  </tr>
</table>

## 特性

- 通过“组”对模组进行层级化管理（组对应真实目录）
- 下载创意工坊物品与合集，支持并行分块下载与断点续传；合集链接会被识别并路由到合集流程，不再被误下为假 VPK
- 只读的更新检查，逐项状态清晰，更新由“立即下载更新”手动触发
- 打开目录或检查全部后的工坊更新汇总：全部更新、稍后再说或忽略该版本，工具菜单里有已忽略更新管理
- 可选 Steam API 密钥支持，工坊详情更可靠；密钥与代理密码以 DPAPI 加密存储（Windows 当前用户），输入框为掩码显示
- 工坊模组原地转本地模组（适用于作者已删帖但本地 VPK 还能用的模组），保留分组、身份与预览图，属性面板显示原项目 ID
- 工坊模组的 Steam 来源徽章与可选的分组递归计数（启用/总数）
- 模组启用状态、标签、优先级与依赖管理
- VPK 冲突检测（带条目缓存）
- 模组问题扫描（文件缺失、存在更新、详情不可用等）
- `.addonroot` 导入与导出
- 拖拽导入 `.vpk` 文件与压缩包（zip/rar/7z）
- 本地 VPK 文件管理与信息展示
- 创意工坊物品信息展示
- 搜索与过滤，以及框选（Ctrl/Shift 扩选、Esc 恢复）
- 引用模组，快速切换不同游玩方案
- 面向大型模组库的列表与瓷砖视图虚拟化
- 全界面动画，带总开关（属性面板另有子开关），可一键关闭
- Windows 单文件发布，约 90 MB，无需安装

## 界面预览

> [!NOTE]
> 以下截图摄于早期版本；**v0.8.0** 已升级为 Avalonia 12 + Semi / Ursa 现代圆角界面、新用户引导卡片与平滑过渡动效。

![主窗口](Images/MainWindow.png)

<p align="center"><sub>主窗口：分组树、模组列表与详情一屏呈现。</sub></p>

<details>
<summary><strong>更多截图：下载列表与 VPK 冲突列表</strong></summary>

### 下载列表

![主窗口与下载列表窗口](Images/MainWindowAndDownloadListWindow.png)

### VPK 冲突列表

![VPK 冲突列表窗口](Images/VpkConflictListWindow.png)

</details>

## 入门

1. **下载**最新版（在 [Releases](https://github.com/HadwinOFE/Fireaxe-Next/releases) 获取，可配合同目录 `.sha256` 文件校验压缩包完整性），解压后运行单个 `FireAxeNext.exe`。官方正式构建与测试面向 **Windows x64**（单文件自包含 `.exe`，推送依赖 NTFS 符号链接，秘密存储依赖 Windows DPAPI）；仓库保留的跨平台兼容代码仅作实验性 / 社区自编译支持。运行时会申请管理员权限以创建符号链接（也可在 Windows 设置中开启“开发者模式”）。
2. **准备一个存放模组的目录**。注意：该目录不是 `left4dead2/addons` 或 `left4dead2/addons/workshop`。
3. 在 FireAxe Next 中点击“文件 → 打开目录”选择该目录。
4. 在“文件 → 设置”中设置游戏路径；同一处还可以选填 Steam API 密钥，让工坊检查更可靠，密钥以 DPAPI 加密存储而非明文。
5. **添加模组**：
   - 本地 VPK：放入目录后点击“文件 → 导入”，或把 `.vpk` 文件（或装有 VPK 的 zip/rar/7z 压缩包）直接拖到主窗口。
   - 创意工坊模组：右键打开上下文菜单，选择“新建 → 创意工坊模组”，填写物品 ID 或链接即可下载（物品与合集链接均可）。
6. **组织与推送**：创建分组整理模组，启用所需模组后点击 **推送**，将启用状态同步到游戏。
7. **检查**：点击检查按钮刷新状态。有更新时汇总弹窗可全部更新、稍后再说或忽略该版本（已忽略的更新可在“工具 → 已忽略的工坊更新”里查看）；单个物品用它自己的“立即下载更新”按钮下载——检查本身不会下载任何文件。

<details>
<summary><strong>从源码构建</strong></summary>

## 从源码构建

- 安装 .NET 10 SDK。
- 运行 `dotnet build FireAxe.sln`。
- 运行 `dotnet run --project FireAxe.GUI`。
- 运行 `dotnet test FireAxe.Core.Tests -c Release` 执行 Core 测试。

图形界面基于 Avalonia 12.1.6、Semi.Avalonia 12.1.0.2、Irihi.Ursa 2.3.2（含 Ursa.Themes.Semi）与 ReactiveUI.Avalonia 12.1.9。Windows 下推送依赖 NTFS 符号链接，Steam API 密钥与代理密码以 DPAPI 加密存储。

</details>

## 常见问题

### 为什么在游戏中看不到模组？

确认模组自身及其所在的所有分组均已启用，并已点击推送。若推送前游戏已在运行，请在游戏菜单中刷新模组。

### 如何迁移已订阅的创意工坊模组？

使用“工具”菜单中的创意工坊 VPK 查找器。

### 迁移后需要取消创意工坊订阅吗？

需要。FireAxe Next 不会管理创意工坊中已订阅的模组。

### 推送失败怎么办？

确认游戏目录所在文件系统为 NTFS 或其他支持符号链接的文件系统，并以管理员身份运行 FireAxe Next（或在 Windows 设置中开启“开发者模式”）。如需排查详细报错，可通过 **帮助 → 打开日志目录**（`Documents/FireAxe/Logs`）查看日志。

### 优先级如何生效？

同名文件存在于多个 VPK 时，游戏加载全局优先级最高者。全局优先级等于模组自身优先级与所有上级分组优先级之和。

### 如何使用引用模组？

引用模组指向另一个模组，并拥有独立的启用状态和优先级。可为一批模组创建引用模组，形成另一套游玩方案并快速切换。

### `.addonroot` 有什么用途？

`.addonroot` 用于保存模组信息，例如启用状态和创意工坊 ID。可导出一批模组分享给朋友，对方一键导入。

## 致谢与许可证

FireAxe Next 由 [HadwinOFE](https://github.com/HadwinOFE) 维护，基于 ktxiaok 的 [FireAxe](https://github.com/ktxiaok/FireAxe) 及其贡献者的工作。

Apache License 2.0。详见 [LICENSE](LICENSE)。

<p align="center"><sub>FireAxe Next · Built on FireAxe.</sub></p>
