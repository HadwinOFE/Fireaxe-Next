# FireAxe 项目交接文档（供 AI 智能体阅读）

> 本文档记录了从接手 FireAxe 项目以来的全部调查结论、已完成的工作、踩过的坑与遗留问题，目标是让后续任何 AI 智能体（或人类开发者）无需重新摸索，即可快速理解项目并继续工作。
>
> 初版：2026-11-30
> 最近更新：2026-12-04（补入 2026-12-03 晚间的全部改动与踩坑记录）
> 工作区根目录：`C:\Users\Hadwin\Desktop\AIWorkFlow\FireAxe Next`

---

## 目录

1. [项目概述](#1-项目概述)
2. [项目架构与工作原理](#2-项目架构与工作原理)
3. [构建环境与踩坑记录](#3-构建环境与踩坑记录)
4. [已完成改动清单](#4-已完成改动清单)
5. [关键文件定位地图](#5-关键文件定位地图)
6. [已知遗留问题](#6-已知遗留问题)
7. [给后续 AI 智能体的注意事项](#7-给后续-ai-智能体的注意事项)
8. [常用命令](#8-常用命令)

---

## 1. 项目概述

- **项目名**：FireAxe（旧称 L4D2AddonAssistant）
- **用途**：开源的《求生之路 2》（Left 4 Dead 2）模组（addon）管理器，桌面 GUI 工具
- **本仓库**：https://github.com/HadwinOFE/Fireaxe-Next （私有，FireAxe 的现代化续作）
- **上游主干**：https://github.com/ktxiaok/FireAxe
- **当前版本**：`0.7.3`（见 [Directory.Build.props](Directory.Build.props)）
- **许可证**：Apache-2.0
- **发布方式**：GitHub Actions 预发布工作流 `.github/workflows/pre-release.yml`（手动 `workflow_dispatch` 触发，产出**单文件 exe** 的 prerelease，标签 `v<版本>-pre.<运行号>`）。注意：该工作流文件只能在 GitHub 网页端维护，原因见 3.2 第 10 条
- **技术栈**：
  - 语言：C# / .NET 10（`TargetFramework: net10.0`）
  - GUI：Avalonia 11.3.9 + ReactiveUI（MVVM）+ Semi.Avalonia 主题
  - 依赖注入：Microsoft.Extensions.DependencyInjection
  - 日志：Serilog
  - JSON：Newtonsoft.Json
  - 关键第三方库：
    - `ValvePak`（解析 VPK 文件）
    - `ValveKeyValue`（解析 Valve KeyValues 文本）
    - `Downloader`（下载，支持断点续传）

### 核心功能特性

- 通过「组」层级式管理模组
- 下载创意工坊物品和合集
- 模组启用状态管理、标签管理
- VPK 冲突检测系统
- 模组优先级管理、依赖管理
- 模组问题检测系统
- 模组导入/导出（`.addonroot` 文件格式）
- 本地 VPK 文件管理、VPK 信息显示
- 创意工坊物品信息显示
- 搜索与过滤
- 引用模组（快速切换不同游玩方案）

---

## 2. 项目架构与工作原理

### 2.1 解决方案结构

解决方案文件 [FireAxe.sln](FireAxe.sln) 只含两个项目：

| 项目 | 作用 | 关键依赖 |
|---|---|---|
| [FireAxe.Core](FireAxe.Core/FireAxe.Core.csproj) | 纯逻辑核心，无 UI 依赖 | ValvePak、ValveKeyValue、Downloader、Newtonsoft.Json、Serilog |
| [FireAxe.GUI](FireAxe.GUI/FireAxe.GUI.csproj) | Avalonia 桌面 UI，MVVM | Avalonia 11.3、ReactiveUI、Semi.Avalonia、Microsoft.Extensions.DependencyInjection |

GUI 项目内部分层（均在 [FireAxe.GUI](FireAxe.GUI) 下）：
- [ViewModels/](FireAxe.GUI/ViewModels) — 每个窗口/视图一个 ViewModel，`MainWindowViewModel` 是总控
- [Views/](FireAxe.GUI/Views) — `.axaml` 界面 + code-behind
- [ValueConverters/](FireAxe.GUI/ValueConverters)、[DataTemplates/](FireAxe.GUI/DataTemplates)、[MarkupExtensions/](FireAxe.GUI/MarkupExtensions) — 绑定辅助
- [Assets/](FireAxe.GUI/Assets) — 图标、主题资源、令牌（`CommonResources.axaml`）
- [Resources/](FireAxe.GUI/Resources) — 本地化（`Texts.resx` 英文、`Texts.zh-Hans.resx` 中文）

启动入口：[Program.cs](FireAxe.GUI/Program.cs) → [App.axaml.cs](FireAxe.GUI/App.axaml.cs)（DI 装配 + 单实例锁）。

### 2.2 领域模型（改逻辑必读）

所有数据模型在 `FireAxe.Core`，根类型 [AddonRoot.cs](FireAxe.Core/AddonRoot.cs)（核心中的核心，1442 行）。

类层次：

```
AddonNode  (抽象基类，见 AddonNode.cs)
 ├─ AddonGroup          → 组，即目录，可嵌套（对应文件夹）
 ├─ VpkAddon            → 抽象，带 .vpk 文件的模组
 │    ├─ LocalVpkAddon      → 本地 VPK 文件
 │    └─ WorkshopVpkAddon   → 创意工坊模组（按 PublishedFileId 下载）
 └─ RefAddonNode        → 引用模组（指向另一个模组，用于快速切换游玩方案）
```

关键点：
- 每个 `AddonNode` 都有：`IsEnabled`（启用）、`Priority`（自身优先级）、`Tags`（标签）、`DependentAddonIds`（依赖）、`Problems`（问题列表）、`Id`（GUID）。
- **层级即文件系统**：组名 = 磁盘目录名；`AddonNode.FullFilePath` 用 `Group` 链拼出真实路径。改名/移动节点会同步重命名/移动磁盘文件。
- **全局优先级** `PriorityInHierarchy` = 自身优先级 + 所有祖先组优先级之和。冲突时游戏加载更高优先级的同名文件。
- **容器逻辑**统一在 [AddonNodeContainerService.cs](FireAxe.Core/AddonNodeContainerService.cs)：子节点唯一命名、按名/路径查找、移动通知。

### 2.3 数据持久化（`.addonroot`）

每个节点类有对应 `*Save` 纯数据类，通过 `TypeNameHandling.Auto` 做多态 JSON 序列化：

| 运行时类型 | Save 类 |
|---|---|
| `AddonNode` | [AddonNodeSave.cs](FireAxe.Core/AddonNodeSave.cs) |
| `AddonGroup` | [AddonGroupSave.cs](FireAxe.Core/AddonGroupSave.cs)（含 `Children`、`EnableStrategy`） |
| `VpkAddon` | [VpkAddonSave.cs](FireAxe.Core/VpkAddonSave.cs) |
| `WorkshopVpkAddon` | [WorkshopVpkAddonSave.cs](FireAxe.Core/WorkshopVpkAddonSave.cs) |
| `RefAddonNode` | [RefAddonNodeSave.cs](FireAxe.Core/RefAddonNodeSave.cs) |

序列化入口在 [AddonRoot.cs](FireAxe.Core/AddonRoot.cs)：`CreateSave()` / `LoadSave()` / `Serialize()` / `Deserialize()`。

仓库目录里生成：`.addonroot`（主数据）、`.addonrootversion`、`.addonrootdir/caches|backups`。

> **新增字段时务必做向后兼容**，参考 `WorkshopVpkAddonSave.AutoUpdateStrategy` 这种在 `set` 里做迁移的写法。

### 2.4 核心工作流

1. **打开/建立仓库**：`File → Open Directory` 后 `MainWindowViewModel` 创建 `AddonRoot` 绑定用户目录。
2. **导入模组**：
   - 本地 VPK：放进目录后 `File → Import`，生成 `LocalVpkAddon`。
   - 创意工坊：右键 `New → Workshop Addon`，填 item id 或链接，`WorkshopVpkAddon` 自动下载。
3. **下载**：[DownloadService.cs](FireAxe.Core/DownloadService.cs) 封装 `Downloader` 库，支持断点续传、并发限制、进度/速度上报。
4. **组织与启用**：创建 `AddonGroup` 嵌套分组；`AddonGroup.EnableStrategy` 支持 `None/Single/SingleRandom/All`。
5. **Push（最核心操作）**：[AddonRoot.Push()](FireAxe.Core/AddonRoot.cs)（约 754 行起）流程：
   1. 校验游戏路径（[GamePathUtils.cs](FireAxe.Core/GamePathUtils.cs) 可自动从注册表/SteamLibrary 找）。
   2. 删除 `left4dead2/addons` 里旧的 `fireaxe_link_*.vpk` 符号链接。
   3. 读现有 `addonlist.txt`（ValveKeyValue 解析），保留非 FireAxe 管理的条目。
   4. 遍历所有「层级内启用」的 VPK，用 `File.CreateSymbolicLink` 建符号链接指向真实 VPK。
   5. 按全局优先级降序重写 `addonlist.txt`。
   - ⚠️ 这就是为什么 README 强调需要 **NTFS**（能建符号链接）。
6. **检查系统（Check）**：
   - `AddonRoot.Check()` 对每个节点跑 `OnCheck`/`OnPostCheck`，产出各种 `AddonProblem`。
   - VPK 冲突检测 [AddonConflictUtils.cs](FireAxe.Core/AddonConflictUtils.cs)：读取所有启用 VPK 条目，按「全局优先级分组」，找出同优先级内同名文件冲突。条目读取结果有缓存（按完整路径+修改时间+大小），未变化的 VPK 不重复读。
   - ⚠️ **检查只读**（2026-12-03 起，见 4.3）：Check 本身**不下载任何文件**。工坊物品缺文件标记 `AddonDownloadRequiredProblem`（需要下载）、仅有新版本标记 `AddonUpdateAvailableProblem`（存在更新）、详情获取不到标记 `AddonDetailsUnavailableProblem`（无法获取详情）；下载一律由用户点「立即下载更新」手动触发（或开启默认关闭的设置「检查时自动下载」）。预览图只在本地缓存缺失时才拉取。

---

## 3. 构建环境与踩坑记录

### 3.1 环境现状

- **.NET SDK**：已安装 10.0.102（最初本机只有运行时无 SDK）
- **已确认可构建**：`dotnet build FireAxe.sln` 0 错误（仅 1 个依赖漏洞警告）

### 3.2 踩坑记录（按时间顺序）

1. **无 .NET SDK**：最初 `dotnet --list-sdks` 为空，只有 .NET 8 运行时。项目目标 `net10.0`，需装 .NET 10 SDK。用户用 `.exe` 安装器装了 10.0.102。

2. **winget 损坏**：`winget` 退出码 `0x8a150001`（内部错误），无法用 winget 安装。

3. **Schannel 证书损坏**：PowerShell/curl/winget 的 HTTPS 全部失败（`SEC_E_NO_CREDENTIALS 0x8009030E`），但 **Node.js 自带 OpenSSL 证书栈可正常联网**。下载 .NET 相关文件时用 Node 绕过。

4. **Git LFS 图标劫持（关键）**：`.gitattributes` 把 `*.ico *.png *.asset` 等配置为 `filter=lfs`。本地工作区（非完整 git 仓库，无 `.git`）里这些文件只是 LFS **指针文本**（约 130 字节），真实二进制没被拉下来。导致编译报 `CS7065: 图标流不是预期格式`。
   - 受影响文件共 8 个（`AppLogo.ico`、`avalonia-logo.ico`、`HalfLife2.asset`、`..._ReadMe.asset`、`MainWindow.png` 等）。
   - **修复**：用 Node 从 `https://media.githubusercontent.com/media/HadwinOFE/FireAxe/main/<路径>` 拉取真实内容，并逐一用 sha256 校验。

5. **残留进程锁文件**：`dotnet build` 报 `MSB3026/MSB3021 文件被 FireAxe 进程锁定`。原因是崩溃窗口或后台启动的 `FireAxe.exe` 还活着，锁住 `bin\Debug\net10.0\FireAxe.exe`。**编译前必须先确保无 FireAxe.exe 残留进程**。

以下为 **2026-12-03 晚间**（预发布 pre.1–pre.13 迭代期）新增的坑，前车之鉴：

6. **`.gitignore` 的 `*.manifest` 吞文件**：VS 默认 `.gitignore` 含 `*.manifest`，`FireAxe.GUI/app.manifest` 因此从未进仓库，CI 报 `CS1926` 而本地构建一切正常（pre.1 失败）。**规律：文件本地存在、CI 说不存在，先查 ignore 规则。**

7. **`IncludeSymbolsInSingleFile` 在现代 .NET 不可用**：该属性在 .NET 5+ 报 `NETSDK1142`（pre.3 失败）。单文件发布排除符号的正确做法：`IncludeNativeLibrariesForSelfExtract` + 条件化的 `DebugType=none`/`DebugSymbols=false`。**规律：加 MSBuild 属性前，先核对目标框架版本是否支持，不要凭旧知识。**

8. **`Directory.Build.props` 只能有一个 PropertyGroup**：预发布工作流用 PowerShell 以 `$props.Project.PropertyGroup.Version` 读版本号；一旦出现第二个 `PropertyGroup`，该表达式返回数组并拼出带空格的标签 `v0.7.3 -pre.5`，GitHub 以 422 拒绝建 Release（pre.5 失败）。条件化设置写在元素自身的属性上，不要新开 PropertyGroup。**规律：重构任何配置文件前，先查清所有解析它的消费者。**

9. **`ReadOnlyObservableCollection<T>.CollectionChanged` 是 protected**：直接订阅报 `CS0112`（pre.9 失败）。须通过接口订阅：`((INotifyCollectionChanged)collection).CollectionChanged += handler`。

10. **GitHub App 无 Workflows 权限**：经 API（连接器）创建/修改 `.github/workflows/` 下任何文件都会 403（删除却可以）。工作流文件的创建与修改只能由用户在 GitHub 网页端粘贴完成，AI 只能提供可直接粘贴的完整内容。

11. **Steam 两个工坊详情接口的字段方言不同（代价最大的一课）**：旧接口 `ISteamRemoteStorage/GetPublishedFileDetails` 返回 `consumer_app_id`；带 Key 的 `IPublishedFileService/GetDetails` 返回的是 `consumer_appid`（少一个下划线），且下载地址可能放在 `url` 而不是 `file_url`。解析器只认旧拼写时，GetDetails 的**全部**结果被误判无效（pre.12 回归：无法获取详情的物品从 11 个暴涨到约 250 个）。**规律：解析任何外部 API 前，必须拿真实响应样本逐字段核对，禁止假设两个接口字段一致；解析器要兼容两种拼写。**

12. **旧的无 Key 接口会系统性误报**：它对固定的 11 个工坊物品**每次**都返回 result 9（not found），与网络无关。这类物品拿不到 `file_url`/`time_updated`，检查与下载会静默无反应。**规律：「接口说不存在」不是事实，必须有第二信源（带 Key 接口或页面存在性）交叉验证。** 这正是后来加 Steam API Key 支持的原因。

13. **「检查」曾经带破坏性副作用**：旧 Check 在元数据缺失/版本不一致时会**静默下载整个 VPK**，且每次检查重拉全部预览图，实测把用户下行带宽跑满。已按第 6 条所述改为只读检查。**规律：读操作禁止带副作用，下载等写操作必须显式触发。**

14. **异步任务守卫会吞掉后续请求的标志位**：`CheckDownloadAsync` 的「任务在跑就复用」守卫把强制下载请求交给了一个已完成但未清理的旧任务，`forceDownload` 被静默丢弃，表现为「点立即下载毫无反应」。**规律：复用缓存任务前必须先判断 `IsCompleted`，已完成的任务视同不存在。**

15. **WeakReference 缓存不能当数据源**：工坊详情曾走 WeakReference 缓存，会话内不刷新，导致检查结果不可复现。缓存只能加速，不能作为事实来源；检查路径必须取新鲜数据，失败才回退缓存。

16. **Avalonia 11.3 的 `IStorageItem` 没有 `TryGetLocalPath()`**：拖放/存储文件取本地路径要用 `file.Path.LocalPath`，非本地结果交给下游 `File.Exists` 过滤（pre.16 失败，`CS1061`）。另注意 `DragEventArgs.Data` / `DataFormats.Files` 在 11.3 仍可用但已标过时（`CS0618`），后继是 DataTransfer API。

17. **库的实时文档可能写着尚未发布的 API**：SharpCompress 仓库 master 分支的 USAGE.md 写的是 `ArchiveFactory.OpenArchive`，但已发布的 1.0.0 包里只有经典的 `ArchiveFactory.Open`（pre.18 失败，`CS0117`）。**规律：新依赖的 API 以发布包本身为准——nuspec 里带有构建提交 SHA，按该 SHA 读到的源码才是事实，仓库当前文档只能作参考。**

### 3.3 本地调试数据

程序默认会打开某个本地目录（日志显示 `D:\Games\L4Dmods\...`），该目录里有用户实际的模组数据。

---

## 4. 已完成改动清单

以下改动均已编译通过（0 错误）并运行冒烟验证（进程存活、无 XAML 崩溃）。

### 4.1 环境修复

- 修复 8 个 Git LFS 指针文件为真实二进制（见 3.2.4）。

### 4.2 UI 现代化改造（分阶段）

**阶段 A：设计令牌体系** — 重写 [CommonResources.axaml](FireAxe.GUI/Assets/CommonResources.axaml)
- 建立 Light/Dark 双主题语义色令牌：`color_text` / `color_text_secondary` / `color_surface` / `color_surface_2` / `color_surface_3` / `color_border` / `color_accent` / `color_success|warning|danger`（及 `_subtle` 变体）。
- 新增圆角令牌（`radius_sm/md/lg`）、阴影令牌（`boxshadow_sm/regular/lg`）、间距令牌。
- 保留旧 `brush_*` key 做别名，兼容未迁移的现有绑定。

**阶段 B：主窗口布局现代化** — 重写 [MainWindow.axaml](FireAxe.GUI/Views/MainWindow.axaml)
- 顶部传统 `Menu` 下拉菜单 → 现代工具栏（品牌 logo + 文件/工具/操作/帮助四个下拉按钮 + 右侧突出 Push 主按钮）。
- 底部整合为现代状态栏（检查按钮、问题计数、上次推送时间，语义色）。

**阶段 C：视觉重塑**
- [App.axaml](FireAxe.GUI/App.axaml)：新增 `Border.Card`、`Border.Panel`、`Button.Primary`、`Button.Ghost` 样式，`Border.Level1` 改用令牌。
- [AddonNodeExplorerView.axaml](FireAxe.GUI/Views/AddonNodeExplorerView.axaml)：容器边框令牌化，节点卡片加圆角/阴影/hover+selected 动效。
- [AddonNodeView.axaml](FireAxe.GUI/Views/AddonNodeView.axaml)：标题图卡升级为 Card，问题面板用语义色淡底。
- [AddonTagView.axaml](FireAxe.GUI/Views/AddonTagView.axaml)：标签改为现代 chip（浅底+细边框+圆角）。
- [AddonNodeEnableButton.axaml.cs](FireAxe.GUI/Views/AddonNodeEnableButton.axaml.cs)：启用状态颜色从硬编码 `Colors.Lime/Orange/Gray` 改为令牌语义色。
- [AddonRefView.axaml](FireAxe.GUI/Views/AddonRefView.axaml)：跳转按钮加圆角 + hover 反馈。

**阶段 D：hover 圆角修复（最近一次）**
- 根因：Semi 主题按钮模板里 hover 背景画在内层 `ContentPresenter`，而 `CornerRadius` 之前只设在外层 `Button`，导致 hover 灰块直角。
- 修复：给 `Button.Primary`、`Button.Ghost`、`Button.HeaderButton`、`Button.JumpButton` 的内层 presenter 补上与外层一致的 `CornerRadius`。

### 4.3 2026-12-03 晚间改动（Fireaxe-Next 阶段，pre.6–pre.13 实测通过）

- **列表虚拟化**（`878b09f`）：`AddonNodeExplorerView` 去掉外层 ScrollViewer，网格视图改 `VirtualizingStackPanel`；瓦片视图未虚拟化（Avalonia 无虚拟化 WrapPanel，待决策）。
- **单文件发布**（`4ccf3e7`）：`ExportedAssets` 改为内嵌程序集资源（顺带根治遗留问题 1 的 `HalfLife2.asset` 缺失），`publish.py` 与预发布工作流均产出单个 exe。
- **VPK 冲突条目缓存**（`7ef6f7d`）：按路径+修改时间+大小缓存条目清单，未变化不重读。
- **Push 移出 UI 线程**（`6a89f48`）：`Task.Run` 包裹；Check/Import 因写 UI 绑定集合未做同样处理，留待 Core 层扫描/应用拆分重构。
- **检查只读化三刀**：预览图仅缓存缺失时拉取（`747dab8`）；Check 只标记不下载 + 默认关闭的「检查时自动下载」设置 + 手动下载命令（Core `88fb72f`、GUI `c09df60`）；自动重下指数退避 30s→2m→10m→30m（`6cbaaa7`）。
- **问题标记拆分**：缺文件=「需要下载」、仅有新版本=「存在更新」、详情拿不到=「无法获取详情」三个独立 Problem 类型（`51016b8`、`6619eb6` 等）；「立即下载更新」按钮仅在物品带标记时显示（`de37be4`）。
- **日志目录迁移**（`5df06eb`）：Serilog 输出从程序当前目录改为 `文档/FireAxe/Logs`。
- **Steam API Key 支持**（Core `700584f`、GUI `08e8c31`）：设置中填入 Key 后优先走 `IPublishedFileService/GetDetails`，失败回退旧接口；解析器兼容两种字段方言（`5d8cfda`，见 3.2 第 11 条）。Key 的 DPAPI 加密与测试门已于 2026-12-04 完成，见 4.4。

### 4.4 2026-12-04 改动（pre.14–pre.20 实测通过）

- **Steam API Key 的 DPAPI 加密**（`dcd0b89`）：GUI 层 `AppSettings` 用 `ProtectedData`（CurrentUser 范围）加密后以 `dpapi:` 前缀存入 `Settings.json`；旧明文首次加载自动迁移，解密失败降级为无 Key，不崩溃；Core 不动。
- **密钥测试门**（Core `8dc7ba4`、测试物品 `f529c51`、GUI `8285aac`）：起因是用户误改一位 Key 后，坏 Key 收到 Steam 的 HTML 拒绝页，逐物品回退又拖垮了旧接口。现 Key 须先在设置窗口点「测试密钥」通过（探针物品 `2121557118`）；`AppSettings` 保存已验证 Key 的 SHA-256 哈希，改动 Key 即失效；检查只通过 `EffectiveSteamApiKey` 拿到已验证的 Key。GetDetails 改为先查 HTTP 状态码再解析，被拒的 Key 按哈希在进程内熔断。
- **拖拽导入（上游 #36）**（`ccefe5f`，修复 `2851530`）：把 .vpk 文件拖到主窗口的浏览器区即复制进当前组并走导入流程；仅主窗口启用（`IsFileDropImportEnabled` 样式属性），选取器窗口不启用；同名文件跳过不覆盖。
- **拖入压缩包解压导入**（`64b3337`，API 修复 `4831222`，细节完善 `1edde43`）：.zip/.rar/.7z 经 SharpCompress 1.0.0（GUI 层引用）解压出 .vpk 后导入。保留包内目录层级（`Import` 本就按目录树建组，Core 零改动）；全部条目同属一个顶层文件夹时自动剥一层；条目路径先消毒防穿越；先解压为临时名、成功后改正式名。每个包在当前组下建以包名命名的目录（已存在则合并，一个文件都没落地则自动删除空目录）；解压进度经浏览器视图模型的 `DropImportStatusText` 显示在主窗口状态栏，结束自动清空。从 Bandizip 等压缩软件里直接拖出的文件是虚拟文件（`FileGroupDescriptor`/`FileContents`），Avalonia 无现成接口，仍不支持；用户已选择以「拖压缩包」覆盖该场景。

---

## 5. 关键文件定位地图

| 想改什么 | 先看 |
|---|---|
| 模组/组/引用的数据结构、优先级、标签、依赖逻辑 | `FireAxe.Core/AddonNode.cs`、`AddonGroup.cs`、`RefAddonNode.cs`、`VpkAddon.cs` |
| Push 行为、符号链接、addonlist 生成 | `FireAxe.Core/AddonRoot.cs` 的 `Push()` |
| 下载、创意工坊/合集获取 | `DownloadService.cs`、`WorkshopVpkAddon.cs`、`PublishedFileUtils.cs`、`WorkshopCollectionUtils.cs` |
| VPK 解析（读 addoninfo、预览图） | `VpkUtils.cs`（基于 ValvePak） |
| 保存格式/字段 | 各 `*Save.cs` + `AddonRoot.cs` 的 `Serialize/Deserialize` |
| 主窗口菜单/命令编排 | `FireAxe.GUI/ViewModels/MainWindowViewModel.cs` |
| 设置项 | `FireAxe.GUI/AppSettings.cs`（存于文档目录 `FireAxe/Settings.json`） |
| 界面文本/本地化 | `FireAxe.GUI/Resources/Texts.resx` + `Texts.zh-Hans.resx` |
| 设计令牌/主题色 | `FireAxe.GUI/Assets/CommonResources.axaml` |
| 全局样式（卡片/按钮/面板） | `FireAxe.GUI/App.axaml` |
| 界面布局 | `FireAxe.GUI/Views/*.axaml` |
| 问题检测规则 | `FireAxe.Core/*Problem.cs` + `AddonConflictUtils.cs` |

---

## 6. 已知遗留问题

以下均为**既有业务问题**，非本次 UI 改造引入，尚未处理：

1. ~~**`HalfLife2.asset` 运行时缺失**~~ **已解决（2026-12-03，`4ccf3e7`）**：`ExportedAssets` 已改为内嵌程序集资源，不再依赖输出目录旁的文件。

2. **Steam 创意工坊图片下载 SSL 失败**：日志大量 `The SSL connection could not be established`。大概率与系统 Schannel 证书损坏（见 3.2.3）同源。

3. **GitHub 版本检查 403 限流**：程序启动时更新检查被 GitHub API 限流，属正常现象。

4. **依赖漏洞警告**：`Tmds.DBus.Protocol 0.21.2` 有高危漏洞（`NU1903`，GHSA-xrw6-gwf8-vvr9）。是 Avalonia 的 Linux DBus 传递依赖，Windows 构建不受影响。可通过锁版本或升级 Avalonia 消除。

---

## 7. 给后续 AI 智能体的注意事项

### 7.1 Avalonia 陷阱（务必牢记）

1. **`Application.Styles` 加载早于 `Application.Resources`**：在 `Application.Styles` 里不能用 `{StaticResource ...}` 引用定义在 `CommonResources.axaml`（属于 `Application.Resources`）的令牌，会报 `Static resource 'xxx' not found`。
   - 正确做法：`Application.Styles` 层用**字面量**（圆角/阴影），只有颜色用 `{DynamicResource ...}`（运行时解析，能正确命中主题字典）。
   - 教训：早期在 `App.axaml` 的 Styles 里写 `{StaticResource radius_md}` 导致运行崩溃。

2. **阴影过渡类名是 `BoxShadowsTransition`，不是 `BoxShadowTransition`**：写错会导致整个程序集 XAML 预编译失败，运行时报 `No precompiled XAML found for FireAxe.App`（级联失败）。

3. **`Button` 没有 `BoxShadow` 属性**：只有 `Border`/`Decorator` 有。给 Button 设 `BoxShadow` 会编译报错。

4. **hover 背景直角问题**：Semi 按钮模板 hover 背景在内层 `ContentPresenter`，要圆角必须给 presenter 也设 `CornerRadius`（见阶段 D 修复）。

5. **嵌套 selector `^` 需父选择器**：控件级 `Button.Styles` 里不能直接写 `^:pointerover`，要写完整类型选择器（如 `Button.ClassName:pointerover`）。

### 7.2 构建前检查

- 编译前先确认无 `FireAxe.exe` 残留进程（`tasklist | grep FireAxe`），否则 exe 被锁导致 `MSB3026`。
- 若用 `dotnet run` 或后台启动测试，结束后务必回收进程。

### 7.3 协作纪律（用户 2026-12-04 定版，优先级最高）

- **改代码前先汇报**：先报告调查结果，再给出拟定方案，用户确认后才动手改仓库。禁止「调查完顺手就提交」。
- **写后必回读**：经连接器写入后必须回读验证，并检查内层结果——连接器外层 `ok:true` 不代表内层操作成功（内层可能带 `isError:true`）。
- **`search_code` 在本仓库不可靠**（多次返回 0 条/不完整），查代码以逐文件 `get_file_contents` 直读为准。
- 待办事项的权威清单在用户的待办空间（FireAxe-Next更新待办方案专用），本文档不重复维护待办，只记录事实与教训。

### 7.4 联网纪律

- 本机 Schannel 证书损坏，PowerShell/curl 的 HTTPS 不可用；**Node.js 可用**。需要下载文件时优先用 Node 的 `https` 模块。

---

## 8. 常用命令

```bash
# 构建整个解决方案
dotnet build FireAxe.sln

# 只构建 GUI（更快）
dotnet build FireAxe.GUI/FireAxe.GUI.csproj

# 运行程序
dotnet run --project FireAxe.GUI
# 或直接运行编译产物
./FireAxe.GUI/bin/Debug/net10.0/FireAxe.exe

# 检查 .NET SDK
dotnet --list-sdks

# 检查残留进程
tasklist | grep FireAxe
```

---

## 附：关于 Rust 重写的评估结论（摘要）

用户曾询问用 Rust 重写的可能性，结论：**技术可行但性价比低**。

- GUI 是最大成本：Rust 无等价成熟的 Avalonia 替代，egui/Slint/iced/gtk-rs 均不理想，Tauri+Web 最现实但等于重写整个 UI。
- 核心逻辑（`FireAxe.Core`）好迁，但 VPK/KeyValues 两个 Valve 专有格式在 Rust 侧无同等质量的库，需自维护。
- 性能收益几乎为零（瓶颈在 IO/网络）。
- 若真要重写：先重写 Core + CLI 验证，GUI 用 Tauri，VPK/KeyValues 封装为独立 crate。
- 目的若是「更好用/更好看」，留在 C# 继续打磨性价比更高。
