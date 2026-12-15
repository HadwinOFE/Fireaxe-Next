<div align="center">
<h2>FireAxe Next</h2>
<img src="Images/AppLogo.png" alt="FireAxe Next 图标" width="96" height="96" />
<p>一个简约的《求生之路 2》模组管理器</p>

[下载最新版](https://github.com/HadwinOFE/Fireaxe-Next/releases/latest) | [全部版本](https://github.com/HadwinOFE/Fireaxe-Next/releases) | [问题反馈](https://github.com/HadwinOFE/Fireaxe-Next/issues) | [上游 FireAxe](https://github.com/ktxiaok/FireAxe)

<br />

[![Stars](https://img.shields.io/github/stars/HadwinOFE/Fireaxe-Next?style=flat)](https://github.com/HadwinOFE/Fireaxe-Next/stargazers)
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
- 检查只报告状态，绝不在后台静默下载文件
- Windows 单文件发布，约 90 MB，无需安装
- 欢迎 Star 😍

## 🎉 功能

- 📁 分组层级管理，标签、优先级与依赖一应俱全
- ↩️ 递归启用或禁用时可只切换分组，保留组内模组的选择，操作后 8 秒内可撤销
- 🔀 引用模组，一键切换整套游玩方案
- ⬇️ 创意工坊物品与合集下载，支持并行分块与断点续传
- 🧩 检查工坊地图声明的依赖，复用已有项目，按需补下载缺失的分包
- 🔍 只读更新检查，逐项状态清晰，下载永远手动触发
- 🔔 更新汇总弹窗：全部更新、稍后再说或忽略该版本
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

在 [Releases](https://github.com/HadwinOFE/Fireaxe-Next/releases) 下载最新版，解压后运行单个 `FireAxeNext.exe` 即可（可配合同目录 `.sha256` 文件校验完整性）。

### 快速开始

1. 准备一个存放模组的目录（不要用 `left4dead2/addons`）
2. 「文件 → 打开目录」选择该目录，在「文件 → 设置」中设置游戏路径
3. 添加模组：本地 VPK 直接拖入窗口；工坊模组右键「新建 → 创意工坊模组」填 ID 或链接
4. 分组整理、启用所需模组，点击**推送**同步到游戏

> 推送通过 NTFS 符号链接接入游戏，运行时会申请管理员权限；也可在 Windows 设置中开启「开发者模式」。

## ❓ 常见问题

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

右键分组，在「递归启用」或「递归禁用」中选择「仅启用所有分组」或「仅禁用所有分组」。需要同时切换模组时，选择对应的「全部项目」操作。操作后可在 8 秒内点击通知或状态栏中的「撤销」，恢复最近一次更改。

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

确认游戏目录所在文件系统为 NTFS 或其他支持符号链接的文件系统，并以管理员身份运行（或开启「开发者模式」）。详细报错可通过**帮助 → 打开日志目录**（`Documents/FireAxe/Logs`）查看。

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
