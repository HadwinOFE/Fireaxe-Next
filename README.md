<div align="center">
<h2>FireAxe Next</h2>
<img src="Images/AppLogo.png" alt="FireAxe Next 图标" width="96" height="96" />
<p>一个简约的《求生之路 2》模组管理器</p>

[下载最新版](https://github.com/HadwinOFE/Fireaxe-Next/releases/latest) | [全部版本](https://github.com/HadwinOFE/Fireaxe-Next/releases) | [问题反馈](https://github.com/HadwinOFE/Fireaxe-Next/issues) | [上游 FireAxe](https://github.com/ktxiaok/FireAxe)

<br />

[![Stars](https://img.shields.io/github/stars/HadwinOFE/Fireaxe-Next?style=flat)](https://github.com/HadwinOFE/Fireaxe-Next)
[![Version](https://img.shields.io/github/v/release/HadwinOFE/Fireaxe-Next)](https://github.com/HadwinOFE/Fireaxe-Next/releases)
[![CI](https://github.com/HadwinOFE/Fireaxe-Next/actions/workflows/ci.yml/badge.svg)](https://github.com/HadwinOFE/Fireaxe-Next/actions/workflows/ci.yml)
[![License](https://img.shields.io/github/license/HadwinOFE/Fireaxe-Next)](LICENSE)
[![Issues](https://img.shields.io/github/issues/HadwinOFE/Fireaxe-Next)](https://github.com/HadwinOFE/Fireaxe-Next/issues)

**简体中文** · [English](README.en.md)

</div>

![主窗口](Images/MainWindow-zh.png)

## 说明

FireAxe Next 是 [FireAxe](https://github.com/ktxiaok/FireAxe)（作者 ktxiaok）的现代化延续，用于管理《求生之路 2》的创意工坊模组与本地 VPK。

- 以「组」为核心组织模组，组即磁盘上的真实目录
- 工坊检查会缓存预览图，默认不自动下载模组文件。可在设置中开启「检查时自动下载」
- Windows x64 单文件发布，无需安装或预装 .NET

## 系统要求

- Windows 10 或 Windows 11，64 位（x64）。推荐仍受支持的 Windows 11。[.NET 10](https://learn.microsoft.com/zh-cn/dotnet/core/install/windows) 对 Windows 10 的官方支持仅限部分企业版和 LTSC 版本。[Avalonia](https://docs.avaloniaui.net/docs/supported-platforms) 将早于 Windows 10 22H2 的版本列为 Tier 3，本项目未逐一验证这些版本。
- 从 v0.8.5 起，启动、浏览、下载和检查更新均无需管理员权限。
- 推送会在游戏的 `left4dead2/addons` 目录中创建符号链接。请确保能写入该目录和 `left4dead2/addonlist.txt`，且文件系统支持符号链接，推荐 NTFS。

## 从 FireAxe 迁移

FireAxe 和 Next 都用 `.addonroot` 保存模组信息。退出 FireAxe，先备份整个模组库和 Windows「文档」下的 `FireAxe/Settings.json`。Next 沿用这一设置路径。在「文件 → 打开目录」中选择含 `.addonroot` 的**模组库副本**，核对分组、启用状态和游戏路径后再推送。

Next 会在打开更高版本保存的库前征求确认。若你同意打开，或加载时需要舍弃部分存档数据，Next 会在改写前将原存档备份到库内的 `.addonrootdir/backups`。备份失败会中止打开。普通旧库不一定触发备份，请保留原件。

| 从 FireAxe 迁移时的常见操作 | Next 中的做法 |
| --- | --- |
| 把 VPK 放入库目录后通过「文件 → 导入」添加 | 以普通用户身份启动后，可从资源管理器拖入本地 VPK 或压缩包。请先将压缩软件中的虚拟文件解压到磁盘。管理员窗口可能无法接收普通窗口的拖放，可用菜单导入 VPK |
| 添加工坊项目后自动下载 | 默认先检查，按需下载。希望自动下载时可在设置中开启 |
| 地图缺少分包 | 检查作者声明的依赖，复用库中已有项目，只下载缺少的分包 |
| 批量切换方案 | 只切换分组，保留组内选择，8 秒内可从右上角通知撤销 |
| 工坊更新太多 | 在更新汇总中选择全部更新、稍后处理或忽略此版本，在「工具」中管理忽略项 |
| 想保留当前版本 | 将已下载的工坊模组原地转为本地模组，保留分组和预览图 |
| 排查模组冲突 | 在启动游戏前检查不同 VPK 中的同名文件 |

## 🎉 功能

- 📁 分组层级管理，标签、优先级与依赖一应俱全
- ↩️ 递归启用或禁用时可只切换分组，保留组内模组的选择，操作后 8 秒内可撤销
- 🔀 引用模组，一键切换整套游玩方案
- ⬇️ 创意工坊物品与合集下载，支持并行分块与断点续传
- 🧩 检查工坊地图声明的依赖，复用已有项目，按需补下载缺失的分包
- 🔍 逐项显示工坊更新状态，手动下载模组更新
- 🔔 更新汇总弹窗：全部更新、稍后再说或忽略该版本
- 🌐 即时切换直连、系统代理和自定义 HTTP 代理，分三行测试 Steam API、预览图和模组文件连接
- 🔎 可选第三方公开工坊信息源，方便在 Steam API 受限时查询模组
- 🎞️ 属性面板播放 GIF 和动态 WebP，转本地时保留工坊封面
- 🚦 推送按钮区分已同步、待推送、推送中和失败，中断后再次推送会先检查恢复记录
- 🔑 可选 Steam API 密钥，检查更可靠，DPAPI 加密存储
- 🔄 工坊模组原地转本地，作者删帖也不怕
- ⚔️ VPK 冲突检测，进游戏前先报同名文件冲突
- 🖱️ 拖拽导入 `.vpk` 与压缩包，框选批量操作
- 🚀 一键推送，符号链接接入游戏，不复制几个 GB
- 📦 `.addonroot` 导入导出，整套模组分享给朋友
- ✨ 现代圆角界面与平滑动画，大型模组库也不卡
- 💡 属性面板提供图文操作按钮，悬停或用 Tab 聚焦设置项旁的问号可查看说明

## 🖼️ 界面展示

<details>
<summary>下载列表</summary>

![主窗口与下载列表窗口](Images/MainWindowAndDownloadListWindow-zh.png)

</details>

<details>
<summary>VPK 冲突列表</summary>

![VPK 冲突列表窗口](Images/VpkConflictListWindow-zh.png)

</details>

## 📦 获取

从[最新版本](https://github.com/HadwinOFE/Fireaxe-Next/releases/latest)下载 Windows x64 的 `.zip` 和配套的 `.zip.sha256`。按下方常见问题中的步骤校验压缩包，解压后运行 `FireAxeNext.exe`。

### 快速开始

1. 准备一个存放模组的目录（不要用 `left4dead2/addons`）
2. 「文件 → 打开目录」选择该目录，在「文件 → 设置」中设置游戏路径
3. 添加模组：本地 VPK 直接拖入窗口；工坊模组右键「新建 → 创意工坊模组」填 ID 或链接
4. 分组整理、启用所需模组，点击**推送**同步到游戏

## 隐私与安全

- 应用不收集使用情况遥测，也不会自动上传日志。日志写入 `Documents/FireAxe/Logs`。反馈问题时请只贴相关片段，隐去用户名、完整路径、密钥和代理信息。
- 工坊功能会查询 Steam API 和创意工坊页面，按 Steam 返回的地址获取预览图和模组文件。应用版本检查会访问 GitHub Releases API。
- 第三方工坊信息源默认关闭。开启后仅查询公开工坊信息，不向第三方发送 Steam API 密钥或其他个人数据。信息缺失或请求失败时自动回退到官方 API，模组文件仍仅从官方 Steam CDN 下载。
- 可选的 Steam API 密钥和代理密码使用 Windows DPAPI 按当前用户加密保存。密钥仅通过 HTTPS 请求头发送到 `api.steampowered.com`，携带密钥的请求不会自动跟随重定向。

## ❓ 常见问题

<details>
<summary><strong>遇到 SmartScreen 提醒或管理员权限提示怎么办？</strong></summary>

v0.8.6 的发布流程没有代码签名步骤。若 SmartScreen 提醒你，请先确认文件来自本项目的 GitHub Releases。在下载目录打开 PowerShell，运行以下命令（其他版本请替换版本号）。

```powershell
Get-FileHash .\FireAxe-Next-0.8.6-win-x64.zip -Algorithm SHA256
```

将输出的 Hash 与同版 `.zip.sha256` 中的第一串字符逐位比较，忽略大小写。若不一致或来源存疑，请勿运行。校验值只能核对文件内容，不能证明发布者身份。

从 v0.8.5 起，程序继承启动它的进程的权限。推送需要新建符号链接时，程序会在移动旧链接前试建链接。如果权限不足，请检查游戏目录的写入权限，按[微软指南](https://learn.microsoft.com/zh-cn/windows/advanced-settings/developer-mode)开启开发者模式后重试，或选择「以管理员身份重启」。拒绝 UAC 会保留原窗口。重启后只重新打开当前库，不恢复选择，请再次点击「推送」。

</details>

<details>
<summary><strong>为什么在游戏中看不到模组？</strong></summary>

确认模组自身及其所在的所有分组均已启用，并已点击推送。若推送前游戏已在运行，请在游戏菜单中刷新模组。

</details>

<details>
<summary><strong>工坊地图有多个分包，怎么补齐？</strong></summary>

添加地图时，FireAxe Next 会检查作者声明的依赖。对于已添加的地图，在属性面板点击「检查工坊依赖」。勾选所需分包，点击「确认并下载缺失文件」。已有项目会保留原位置和启用状态。推送前请检查各分包及其上级分组是否已启用。

如果提示依赖无法核实或达到查询上限，点击工坊 ID 到原页面核对。作者未声明的分包需要手动添加。

</details>

<details>
<summary><strong>如何切换整组模组并保留组内选择？</strong></summary>

右键分组，在「递归启用」或「递归禁用」中选择「仅启用所有分组」或「仅禁用所有分组」。需要同时切换模组时，选择对应的「全部项目」操作。操作后可在 8 秒内点击右上角通知中的「撤销」，恢复最近一次更改。

</details>

<details>
<summary><strong>删除后还能撤销吗？</strong></summary>

按 **Delete** 并确认后，文件立即移入 Windows 回收站。需要恢复文件时，请打开回收站。

按 **Shift+Delete** 并确认后，项目会先隐藏，可在 8 秒内点击「撤销」。倒计时结束、关闭通知、切换模组库或退出程序都会执行永久删除。在模组选择窗口发起的永久删除也会在关闭该窗口时执行。

</details>

<details>
<summary><strong>如何迁移已订阅的创意工坊模组？</strong></summary>

使用「工具」菜单中的创意工坊 VPK 查找器。迁移后需要取消创意工坊订阅，FireAxe Next 不会管理已订阅的模组。

</details>

<details>
<summary><strong>推送失败怎么办？</strong></summary>

检查游戏路径是否正确、`left4dead2/addons` 是否可写，以及所在文件系统是否支持符号链接。通过**帮助 → 打开日志目录**查看具体失败的文件和原因。

</details>

<details>
<summary><strong>优先级如何生效？</strong></summary>

同名文件存在于多个 VPK 时，游戏加载全局优先级最高者。全局优先级等于模组自身优先级与所有上级分组优先级之和。

</details>

<details>
<summary><strong>如何使用引用模组？</strong></summary>

引用模组指向另一个模组，并拥有独立的启用状态和优先级。可为一批模组创建引用模组，形成另一套游玩方案并快速切换。

</details>

<details>
<summary><strong><code>.addonroot</code> 有什么用途？</strong></summary>

`.addonroot` 用于保存模组信息，例如启用状态和创意工坊 ID。可导出一批模组分享给朋友，对方一键导入。

</details>

## 🧑‍💻 开发

- 安装 .NET 10 SDK
- 构建：`dotnet build FireAxe.sln`
- 运行：`dotnet run --project FireAxe.GUI`
- 测试：`dotnet test FireAxe.Core.Tests -c Release`

图形界面基于 Avalonia 12.1.6、Semi.Avalonia 与 Irihi.Ursa，响应式框架为 ReactiveUI。

## 😘 鸣谢

- [FireAxe](https://github.com/ktxiaok/FireAxe) —— 本项目的上游，感谢 ktxiaok 与各位贡献者

## 📜 开源许可

本项目基于 [Apache License 2.0](LICENSE) 开源。

## ⭐ Star History

[![Star History Chart](https://api.star-history.com/svg?repos=HadwinOFE/Fireaxe-Next&type=Date)](https://star-history.com/#HadwinOFE/Fireaxe-Next&Date)
