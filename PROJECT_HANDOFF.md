# FireAxe Next 项目交接文档（供 AI 智能体阅读）

> 本文档是自包含交接：新接手的模型无需任何先前对话上下文，读完即可理解项目现状、规矩与坑，并继续工作。
>
> - 初版：2026-11-30
> - 最近更新于 2026-12-15，对应 `v0.8.4`，上一版为 `v0.8.2`（`5a44697`）。本版已通过用户验收，主要变化见 §4.1，回归检查见 §6.1。
> - 维护要求：每次有实质落地（功能、版本、规矩、已知问题变化）后同步更新本文档的日期、HEAD 与相关章节；过期信息比没有更危险。

---

## 目录

1. [项目概述与当前状态](#1-项目概述与当前状态)
2. [架构与工作原理](#2-架构与工作原理)
3. [构建、测试、发布与 CI](#3-构建测试发布与-ci)
4. [近期已落地工作（2026-12-05 → 12-14）](#4-近期已落地工作2026-12-05--12-14)
5. [关键坑（根因 + 正确做法）](#5-关键坑根因--正确做法)
6. [待验证 / 未决 / 已放弃](#6-待验证--未决--已放弃)
7. [与 Hadwin 协作的规矩](#7-与-hadwin-协作的规矩)
8. [关键文件定位地图](#8-关键文件定位地图)
9. [常用命令](#9-常用命令)

---

## 1. 项目概述与当前状态

### 1.1 是什么

- **项目名**：FireAxe Next（仓库 HadwinOFE/Fireaxe-Next；Release 发行压缩包内可执行文件名为 `FireAxeNext.exe`，开发编译输出名保持 `FireAxe.exe`，数据目录保留 `Documents/FireAxe/` 以平滑升级）
- **用途**：开源的《求生之路 2》（Left 4 Dead 2）模组（addon）管理器，Windows 桌面 GUI 工具。
- **本仓库**：`HadwinOFE/Fireaxe-Next`（已公开），是上游 `ktxiaok/FireAxe` 的现代化续作，2026-11-30 建仓；官方正式构建与测试主打 Windows x64（单文件自包含 `FireAxeNext.exe`），保留跨平台兼容代码作为实验性/社区自编译支持。
- **维护者/用户**：Hadwin。他本人构建、真机运行测试；AI 负责调查、改代码、回读验证（分工见 §7）。
- **许可证**：Apache-2.0（根目录 `LICENSE`）。
- **当前版本**：`0.8.4`（`Directory.Build.props` 的 `Version`，改它有讲究，见 §5.1）。
- **界面语言**：简体中文 + 英文双语 resx（`FireAxe.GUI/Resources/Texts.resx` 英文、`Texts.zh-Hans.resx` 中文），新增文案必须双语同步。

核心功能：

- 分组与磁盘目录对应，可嵌套。支持标签、优先级、依赖、递归切换分组或全部项目以及 8 秒撤销。
- 创意工坊物品与合集下载、更新检查、依赖预览与缺失分包补全。同一模组的并发更新请求共享任务，见 §2.4。
- 本地 VPK 管理与信息显示；VPK 冲突检测；模组问题检测系统（各种 `*Problem`）。
- 引用模组（`RefAddonNode`，快速切换游玩方案）。
- 导入/导出（`.addonroot` 存档格式）；拖拽导入 `.vpk` 与压缩包（zip/rar/7z 解压导入）。
- **Push**：把启用模组以 NTFS 符号链接推入游戏 `left4dead2/addons` 并重写 `addonlist.txt`（核心操作，见 §2.4）。

### 1.2 技术栈（2026-12-11 核实自 `Directory.Packages.props` 与 csproj）

| 层 | 内容 |
|---|---|
| 语言/框架 | C# / .NET 10（`net10.0`），Nullable 开启 |
| GUI | Avalonia **12.1.6**（+ Desktop / Fonts.Inter 同版）、Semi.Avalonia **12.1.0.2**、Irihi.Ursa + Ursa.Themes.Semi **2.3.2**、ReactiveUI.Avalonia **12.1.9**（ReactiveUI 28）、System.Reactive 7.0.0、DynamicData 9.5.0 |
| GUI 其他 | Microsoft.Extensions.DependencyInjection 10.0.0、System.Security.Cryptography.ProtectedData 10.0.0（DPAPI）、Serilog Sinks Console/File |
| Core | Downloader 4.0.3（并行分块下载/断点续传）、Newtonsoft.Json 13.0.4、Serilog 4.3.0、SharpCompress 1.0.0（压缩包导入）、ValveKeyValue 0.20.0.417、ValvePak 4.0.0.142 |
| Tests | xUnit 2.9.3、Microsoft.NET.Test.Sdk 18.12.0 |
| 包版本治理 | 根目录 `Directory.Packages.props` 集中包版本管理（CPM） |
| 发布形态 | win-x64 自包含单文件 `FireAxeNext.exe`（ReadyToRun、partial 裁剪，压缩包名 `FireAxe-Next-<版本>-win-x64.zip`，见 §3.3） |

注意：Avalonia 12 / Ursa 2 是 2026-12-09 刚升的。任何「Avalonia 11.3 时代」的 API 结论（包括本文档旧版）引用前先核对当前版本；新依赖 API 一律对**已发布包**核实（§5.6）。

### 1.3 当前 HEAD 与最近提交

本次交接基于 `main` 的 `v0.8.4` 标签。用 `git rev-parse HEAD` 和 `git rev-parse "v0.8.4^{commit}"` 核对当前检出与发布提交。

最近提交（新→旧，细节见 §4）：

| 提交或标签 | 内容 |
|---|---|
| `v0.8.4` | 应用内结果通知、永久删除撤销、可取消的更新检查、设置修复和主菜单图标。新增 49 项测试 |
| `v0.8.2` | 工坊依赖、手动更新去重、递归开关与撤销、属性面板和设置提示。新增 45 项 Core 测试 |
| `af4b043`（`v0.8.1`） | 合入上游 README 更新。该版本保护存档和设置文件，处理保存失败并在推送异常时恢复链接，新增 13 项回归测试 |
| `f71f6da`（本地 `tag: v0.8.0`） | 更新交接文档与 CHANGELOG |
| `c889d6f` | CI / pre-release / release 工作流将单文件发布产物重命名为 `FireAxeNext.exe` 并同步双语文档与单测 |
| `59abae0` | 全仓对外品牌统一为 `FireAxe Next`（主窗口标题与顶栏、双语 resx、程序集 `Product`/`AssemblyTitle`、HTTP `User-Agent`、日志与崩溃报告器、Release 标题与 `FireAxe-Next-*.zip` 包名）并替换 7 帧透明圆角 Fluent 新图标 `AppLogo.ico` |
| `9ffacb0` | 根治 CI 高并发测试偶发失败：`WorkshopDetailsBatcher.DeferFlush()` 引用计数作用域确定性合批 + `VpkArchiveCache.AccessObserved` 按测试目录隔离计数（16 线程 × 30 轮零失败） |
| `2487d14` | 批次 5：启用 `Directory.Packages.props`（CPM），压缩包解压下沉至 Core `ArchiveVpkExtractor`（防 Zip Bomb 配额与路径/ADS 消毒），DPAPI 状态机抽离至 Core `ProtectedSecretStore` + 20 项单测 |
| `c24eb20` | 批次 4：发布与新用户引导、无障碍与快捷键、日志与排障入口、浅色主题 WCAG AA 对比度、CI 发布干跑与 `release.yml`、升至 `0.8.0` |
| `333a03f` | 批次 3：性能与大库体感优化（工坊检查分块攒批、共享 VPK 缓存、后台防抖保存、图片与下载并发收口） |
| `4ef2593` | 批次 2：可靠性加固（反序列化白名单、Push 坏文件防护与逐项报错、工坊转本地回滚、代理重启横幅） |
| `d2f60af` | 批次 1：更新检查/仓库链接切回本仓 + SemVer + Pre-release 开关、About 上游双语署名、原子写与损坏/有损备份隔离、路径穿越拦截、`ConfirmDanger` 默认 `No`、只读说明与英文路径拼写修正 |
| `a783c6a` | UI 与动画全量打磨：全站 16/10-12/8 三级圆角统一与菜单对称内缩、属性与工坊分段大圆角动作组、面板 220ms 合成微上浮落定（含连按防抖）、预览图固定槽位防跳动与无假「?」统一显影、浏览框专属无闪烁双程过渡拖放遮罩、内嵌防跳动搜索框、全部残留 Transparent 底色清零及二级窗口 ListFrame/虚拟化修复 |
| `032f9dc` | 修复 9 项问题（工坊转本地回切调度器、定位同步清状态并滚动、热键与输入焦点隔离、代理密码掩码草稿、HEAD 探测走代理、合集/查找器补传 Steam API Key、正则忽略大小写、最小化保最大化、泄漏与透明图标按钮闪烁）+ 4 项 Core 回归测试 |
| `9075767` | 新增 `.github/workflows/ci.yml`（push/PR 自动构建与测试）；此前清理死资源/旧 `publish*.py` 脚本、`.gitignore` 放行 `app.manifest`、更新 READMEs/CHANGELOG |
| `ecde97f` | 属性面板淡入改渲染线程合成；弹窗按钮圆角统一 8、中间按钮白字 |
| `6b3a8b1` | exe 瘦身：partial 裁剪 + 关 composite R2R（184.75→90.41 MB） |
| `907529b` | 全界面 hover 闪烁修复；属性面板动画子开关 |
| `92220c7` | 菜单 hover 闪烁、面板淡入、key 掩码长度、设置溢出修复 |
| `b59ca4e` | 界面动画批 2：忙碌呼吸点 + 各处淡入 |
| `8318176` | 资源管理器 hover 背景闪烁修复（画刷不透明度过冲） |
| `5385a4f` | Steam API key 掩码输入；解密失败保密文；代理密码 DPAPI |
| `94a3f01` | 界面动画批 1 + 「界面动画」总开关 |
| `31a90a9` | #52 弹窗/管理工具可读性改版；四对话框标题重叠修复 |
| `694043c` / `0285ff7` | #52 已忽略更新管理工具 / 工坊更新汇总弹窗 |
| `a702d97` | 刷新后选区与可见节点取交集（选区残留修复） |
| `659850f` / `e8dbca2` / `9eb144f` | 选区轮廓凹角补片 / 外框圆角 16 / 相邻感知逐角圆角 |

---

## 2. 架构与工作原理

### 2.1 解决方案结构

`FireAxe.sln` 含 **3 个项目**（旧文档说两个，已过期）：

| 项目 | 作用 | 备注 |
|---|---|---|
| `FireAxe.Core/` | 纯逻辑核心，无 UI 依赖。平铺 96 个 `.cs` 文件 | 最大文件 `AddonRoot.cs`、`AddonNode.cs`、`WorkshopVpkAddon.cs`；含 `ArchiveVpkExtractor.cs`、`ProtectedSecretStore.cs`、`VpkArchiveCache.cs`、`WorkshopDetailsBatcher.cs` |
| `FireAxe.GUI/` | Avalonia 桌面 UI，MVVM（ReactiveUI） | 顶层约 25 文件 + 子目录（下） |
| `FireAxe.Core.Tests/` | xUnit 测试，含 31 项通知队列、9 项删除和 6 项应用更新会话测试（共 295 项） | Core 对它 `InternalsVisibleTo`，测试工程链接纯 C# 的 `ResultNoticeQueue.cs` 和 `AppUpdateSession.cs`，不引用 GUI 程序集 |

GUI 子目录：`ViewModels/`（约 46 文件，`AddonNodeExplorerViewModel.cs`、`MainWindowViewModel.cs` 最大）、`Views/`（约 99 文件，含 `Motion.cs` 动画、`VirtualizingTilePanel.cs` 瓷砖虚拟化、`CommonMessageBoxes.cs` 全部对话框入口、`DialogAnimation.cs`）、`Assets/`（`CommonResources.axaml` 设计令牌、`Icons.axaml`、图标）、`Resources/`（双语 resx）、`ValueConverters/`、`DataTemplates/`（`ViewLocator.cs`）、`MarkupExtensions/`、`ExportedAssets/`（内嵌资源，勿改回旁置文件）。

启动入口：`FireAxe.GUI/Program.cs` → `App.axaml.cs`（DI 装配 + 单实例锁）。设置在 `FireAxe.GUI/AppSettings.cs`。

### 2.2 领域模型（改逻辑必读）

根类型 `FireAxe.Core/AddonRoot.cs`。类层次：

```
AddonNode  (抽象基类，AddonNode.cs)
 ├─ AddonGroup          → 组，即目录，可嵌套（对应磁盘文件夹）
 ├─ VpkAddon            → 抽象，带 .vpk 文件的模组
 │    ├─ LocalVpkAddon      → 本地 VPK 文件
 │    └─ WorkshopVpkAddon   → 创意工坊模组（按 PublishedFileId 下载）
 └─ RefAddonNode        → 引用模组（指向另一个模组）
```

关键点：

- 每个 `AddonNode` 有 `IsEnabled`、`Priority`（自身优先级）、`Tags`、`DependentAddonIds`、`Problems`、`Id`（GUID）。`Id` 有公开 setter 且会重新注册——重建节点可接管旧 GUID，依赖/引用因此存活（#48 工坊转本地即靠此）。
- **层级即文件系统**：组名 = 磁盘目录名；`FullFilePath` 由组链拼出。改名/移动节点同步改磁盘。启动时树以 `.addonroot` 存档为准，纯磁盘手术不会转换节点类型。
- **全局优先级** `PriorityInHierarchy` = 自身 + 全部祖先组优先级之和；冲突时游戏加载更高优先级同名文件。
- 容器逻辑统一在 `AddonNodeContainerService.cs`（唯一命名、按名/路径查找、移动通知）。注意 `AddonGroup` 无公开 `Nodes` 属性（那是 `IAddonNodeContainer` 显式实现），公开子集合是基类 `AddonNode.Children`；`AddonRoot.Nodes` 是公开的。
- 删除语义三档。普通删除（Delete）确认后立即移除节点并将文件送往 Windows 回收站，成功通知无撤销。永久删除（Shift+Delete）单独确认后先隐藏，警告通知提供 8 秒撤销。到期或关闭通知后才永久删除。缺失文件清理保留撤销，到期用 `DestroyAsync()` 仅移除节点。详见 §6.1。

### 2.3 磁盘布局与持久化

- **工坊模组**在磁盘上是目录 `<Name>.workshop/`，内含 `.workshop` 元文件（`PublishedFileId`、`TimeUpdated`、`CurrentFile`）、当前 VPK 及可能的冗余旧 VPK/下载临时文件。
- **本地模组**是裸文件 `<Name>.vpk`；同名关联预览图可放在旁边。
- **仓库目录**（用户选的模组库目录）里生成：`.addonroot`（主存档）、`.addonrootversion`、`.addonrootdir/caches|backups`。
- 存档：每节点类对应 `*Save` 纯数据类，Newtonsoft `TypeNameHandling.Auto` 多态 JSON；入口 `AddonRoot.CreateSave()/LoadSave()/Serialize()/Deserialize()`。**新增字段必须向后兼容**（旧存档缺字段要能读，参考既有 `*Save` 里的迁移写法；#52 的忽略版本字段即 nullable 新字段的范例）。
- **应用数据**：`Documents/FireAxe/`（品牌升级后特意保留原目录名以确保老用户平滑继承设置与日志）；设置 `Documents/FireAxe/Settings.json`；日志 `Documents/FireAxe/Logs/Log.txt`（Serilog 按日滚动、单文件 10 MB 上限、保留 7 份）。日志不记 key、不记带 key 的 URL。
- 设置中的秘密（Steam API key、代理密码）以 `dpapi:` 前缀密文存 `Settings.json`，见 §5.3。

### 2.4 核心工作流

**工坊手动更新**　属性面板、批量更新、已忽略更新窗口统一调用 `WorkshopVpkAddon.UpdateIfNeededAsync()`。同一节点、同一工坊 ID 共享正在运行的检查和下载任务。只有先前仅检查并标记缺件或更新时，用户请求才会触发后续下载。已尝试传输的任务即使取消或失败，也不会因之前的点击重启。更新要求远端时间戳更新或本地文件缺失；显式 `CheckDownloadAsync(forceDownload: true)` 仍支持同版重下。用户可选的「自动重新下载」定时重试策略独立生效。

**工坊依赖**　确认剪贴板链接、填写 ID 或链接、属性面板「检查工坊依赖」均调用 `WorkshopReview`。普通项目没有声明依赖时沿用单项添加流程，合集仍走原窗口。用户确认后，`WorkshopDependencyPlan` 在全库按工坊 ID 复用节点，仅将新增节点放入可选新组。已有节点保留位置和启用状态。可向主项目追加所选节点的 GUID，保留原有依赖。补下缺失文件时，扫描器复核磁盘元数据，无需升级已安装版本。启动、全库检查、导入与推送不触发依赖解析。

1. **打开与退出**　`MainWindowViewModel` 先在候选 `AddonRoot` 中读档，加载与必要备份均成功后才切换。遇到有损修正或高版本存档，必须保留原始文件副本。复用相同内容的备份也视为成功。设置读取或必要备份失败时，该会话禁止写入 `Settings.json`。切换、关闭、退出与重启通过 `PrepareToLeaveAsync` 等待推送和后台保存，保存失败可重试、取消或明确放弃。默认取消。
2. **导入**：本地 VPK 放进目录后 Import 生成 `LocalVpkAddon`；工坊填 item id/链接生成 `WorkshopVpkAddon` 并下载；拖拽 `.vpk`/压缩包到主窗口浏览器区亦可（压缩包每包建同名目录、剥单层顶层文件夹、条目路径消毒防穿越）。从 Bandizip 等软件直接拖出的虚拟文件不支持（Hadwin 已接受以拖压缩包覆盖，勿再提原生 OLE 方案）。
3. **下载**：`DownloadService.cs` 封装 Downloader，并行分块、断点续传、默认 `4` 并发下载 × `4` 分块预算、延后并复用 HEAD、进度/速度上报与终态不可逆取消收口。
4. **组织与启用**　普通开关沿用原有行为。右键递归启用或禁用分为「仅操作分组」和「全部项目」。`RecursiveEnableChange` 对嵌套选择去重，遇到「唯一 / 随机唯一」按整组切换并保留内部选择。「仅操作分组」跳过会联动模组的「全部」策略开关。资源管理器右下角的通知提供 8 秒单次撤销，后续有改动的递归操作会替换前一条。通知在状态栏上方滑入淡显（200 ms）、滑出淡隐（150 ms），跟随「界面动画」总开关。按节点 GUID、对象、直接父组、启用变更次数和策略核对，跳过不安全的还原。撤销记录不进入存档，切库时释放。
5. **Push**　`AddonRoot.Push()` 先读 `addonlist.txt` 并计算计划，将旧链接临时改名到同目录的 `.tmp`，再创建新链接并原子替换列表。单项失败且有其他项成功时保留成功项。全部创建失败或列表替换失败时撤回新链接、恢复旧链接。零项计划仍正常取消推送。恢复失败时检查日志中的原路径与暂存路径，勿直接清理暂存链接。进程被强制终止时没有跨进程自动恢复。
6. **检查（Check）只读**：`AddonRoot.Check()` 对每节点跑 `OnCheck`/`OnPostCheck` 产出 `AddonProblem`。**Check 本身不下载任何文件**：缺文件标「需要下载」、仅有新版本标「存在更新」、详情拿不到标「无法获取详情」；下载由用户手动触发（或默认关闭的「检查时自动下载」设置）。预览图只在本地缓存缺失时拉取。VPK 冲突检测 `AddonConflictUtils.cs` 按全局优先级分组找同名文件冲突，条目清单有缓存（路径+修改时间+大小）。架构 Part B 已把 Check/Import/冲突/工坊检查拆成 scan/apply 两段（`WorkshopCheckScanner.cs`、`ImportScanner.cs` 等），改检查逻辑先看对应 Scanner 与其测试。

---

## 3. 构建、测试、发布与 CI

### 3.1 本地构建

```bash
dotnet build FireAxe.sln                 # 全解决方案
dotnet build FireAxe.GUI/FireAxe.GUI.csproj -c Release   # 只 GUI，更快
dotnet run --project FireAxe.GUI
```

- 需要 .NET 10 SDK。Windows 上构建前确认无 `FireAxe.exe` / `FireAxeNext.exe` 残留进程锁文件（`MSB3026/MSB3021`）；后台启动测试后回收进程。
- Linux 上也能编译 GUI Release（查编译/XAML 错误），但 Windows 视觉/运行/DPAPI 真路径只能真机验。Linux 交叉发布时图标是 Git LFS 指针，需 `-p:ApplicationIcon=` 覆盖（约 17 KB 体积偏差）。
- 已知无害警告：`CA1416`（DPAPI Windows-only 调用，应用本就 Windows-only 且有异常守卫）、`RXUIBIND002`。`NU1903`（Tmds.DBus.Protocol）是 Linux 传递依赖问题，Avalonia 升级后状态未复核，勿凭旧结论断言。

### 3.2 测试

```bash
dotnet test FireAxe.Core.Tests --configuration Release
```

- Core.Tests（xUnit）覆盖 Steam 方言矩阵与批量请求、scan/apply、存档往返与反序列化白名单、原子写与损坏备份隔离、Push 与回滚、共享 VPK 缓存、`ArchiveVpkExtractor` 防 Zip Bomb 与路径消毒、`ProtectedSecretStore`、发布就绪（双语 resx 键同步、WCAG AA 对比度、`Directory.Build.props` 单组守护、品牌与工作流一致性）、工坊依赖、更新请求去重、递归操作与撤销、结果通知、删除队列和应用更新检查（`v0.8.4` 共 **295 项**）。
- **v0.8.0 历史验证**：在 Windows 本机 `.NET 10 SDK` 与 GitHub Actions `windows-latest` 下均可直接全量跑通（`188/188` 通过，且通过 16 线程 × 30 轮高并发压测）；若在受限云端/Linux VM 上遇 testhost 挂起，需明说并靠 CI 验证，**禁止声称本地测试通过而实际没跑**。
- 写测试时对着代码现状写；改不可见重构要加回归测试。

### 3.3 发布与 exe 瘦身现状（`6b3a8b1`）

发布命令（CI 同款）：

```bash
dotnet publish FireAxe.GUI -c Release -r win-x64 --self-contained true \
  -p:PublishReadyToRun=true -p:PublishSingleFile=true -o publish/win-x64
```

只改了 `FireAxe.GUI.csproj` 的条件属性（日常 Debug/Release 构建不受影响）：

- 单文件时：`IncludeNativeLibrariesForSelfExtract=true`、`PublishReadyToRunComposite=false`；另有 Target 在打包前剥离 `.pdb`（新版 Skia/HarfBuzz 原生包带 PDB，`DebugType=none` 挡不住、单文件又不收符号，不剥会散落在 exe 旁）。
- 单文件 + 自包含时：`PublishTrimmed=true`、`TrimMode=partial`、`TrimmerSingleWarn=false`、`SatelliteResourceLanguages=en;zh-Hans`。`BuiltInComInteropSupport` 保持 true（保无障碍/剪贴板/拖拽）。
- 实测（本地交叉发布口径）：exe **184.75 → 90.41 MB（−51%）**，zip **74.06 → 38.31 MB（−48%）**。Hadwin 真机冒烟已报正常（2026-12-10，日志无裁剪相关崩溃）。
- **trim 警告（IL2026/IL2057/IL2072 等）是预期内的**：Newtonsoft 反射序列化、反射绑定、ViewLocator 等在 partial 模式下所在程序集未被裁，风险低；但这正是发布版要真机冒烟（冷启动、绑定更新、主题/语言、设置保存、对话框、剪贴板、DPAPI、下载、拖拽、Push）的原因。无 IL2104。
- 未采用：单文件压缩（只减落盘、zip 几乎不变，还付启动解压代价）；NativeAOT（Newtonsoft 硬阻断，需先迁 System.Text.Json 源生成）；框架依赖版（要用户装 .NET 10）。冷启动因关 composite 理论上多几十到一两百毫秒现编译，未真机量化，裁剪减负可能抵消。

### 3.4 CI / pre-release / release 工作流

仓库当前有 **3 个工作流**（单文件 `dotnet publish` 产出 `FireAxe.exe` 后均在打包前重命名为 `FireAxeNext.exe`，压缩包统一命名为 `FireAxe-Next-<版本>-win-x64.zip`）：

- `.github/workflows/ci.yml`：`push` 到 `main` 与 `pull_request` 自动触发，windows-latest 单 job：checkout（LFS）→ setup-dotnet 10.0.x → `dotnet build FireAxe.sln --configuration Release` → `dotnet test FireAxe.Core.Tests --configuration Release` → `win-x64` 单文件裁剪发布干跑、重命名为 `FireAxeNext.exe` 与无 `.pdb` 泄漏校验。
- `.github/workflows/pre-release.yml`：`workflow_dispatch` 手动触发，windows-latest 单 job：checkout（LFS）→ setup-dotnet 10.0.x → 读 `Directory.Build.props` 版本拼 tag `v<版本>-pre.<run_number>` → 测试 → `win-x64` 单文件发布并重命名为 `FireAxeNext.exe`（校验无 `.pdb`）→ `FireAxe-Next-<版本>-win-x64.zip` + `.sha256` 校验文件 → 创建标题为 `FireAxe Next v<版本>-pre.<n> (test build)` 的 prerelease。
- `.github/workflows/release.yml`：推送 `v[0-9]+.[0-9]+.[0-9]+` 正式标签触发，校验标签与 `Directory.Build.props` 一致 → 测试 → `win-x64` 单文件发布并重命名为 `FireAxeNext.exe`（校验无 `.pdb`）→ `FireAxe-Next-<版本>-win-x64.zip` + `.sha256` 校验文件 → 创建标题为 `FireAxe Next v<版本>` 的正式 GitHub Release。

- **经 API/连接器不能创建或修改 `.github/workflows/` 下文件**（403，见 §5.7）；只能给 Hadwin 可粘贴内容走网页 UI，或经他授权用他的 Chrome 操作。删除工作流文件 API 却能成功——删前务必警告。
- 推送后按提交 SHA 检查 `push` 事件下的 CI 与 Release，核对正式发布页上的压缩包和校验文件。可用 GitHub 连接器或 `gh run list` / `gh release view`。

---

## 4. 近期已落地工作（2026-12-05 → 12-14）

更早的（pre.6–pre.20：列表虚拟化、单文件发布、检查只读化、Steam API Key + DPAPI + 测试门、拖拽/压缩包导入等）见 git 历史与旧版要点已并入 §2/§5，此处不重复。

### 4.1 功能与修复

#### v0.8.4（2026-12-15）

- 常规结果通过通知或状态栏展示，支持查看导入明细、打开导出目录、重试部分失败操作。慢速应用更新检查可取消。保存受阻、回滚异常及下载决策仍单独处理。
- 普通删除立即移入回收站，永久删除提供 8 秒撤销，关闭通知会执行删除。切库、关闭选择窗口和退出的处理见 §6.1。
- 修复英文设置标签重叠与问号提示闪烁，为四个主菜单的 28 个命令添加图标。

#### v0.8.2（2026-12-14）

- 工坊依赖检查支持选择分包、可选分组、追加依赖和复用已有项目。手动更新入口共享任务，防止排队或下载中再次点击导致同一文件重下。工坊请求、限制与凭据处理见 §2.4 和 §5.2。
- 递归操作可只切换分组或包含模组，右下角通知支持 8 秒内撤销最近一次更改。具体策略和撤销保护见 §2.4。
- 属性面板的 9 个分段操作按钮（`GroupedAction`）使用 18 px 图标、图文左对齐，4 个辅助按钮（`PropertyAction`）使用 16 px 图标、图文居中。`App.axaml` 的共用模板从按钮 `Tag` 读取几何图形，`Content` 保留本地化文字。检查工坊依赖、添加依赖共用 `icon_dependency_branch`，分别叠加放大镜、加号。名称与启用开关左对齐，仅名称编辑器使用 `NameEditor` 样式。已核对编译后图标资源与 13 个按钮的映射。
- 设置窗口的显示模组来源徽章、显示分组计数、瓷砖视图虚拟化、Steam API 密钥、文件备份和进程文件自定义共用 `SettingsHelpLabel`。文件备份的问号在开关标签旁，进程文件自定义的问号在分组标题旁。问号悬停 300 ms 或键盘聚焦后显示中英文说明，淡入淡出跟随界面动画。密钥申请链接保留在表单中。已离线检查六项的中英文资源与标签绑定。

#### v0.8.1（2026-12-14）

- 加载或备份失败时保留当前库并保护原文件。保存失败可重试、取消或放弃更改。推送失败时回滚链接并报告部分成功与恢复结果。新增 13 项回归测试，Core 共 201 项。

#### 早期版本

- **#48 工坊转本地**：作者删帖但本地 VPK 还能用的模组，可原地转 `LocalVpkAddon`（同组重建节点、接管旧 GUID、移 VPK、复制预览图为同名关联图、回收 `.workshop` 目录、存档保留 `FormerPublishedFileId` 并在属性面板显示「原项目ID」可复制行）。入口：属性面板按钮、右键「更多」批量转换、问题提示。**不要**把预览图塞进 VPK 做 `addonimage.jpg`（Hadwin 明确拒绝）。
- **#39 来源徽章 + 分组计数**：工坊模组显示官方 Steam 图标（本地无徽章、引用跟随目标），瓷砖内右下 16px、网格在右侧状态区；分组计数为递归 `(启用/总数)`。两个设置开关：徽章默认开、计数默认关。
- **#4 集合链接**：集合链接曾被误下为假 VPK。定案 A+B：拒绝并打问题标记 + 单项入口自动路由集合流程。判定只认权威信号：`file_type==2`，或 file_url 在 `images.steamusercontent.com` 且文件名非 `.vpk`（含空）。**`num_children` 不能用**（也计普通模组依赖）。集合检测测试样本用 `549542901`，不要用 Hadwin 自己的集合。
- **#46+#44 Push 反馈**：成功弹窗显示文件数+总大小，设置「显示推送成功提示」默认开。
- **#52 工坊更新汇总 + 已忽略管理**：仅目录打开首检/手动检查全部后弹窗（前 10 + 总数，[全部更新][稍后][忽略此版本]，Esc/关闭=稍后、默认焦点稍后）；忽略按 `TimeUpdated` 版本持久化、标记保留、新版本再提示；工具菜单「已忽略的工坊更新」非模态管理窗（多选取消忽略/立即更新/定位/开工坊页）。可读性改版 `31a90a9` 已落地，视觉检查待确认（§6）。
- **框选**：空白拖拽框选（4px 阈值、Ctrl/Shift 并集、Esc 恢复、单选模式禁用、触摸/笔忽略）；瓷砖虚拟化视图按均匀格几何可选未实现项+边缘自动滚动，网格只选滚入视口的行（已接受的限制）。
- **选区轮廓**：hover/选中背景圆角 15（与卡片 12 同心）、相邻感知逐角圆角、凹角补片层、资源管理器/属性面板外框圆角 16、选区残留修复（刷新/搜索后与可见节点取交集）。
- **永久删除**与分组预览文件夹徽章；启用状态图标颜色（绿/橙/灰语义色）。
- **addoninfo 容错解析**：警告日志带 VPK 路径并区分恢复/彻底失败。

### 4.2 性能、架构、外观

- **老机器性能三步**：八阶段 `[Perf]` 启动计时日志 → 延后初始 Check（首帧先出）→ addoninfo 缓存、图片后台解码、缩略图磁盘缓存。Hadwin 实测变快。**性能模式开关已取消，勿再提**（几乎无可关特效）。
- **架构**：Part A 建 `FireAxe.Core.Tests`（期间修了 `AddonRoot.DisposeAsync` 只释放首个顶层节点的 bug）；Part B B0–B3 把 CheckFiles/Import/冲突/工坊检查拆 scan/apply。
- **外观**：字阶、颜色令牌清理、Ursa 引入（二次窗口/对话框统一，旧对话框包已删；删除确认 Yes 红/No 蓝仅限模组/永久删除）、设置窗 Ursa Form、瓷砖解码降宽 + 自研虚拟化面板（设置里有旧 WrapPanel 回退开关）。窗口保持普通窗口；Toast/Form 只在有用处试点。
- **Avalonia 12 升级**（2026-12-09）：Avalonia 12.1.6 + Semi 12.1.0.2 + Ursa 2.3.2 + ReactiveUI.Avalonia 12.1.9。拖放改 DataTransfer、Watermark→PlaceholderText、ReactiveUI 28 适配（`RxVoid`、`MultipleDisposable` 等，见 `GlobalUsings.cs`）。Fluent2 是 Semi 替代品而非叠加，Hadwin 未选，勿擅自换主题。

### 4.3 动画与闪烁（2026-12-10）

- 批 1（`94a3f01`）：选中/hover 背景、启用图标、按钮 hover、弹窗「落定」动画（入 190ms 淡入+0.98→1 缩放、出 130ms），「界面动画」总开关默认开、关则全停（含既有过渡）、实时生效。
- 批 2（`b59ca4e`）：统一忙碌呼吸点（关动画时静止）、状态栏/工具栏/属性面板/页签/搜索面板/移动条淡入、瓷砖↔网格淡入。列表行不淡入（防回收串状态）；框选时禁用背景过渡（防拖尾与凹角补片错位）。
- 闪烁三连修（`8318176`/`92220c7`/`907529b`）：根因与修法见 §5.4。属性面板动画另有子开关（默认开，总关时置灰）；面板淡入 `ecde97f` 改渲染线程合成动画治卡顿，待复测。
- **品牌全面升级与新图标发版（2026-12-11，`59abae0` + `c889d6f`，`v0.8.0`）**：全仓对外品牌、主窗口标题与顶栏、双语 resx、程序集 `Product`/`AssemblyTitle`、HTTP `User-Agent`（`FireAxe-Next/<版本>`）、日志与崩溃报告器统一升级为 `FireAxe Next`（保留开发工程 `AssemblyName=FireAxe` 与配置目录 `Documents/FireAxe` 无缝兼容）；替换 7 帧（16–256px）透明圆角 Fluent 立体玻璃风图标 `AppLogo.ico`（LFS 托管）；三个工作流在单文件发布后统一重命名为 `FireAxeNext.exe`，Release 标题与发行包统一为 `FireAxe Next v<版本>` 与 `FireAxe-Next-<版本>-win-x64.zip`。
- **CI 并发测试稳定性加固（2026-12-11，`9ffacb0`）**：`WorkshopDetailsBatcher` 新增 `DeferFlush()` 引用计数作用域（在 `AddonRoot.Check()` 中包裹整轮子节点检查，消除 Windows `15.625ms` 时钟滴答抢占拆批）并将兜底窗口调至 `25ms`；`VpkArchiveCache` 新增锁外无开销内部事件 `AccessObserved` 供并行测试按临时目录前缀隔离计数。
- **批次 5（2026-12-11，`2487d14`）**：`ArchiveVpkExtractor` 下沉至 `FireAxe.Core`（含 `10,000` 条目/`4 GiB` 单文件/`16 GiB` 总量防 Zip Bomb 配额与更严格的 `..`/盘符/ADS 路径穿越拦截），`ProtectedSecretStore` 抽离 DPAPI 状态机与保留密文逻辑至 `FireAxe.Core`，启用根目录 `Directory.Packages.props` 集中包版本管理（CPM），补充 `Batch5ArchitectureTests` 20 项自动化测试。
- **批次 4（2026-12-11，`c24eb20`）**：`WebUriUtils` HTTP/HTTPS 协议白名单与 `CultureLocalizationUtils` 非中英系统语言规范回退；Serilog 单文件 `10 MB` 滚动上限；主菜单/设置/关于「打开日志目录」入口与常见权限/占用/网络异常人话双语解释；浅色主题 `color_success`/`color_warning`/`color_danger` 提升至 WCAG AA；主窗口欢迎引导页、空分组引导卡、搜索无匹配一键清除、游戏路径缺失/无效横幅与 Push 弹窗一键打开设置；纯图标按钮 `ToolTip.Tip`/`AutomationProperties.Name` 与 `Ctrl+O`、`Ctrl+,`、`Enter`、`Alt+Left`、`Shift+Delete` 快捷键；CI 单文件发布干跑、`.sha256` 校验文件与 `release.yml`；版本升至 `0.8.0` 与双语 README/CHANGELOG 收口。
- **批次 3（2026-12-11，`333a03f`）**：Steam 详情 50 项批量请求 + `WorkshopDetailsBatcher` 同帧攒批 + 压缩/连接池/429 区分不熔断 Key/流式 64 KB 页面探测；`VpkArchiveCache` 跨检查与冲突扫描共享及单值升级冲突扫描；`ISaveable.CaptureAsyncSaveAction` 后台串行防抖自动保存与未变跳过 + 陈旧 `addoninfo` 清理；删除 `_rawImage`、图片 32 MB 限流与缩略图 1h LRU 节流；`DownloadService` 默认 `4×4` 预算、延后并复用 HEAD、`AtomicWriteAllText` 进度与终态不可逆取消收口（全解决方案 Release 构建与 Core 单测全量 150/150 通过）。
- **批次 2（2026-12-11，`4ef2593`）**：`.addonroot` 严格 `ISerializationBinder` 类型白名单；Push 前先解析 `addonlist.txt`（损坏即隔离并中止防丢手工条目）+ 逐项捕获失败明细 + 原子写；工坊转本地失败逆序回滚；`DestroyWithFileAsync` 删盘失败如实上抛；下载 VPK 校验 `file_size` 与目录头通过后再更新 `.workshop` meta；`async void` `finally` 状态复位与先写新备份再淘汰旧备份；Web 代理修改显示警告横幅与安全释放 `AppMutex` 后一键重启（Core 单测全量 141/141 通过）。
- **批次 1（2026-12-11，`d2f60af`）**：更新检查、Releases 与仓库链接切换至 `HadwinOFE/Fireaxe-Next`（SemVer 2.0 解析比较，设置新增「检查预发布版更新」开关默认关，About 窗保留 `ktxiaok/FireAxe` 双语上游署名）；新增 `FileSystemUtils.AtomicWriteAllText` 覆盖 `.addonroot`/`.addonrootversion`/`addoninfo-cache.json`/`Settings.json`/工坊 meta/备份/导出，配合损坏隔离备份与有损/高版本覆盖前强制备份、持久化相对路径穿越拦截（`CustomImagePath`、`WorkshopVpkMetaInfo.CurrentFile`）、`ConfirmDanger` 默认焦点改 `No`、检查只读说明与英文路径拼写修正（附 27 项单测）。
- 全面打磨（2026-12-11，`a783c6a`）：属性面板升级为渲染线程 `220ms` `+7px` 微上浮落定合成动效（`SlideOffsetY` + 零边距宿主 + 同帧 `IsVisible` 脉冲与 `<90ms` 连按防抖）；属性面板预览图增加 `IsImageLoading` 固定槽位加载显影；浏览区拖放遮罩改同帧代次守卫消抖并支持 `150ms` 双程淡入淡出（受总开关联动 `motion_opacity_150`）；`DialogAnimation` 总开关同时覆盖 `SemiPopupAnimations` 弹出菜单动画；全仓清理残留 `Transparent` 按钮底色并统一全站 16/10-12/8 三级圆角、对称菜单间距与分段大圆角动作组。

### 4.4 秘密存储（2026-12-10，`5385a4f` + `92220c7`）

定案与实现见 §5.3。掩码格式 Hadwin 纠正过：**不用字面省略号**，首尾各 2 字符 + 星号填满真实长度（32 位 key 显示 28 个星号），输入框已加宽。

---

## 5. 关键坑（根因 + 正确做法）

### 5.1 构建配置

- **MSBuild 属性先核对目标框架支持**：`IncludeSymbolsInSingleFile` 在 .NET 5+ 不支持（NETSDK1142），凭旧记忆添加直接打挂 publish。单文件防 PDB：`IncludeNativeLibrariesForSelfExtract` + 条件 `DebugType=none`/`DebugSymbols=false` + csproj 里的 PDB 剥离 Target。
- **`Directory.Build.props` 只能有恰好一个 PropertyGroup**：工作流 PowerShell `$props.Project.PropertyGroup.Version` 读版本，第二个组使其变数组、产出带尾随空格的非法 tag。条件设置写在该唯一组内元素自身上。**改任何配置文件结构前，先查所有解析它的消费者。**
- 升版时同步 `FireAxe.Core.Tests/Batch4ReleaseReadinessTests.cs` 中的版本字符串与 `AppVersion` 断言、`CHANGELOG.md`、双语 README 及本文档。
- **`.gitignore` 的 `*.manifest`**（VS 模板）曾把 `FireAxe.GUI/app.manifest` 挡在仓库外：本地过、CI 报 CS1926。文件本地有、CI 说缺失，先查忽略规则。
- **`ReadOnlyObservableCollection<T>.CollectionChanged` 是 protected**，直接订阅 CS0112；经 `((INotifyCollectionChanged)collection).CollectionChanged` 订阅，Rx FromEventPattern 的 add/remove 里同样 cast。
- **Git LFS 指针**：`*.ico/*.png/*.asset` 等是 LFS；非完整克隆里它们只是约 130 字节指针文本，会报图标格式错误（CS7065）。本地构建报此类错先查是不是指针文件。
- **残留进程锁 exe**：见 §3.1。

### 5.2 Steam API

- **双言字段**：旧 `ISteamRemoteStorage/GetPublishedFileDetails` 返回 `consumer_app_id`；带 key 的 `IPublishedFileService/GetDetails` 返回 `consumer_appid`（少一划线），下载 URL 可能在 `url` 而非 `file_url`。解析器必须两种都认——只认旧名曾使约 250 项全判 invalid（pre.12 回归，直接催生 §7 的调查规矩）。Core 测试含方言矩阵，改解析先跑它。
- **「接口说不存在」不是事实**：旧接口对固定一批物品恒返回 result 9。须第二信源交叉验证（带 key 接口或工坊页面存在性）；拿不到详情要打「无法获取详情」标记，不许静默无反应。
- **坏 key 熔断**：Steam Web API key 是 32 位十六进制；坏 key 收到 HTML 拒绝页。key 须先在设置里「测试密钥」通过（探针物品 `2121557118`），检查只用 `EffectiveSteamApiKey`；被拒 key 按哈希进程内熔断。改这条链路前先理解测试门，勿绕过。
- **读操作禁止副作用**：Check 曾静默下载整包 VPK、每检重拉预览图跑满带宽。下载必须显式触发；WeakReference 缓存不能当数据源，检查取新鲜数据、失败才回退缓存；复用缓存任务前先判 `IsCompleted`，否则强制下载标志会被吞。
- 集合判定与测试样本见 §4.1 #4。
- **依赖查询**　`WorkshopDependencies.ResolveAsync` 按层去重，最多 5 层、含主项 100 项。仅专用查询传 `includechildren=true`，用 `sortorder` 排序。缺少可信子项信息时读取英文工坊页的 `RequiredItems` 区域，限 512 KiB、并发 3，与 64 KiB 存在性探测分开。截断、不可用或页面无法识别时提示用户核对。密钥测试和带 Key 详情请求逐次设置 `x-webapi-key`，`SteamRequestHandler` 对此类请求限定 Steam API 主机并通过禁用重定向的通道发送。

### 5.3 DPAPI / 秘密

- 定案：Steam API key 继续 **DPAPI CurrentUser**（`dpapi:` 前缀密文存 `Settings.json`），不加口令/Hello——key 低-中敏感（不能登录/交易，泄露主要是配额与归责，可撤销重发）。DPAPI 防翻文件、分享/同步泄露、其他非管理员用户、离线拆盘；**防不了同用户恶意程序与管理员**，同边界方案（Credential Manager 等）收益为零。app entropy 收益边际，勿加。
- 实现红线（都曾是真 bug）：①解密失败**保留密文原文** + 提示重输，绝不静默清零再自动保存覆盖（同步场景会永久丢 key）；只有用户显式替换/清除才丢弃密文。②设置 UI 不得明文展示 key：掩码背景不可选中/复制，点击才从零输入，Esc 取消，空草稿保留原 key，有「清除密钥」按钮；测试先提交草稿，保证测的与记哈希的是同一把。③代理密码同等 DPAPI 加密、旧明文自动迁移、解密失败同样保密文。
- 任何密码/key/ID 不进聊天、不进文件、不进日志。

### 5.4 BrushTransition 闪烁（动画相关必读）

两个叠加根因，改任何 hover/选中/按钮背景过渡前先想清楚：

1. Semi 填充画刷把不透明度放在 `Brush.Opacity` 上（颜色不透明）；`BrushTransition` 把颜色 alpha 与画刷 Opacity 分别插值，有效 alpha 中途过冲数倍 → hover 闪一下再落回。
2. `Transparent` 本身是**白色**（alpha 0 的白）；从它过渡到深色面，中途合成出亮斑（暗色主题最明显）。

修法（已全界面落地）：用「alpha 写进颜色、Opacity=1」的等效令牌（如 `color_item_hover`/`color_item_pressed`、覆盖 Semi `ButtonDefault*Background` 键）；静息态用同 RGB、alpha=0 的令牌（如 `color_surface_3_transparent`），使过渡只插值单一 alpha 通道、单调变化。新增带过渡的表面时审计静息背景，勿只修被报的那一处。另：按钮前景色过渡会把「命令未解析的禁用灰→蓝」动画出来（面板蓝字灰→蓝即此），前景不要加过渡。

### 5.5 Avalonia / Semi / Ursa

- **颜色令牌只许 `DynamicResource`**：`StaticResource` 引主题色在切换主题时不刷新；`FindResource` 查不到主题字典里的令牌（启用图标无色即此，改 XAML DynamicResource 修）。
- **`Application.Styles` 加载早于 `Application.Resources`**：Styles 里不能 `StaticResource` 引 CommonResources 令牌（会 not found 甚至启动崩，pre37 教训）；Styles 层圆角/阴影用字面量，颜色用 DynamicResource。
- **Semi 按钮 hover 背景画在内层 `ContentPresenter`**：只给外层 Button 设 CornerRadius 会出现 hover 直角块，presenter 要补同圆角。检查 hover/选中/按下各状态的形状语言是否一致，不只看静息态——Hadwin 对这类不一致极敏感（方角 hover、选区接缝、凹角尖角都是他逐个抓出来的）。
- **Ursa `CustomDialogWindow` 标题叠在内容上**：内容从 y=0 起、窗口 Padding 未绑内容区、DialogOptions 无标题高选项；项目 `CreateDialogContent` 必须自己预留标题高（Margin `(24,56,24,24)`，一处修全部四对话框）。MessageBox 路径无此问题。Ursa 显式 `FormItem` 不会从内层控件复制 Label，标签要写在 FormItem 本身上。
- 阴影过渡类名是 `BoxShadowsTransition`（不是 BoxShadowTransition），写错级联出「No precompiled XAML」；`Button` 没有 `BoxShadow` 属性；控件级 Styles 里嵌套 selector `^` 需完整类型选择器。
- Avalonia 11.3 的 `IStorageItem` 无 `TryGetLocalPath()`（用 `file.Path.LocalPath`）；12 已有 DataTransfer 拖放 API，改拖放按 12 写并核对已发布包。
- 属性面板淡入走渲染线程合成（`Motion.cs`），因为 UI 线程逐帧改 Opacity 会被面板重建吃帧；改动画先读 `Motion.cs` 与开关语义（总开关/子开关/取消恢复全不透明）。
- **Semi 圆角与菜单内缩**：Semi 的 `ComboBox`/`TextBox`/`Expander` 圆角绑定在 `ComboBoxSelectorCornerRadius`、`TextBoxDefaultCornerRadius`、`ExpanderCornerRadius` 等资源键上，且 `MenuFlyoutPadding` 默认 `0, 4`（左右贴边、上下留空），统一圆角与菜单四边等距内缩需在 `App.axaml` 的 `Styles` 与 `Resources` 双层覆盖。
- **合成位移与冒泡 `DragLeave`**：`CompositionVisual.Offset` 包含控件自身 `Margin` 布局偏移，做 `Offset` 合成微位移的宿主控件必须零 `Margin`（边距放外层容器）；`DragDrop.DragLeave` 会从卡片内每个子控件冒泡，拖放遮罩须用同帧代次守卫消抖并走常驻 `Opacity` 过渡以防闪烁。
- **开启 `x:DataType` 时慎用 `<MultiBinding>`**：在开启编译绑定的视图中，`<MultiBinding>` 内部的 `<Binding Path="..."/>` 会退化为反射绑定（触发 `IL2026` 裁剪警告，且跨命名空间绑定可能解析失败导致控件恒显/恒隐，批次 4 空分组引导卡曾踩此坑）；复合可见性或拼接状态一律收敛到 ViewModel 的单个布尔/字符串属性上用编译绑定。

### 5.6 依赖 API 核实

**新依赖/新版本 API 必须对已发布包核实，不能信仓库活文档**（SharpCompress master 文档写 `ArchiveFactory.OpenArchive`，已发布 1.0.0 只有 `Open`，pre.18 CS0117）。包的 nuspec 带构建 commit SHA，该 tag 源码才是真相。Ursa 同理（1.15.1 无 SettingsCard 之类，勿凭印象用不存在的控件）。

### 5.8 并行单元测试与 Windows 时钟粒度

- **进程级静态缓存指标必须按测试作用域隔离**：xUnit 默认跨测试类并行执行，直接断言进程级全局计数器（如 `VpkArchiveCache.CacheMissCount`）会在 CI 多核机器上被其他并发测试污染；应通过按测试独占临时目录前缀过滤的事件（如 `VpkArchiveCache.AccessObserved`）采集。
- **不要在测试里依赖 `<20ms` 定时器窗口做确定性合批**：Windows 默认系统时钟滴答为 `15.625ms`，线程调度偶发抢占即可跨过 `15ms` 攒批窗口导致单批被拆成两批；确定性批处理边界用显式作用域（如 `WorkshopDetailsBatcher.DeferFlush()`），定时器仅作无外层作用域时的兜底。

### 5.7 GitHub 连接器（如经 Muse 连接器操作）

- App 权限固定：metadata 读 + code/issues/PRs 读写，**无 Workflows 权限且用户加不了**；API 改 `.github/workflows/` 返回 403，删除却可以（§3.4）。
- 外层 `{"ok":true}` 只是传输状态，内层结果可能 `isError:true`（在 `result.content[0].text`）；声称写入成功前解析内层并回读比对。
- `search_code` 在本仓库不可靠（多次返回 0/不完整），查代码逐文件直读；枚举受影响文件不要靠它（曾因此误删资源）。
- 推送需用户逐次批准，批准可能超时——超时后先核实是否已落地再重推，勿盲目重复。

---

## 6. 待验证 / 未决 / 已放弃

### 6.1 当前发布后跟进事项

- 设置窗口的 Ursa 表单在水平 StackPanel 中测量标签。限定标签最大宽度 210 DIP 并让文字换行，给 220 DIP 列内的问号和右侧控件留出间距。窗口最小尺寸为 520 × 360 DIP。六处问号共用窗口内浮层，浮层宿主和装饰图标均不参与鼠标命中测试。实机复测英文长标签、边缘悬停和窗口缩放。

- 2026-12-15 「已是最新版」、应用更新检查失败、完全推送成功和递归启用、禁用共用 `ResultNoticeHost`。沿用推送成功提示开关。推送部分失败、回滚异常、保存受阻和发现新版后的下载或忽略决策保留原路径。主窗口和模组选择窗口各自管理队列。
- 「帮助 → 检查更新」在 250 ms 内完成时直接报告结果。慢请求在顶部推送按钮旁显示 `AppUpdateProgress`，可从顶部或帮助菜单取消，不占结果槽位。手动点击会接管未完成的静默启动检查。取消、重试与关闭时，旧请求不能覆盖新结果。失败警告支持重试和详情，仅显示本地化原因或 HTTP 状态码。再次手动检查会清除旧版检查结果，保留递归撤销和其他通知。
- 随机选择结果、未发现缺失文件、冗余 VPK 检查为空或清理完成、导出选中项为 `.addonroot` 的结果接入同一队列。主菜单、选中项和单模组属性面板共用冗余 VPK 确认与结果逻辑。实机核对空结果不弹窗，有文件时仍需确认，取消不显示成功，清理完成显示数量与大小。
- `NoticeKind` 区分成功、信息和警告。导出成功提供「打开目录」，沿用自定义目录程序。普通、分组及拖入导入完成后显示结果通知，按需打开原明细窗口，只有文本留在通知中。拖入时跳过的文件另给带详情的提示。外部 `.addonroot` 导入成功显示导入分组的直接子项数。存档写入、覆盖确认、删除异常和批量转换报告保留原处理。
- 每个库由 `AddonDeletionQueue` 统一跟踪删除，界面和执行逻辑共用 `Batch.SupportsUndo`。待删节点及其后代从主视图和选择窗口隐藏，检查与推送跳过，自动保存保留原节点。各批永久删除可独立撤销，和递归操作互不替换。提交前复核节点、父级、路径、子树和顶层文件元数据，永久删除目录还核对嵌套文件清单和元数据，不遍历重解析点。文件操作前再次复核。切库或退出会提交所有待删批次，等待完成后再保存。选择窗口关闭也会提交该窗口的待删批次。实机请用测试库核对回收站、超时、手动关闭、切库和退出。
- `Views/MainWindow.axaml` 的文件、工具、操作、帮助菜单分别有 5、9、10、4 个正式命令，均使用 Semi 的 `MenuItem.Icon` 插槽。几何资源在 `Assets/Icons.axaml`，`App.axaml` 中的 `MenuActionIcon` 统一为 16 DIP，禁用时使用 `color_text_disabled`。验收时对照随机选择、删除多余 VPK、删除文件不存在的模组三组命令，只有限定选中项的版本带右下角勾号。检查中英文、明暗主题、快捷键对齐及帮助菜单的检查更新与取消切换。Debug 专用崩溃测试入口保持原样。
- 第五阶段只合并连续相同且没有操作或详情的信息提示。不同导出路径、导入报告和撤销保持独立。撤销按钮去掉数字，保留底部进度条。状态栏先给操作区留位。所有可见通知暂停且没有补位或退出动画时停止请求动画帧，鼠标、焦点或窗口激活变化时恢复。离线压力测试覆盖 10,000 步混合布局、动效、删除和撤销。
- 可恢复异常共用 `NoticeOperation`。重试只对已显示的通知生效，每条只能执行一次。同一操作的新结果替换排队中的旧警告。切换选中项会撤下导出、选中项扫描、单模组扫描和转换的重试，切换分组撤下导入重试，切库撤下所有库相关重试，保留详情。更新检查独立。
- 导入外部 `.addonroot` 在创建分组前读取或解析失败、导出副本遇到 I/O 或权限异常，重试均重新选文件，保留覆盖确认。全库、选中项和单模组的冗余 VPK 扫描失败可重扫，删除前仍需确认。单模组转本地遇到检查或下载占用可重新确认，缺文件、多个候选或目标重名仅显示原因。已进入删除、文件移动或回滚后出现的异常保留原弹窗。实机可用无效的测试副本检查导入失败、详情、重试及取消，避免使用真实存档制造故障。
- 普通消息显示 5 秒，最近一次有效递归操作优先显示 8 秒撤销，撤销结果和无更改提示显示 4 秒。切库释放撤销记录。悬停或键盘聚焦暂停对应卡片，窗口失焦暂停全部。最多三张，按瓷砖区真实空位限制数量。表格、满屏、框选和拖拽时在状态栏逐条展示，保留撤销按钮，未展示的消息暂停计时。
- 使用 `DialogAnimation.CreateTransitions` 驱动右侧 20 px 滑入淡显与补位（`duration_slow`，200 ms，CubicEaseOut）、滑出淡隐（`duration_normal`，150 ms，CubicEaseIn）。关闭界面动画时立即切换。通过 `RequestAnimationFrame` 同步寿命与 2 px 进度条，卡片与状态栏的进度条均固定右端，从左向右缩短。空位在布局、交互或消息变动时检查，避免固定间隔逐帧计算位置。
- 实机验收用 Debug 版主窗口 `Ctrl+Shift+F8` 生成四条编号模拟结果，不执行推送或联网检查。可在少量瓷砖下关闭中间卡片，再切换满屏、框选、失焦及动画开关核对。Release 不含模拟入口。

- `v0.8.4` 本地 Debug、Release 构建通过，Release 测试连续四轮 295/295 通过。工坊依赖下载重试测试用 `BlockAutoCheck()` 隔离父组后台检查，避免测试清理与后台检查并发，保留显式下载、重试和节点去重断言。
- `v0.8.2` 本地 Release 构建通过，5 个既有警告。Core 246/246 通过，新增工坊依赖 20 项、更新去重 10 项、递归与撤销 15 项。工坊合批测试在详情写入时保留强引用，避免弱缓存被提前回收。
- Hadwin 已确认重复下载修复与设置提示验收通过。发布包回归可重点抽查多分包地图的添加与复用、仅切换分组后的倒计时撤销、窄属性面板和明暗主题下的图标及说明卡片。
- `v0.8.1` 实机验证未发现问题。另以临时目录验证设置写保护和候选目录读取失败。

- **批次 1–5 与 UI/动画全量打磨均已由 Hadwin 真机验收通过**，全套 188 项 Core 单测在本地与高并发压测下全部通过，`v0.8.0` 已正式发布。
- **README 截图** 仍为早期版本，后续有新截图时再同步双语展示图。
- **冷启动耗时未单独量化**：单文件 `FireAxeNext.exe`（约 89–90 MB）真机运行流畅正常，未做毫秒级冷启动对比基准。

### 6.2 未决（等 Hadwin 拍板，勿擅自推进）

- **hd2 交互借鉴**：借鉴 hd2-mod-cli 的交互细节（语义色纪律、分段视图切换、键入搜索、筛选计数、多选批量面板、拖拽反馈等）研究过、**未批准**。其小体积来自 .NET Framework/WPF 复用系统运行时，Fireaxe-Next 拿不到，勿提 WPF 重写。
- exe 进一步瘦身（NativeAOT 等）未批准；语言重写（Rust 等）评估结论为不值得，勿重提。

### 6.3 已放弃，**不要再提**

- 上游 **#18 目录侦测**（刷新按钮/F5/FileSystemWatcher，2026-12-10 Hadwin 彻底放弃）。
- 上游 **#49**（明确不用理会）。
- **国内加速下载 / IP 优选**（2026-12-09 放弃：工坊文件走 Akamai 无大陆调度，有效方案需自建桥服务器，无免费有效选项）。
- **性能模式开关**（2026-12-05 取消）。
- **VPK 缩略图注入**、Bandizip 虚拟文件拖出、Fluent2 换主题（均已决策，见 §4）。

### 6.4 已知环境噪声（非故障，勿当新回归）

- Hadwin 本机有已知损坏的 `NekoShaders & L4N` VPK，日志「Given file is not a VPK」是它；删本地文件后下次检查会标需要下载。
- 日志里 Steam 接口 socket 权限错误、工坊图片 SSL 失败（疑与本机 Schannel 证书损坏同源）、GitHub 版本检查 403 限流——均为环境/限流噪声。2026-12-10 日志除此干净（约 903 节点、首帧约 74 ms 量级）。

---

## 7. 与 Hadwin 协作的规矩

这些是 Hadwin 定版的铁律，优先级高于模型自己的偏好：

1. **调查 → 汇报 → 提案 → 才改代码**（2026-12-04 定版）：改仓库前先报调查结果，再给拟定方案，之后才动 GitHub。禁止「调查完顺手就提交」。待办项逐个研究，方案先经他确认再编码该项。
2. **说不推就不推**：他喊停推时，本地改好+构建、报具体实现，等他明确说推再推。
3. **写后回读验证**：推送后回读文件逐字节比对、查内层结果（§5.7）；推送前本地跑 GUI Release 构建查编译/XAML 错误。Windows 视觉/运行测试归 Hadwin（他给错误/截图）。
4. **小步 + 精确测试清单**：小步可独立验证；每次交付主动附该构建的确切短测试清单，不让他反问测什么；未验证的部分明说（包括测试没跑成、回读没做完）。
5. **不臆造、不糊弄**：做完再汇报，未做/未核实不声称完成，不知道就说不知道；交付成品不交演示。他的纠正与已定决定是铁律，不重提、不再议（§6.3）。承认错误立刻改，并沉淀为新规矩。
6. **先讲收益再动手**：不可见重构/可选步骤，他会问「到底买到什么」——直说直接收益、间接收益、成本、跳过选项，让他决定，不推销。
7. **中文沟通**：回复用简体中文，直接简洁，只报结论与证据；UI 文案双语 resx 同步。专有名词可保留原文。
8. **秘密与权限**：密码/key/ID 不进聊天与文件；他的账号、设备、钱、家庭决定他说了算；主动预警账号/数据/期限风险并说明利害。
9. **查状态形状**：改 UI 时核对 hover/选中/按下/静息各状态与所有共用该处理控件，不只修被报的那一处；改代码前新鲜抓取当前文件并枚举全部受影响用法，不靠旧副本与不可靠搜索。

---

## 8. 关键文件定位地图

| 想改什么 | 先看 |
|---|---|
| 模组/组/引用数据结构、优先级、标签、依赖 | `FireAxe.Core/AddonNode.cs`、`AddonGroup.cs`、`RefAddonNode.cs`、`VpkAddon.cs` |
| Push、符号链接、addonlist | `FireAxe.Core/AddonRoot.cs` 的 `Push()` |
| 下载、工坊/合集获取、详情解析与攒批 | `DownloadService.cs`、`WorkshopVpkAddon.cs`、`PublishedFileUtils.cs`、`PublishedFileDetails.cs`、`WorkshopDetailsBatcher.cs` |
| 工坊依赖与密钥请求 | `WorkshopDependencies.cs`、`WorkshopDependencyPlan.cs`、`SteamRequestHandler.cs`、`ViewModels/WorkshopDependencyViewModel.cs`、`Views/WorkshopDependencyWindow.axaml(.cs)` |
| 递归开关与撤销通知 | `FireAxe.Core/RecursiveEnableChange.cs`、`AddonNode.cs`、`AddonNodeExplorerViewModel.cs`、`AddonNodeExplorerView.axaml(.cs)` |
| 属性面板按钮与设置帮助 | `App.axaml`、`Assets/Icons.axaml`、`Views/AddonNodeView.axaml`、`AppSettingsWindow.axaml`、`SettingsHelpLabel.axaml(.cs)` |
| 检查/导入/冲突扫描与压缩包解压 | `WorkshopCheckScanner.cs`、`ImportScanner.cs`、`AddonConflictUtils.cs`、`ArchiveVpkExtractor.cs` + 对应 Tests |
| VPK 解析与共享目录缓存 | `VpkUtils.cs`（ValvePak）、`VpkArchiveCache.cs` |
| 保存格式/字段 | 各 `*Save.cs` + `AddonRoot.cs` 的 Serialize/Deserialize |
| #52 弹窗/忽略管理 | `WorkshopUpdatePromptPlanner.cs`、`IgnoredWorkshopUpdatesViewModel.cs` 及对应 Views |
| 主窗口命令编排 / 浏览器 | `ViewModels/MainWindowViewModel.cs`、`AddonNodeExplorerViewModel.cs` + `Views/AddonNodeExplorerView.axaml(.cs)` |
| 结果与撤销通知 | `Views/ResultNoticeHost.axaml(.cs)`、`ResultNoticeQueue.cs`、`ResultNoticeCard.axaml(.cs)`、`AddonNodeExplorerView.ResultSlots()` |
| 延迟删除与退出前处理 | `FireAxe.Core/AddonDeletionQueue.cs`、`AddonNodeExplorerViewModel.DeleteSelectionAsync()`、`MainWindowViewModel.PrepareToLeaveAsync()` |
| 应用更新检查 | `FireAxe.Core/AppUpdateChecker.cs`、`ViewModels/AppUpdateSession.cs`、`MainWindowViewModel.CheckUpdate()`、`Views/AppUpdateProgress.axaml(.cs)` |
| 设置与秘密 | `FireAxe.Core/ProtectedSecretStore.cs`、`FireAxe.GUI/AppSettings.cs`、`ViewModels/AppSettingsViewModel.cs` |
| 动画 | `Views/Motion.cs`、`Views/DialogAnimation.cs` |
| 对话框（全部入口） | `Views/CommonMessageBoxes.cs` |
| 设计令牌/主题色/全局样式 | `Assets/CommonResources.axaml`、`App.axaml` |
| 界面文本 | `Resources/Texts.resx` + `Texts.zh-Hans.resx` |
| 问题检测规则 | `FireAxe.Core/*Problem.cs` |
| 版本号/包管理/发布工作流 | `Directory.Build.props`（§5.1）、`Directory.Packages.props`、`FireAxe.GUI/FireAxe.GUI.csproj`（§3.3）、`.github/workflows/*.yml`（§3.4） |

---

## 9. 常用命令

```bash
# 构建
dotnet build FireAxe.sln
dotnet build FireAxe.GUI/FireAxe.GUI.csproj -c Release

# 测试（CI 同款；本地 testhost 挂时明说，见 §3.2）
dotnet test FireAxe.Core.Tests --configuration Release

# 运行
dotnet run --project FireAxe.GUI

# 发布单文件（CI 同款）
dotnet publish FireAxe.GUI -c Release -r win-x64 --self-contained true \
  -p:PublishReadyToRun=true -p:PublishSingleFile=true -o publish/win-x64

# 环境检查
dotnet --list-sdks
tasklist | grep FireAxe    # Windows：查残留进程锁 exe
```
