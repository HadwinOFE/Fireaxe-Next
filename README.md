<div align="center">
<h2>FireAxe Next</h2>
<p>A simple mod manager for Left 4 Dead 2</p>

[Download latest](https://github.com/HadwinOFE/Fireaxe-Next/releases/latest) | [All releases](https://github.com/HadwinOFE/Fireaxe-Next/releases) | [Issues](https://github.com/HadwinOFE/Fireaxe-Next/issues) | [Upstream FireAxe](https://github.com/ktxiaok/FireAxe)

<br />

[![Stars](https://img.shields.io/github/stars/HadwinOFE/Fireaxe-Next?style=flat)](https://github.com/HadwinOFE/Fireaxe-Next/stargazers)
[![Version](https://img.shields.io/github/v/release/HadwinOFE/Fireaxe-Next)](https://github.com/HadwinOFE/Fireaxe-Next/releases)
[![CI](https://github.com/HadwinOFE/Fireaxe-Next/actions/workflows/ci.yml/badge.svg)](https://github.com/HadwinOFE/Fireaxe-Next/actions/workflows/ci.yml)
[![License](https://img.shields.io/github/license/HadwinOFE/Fireaxe-Next)](LICENSE)
[![Issues](https://img.shields.io/github/issues/HadwinOFE/Fireaxe-Next)](https://github.com/HadwinOFE/Fireaxe-Next/issues)

**English** · [简体中文](README.zh-Hans.md)

</div>

![Main window](Images/MainWindow.png)

## About

FireAxe Next is a modern continuation of [FireAxe](https://github.com/ktxiaok/FireAxe) by ktxiaok, for managing Left 4 Dead 2 Workshop addons and local VPKs.

- Organize addons in groups that map to real folders on disk
- Checks only report status — nothing downloads silently in the background
- Single-file Windows release, about 90 MB, no installation
- Stars welcome 😍

## 🎉 Features

- 📁 Nested groups with tags, priorities, and dependencies
- 🔀 Reference addons to switch whole play schemes in one click
- ⬇️ Workshop item and collection downloads, parallel chunks with resume
- 🔍 Read-only update checks with clear per-item status; downloads are always manual
- 🔔 Update summary prompt: update all, later, or ignore this version
- 🔑 Optional Steam API key for more reliable checks, stored DPAPI-encrypted
- 🔄 Convert Workshop addons to local in place, even if the author deletes the post
- ⚔️ VPK conflict detection before you launch the game
- 🖱️ Drag-and-drop import for `.vpk` files and archives, box selection for batches
- 🚀 One-click push via symlinks — no copying gigabytes
- 📦 `.addonroot` import/export to share a whole setup with friends
- ✨ Modern rounded UI with smooth animations, virtualized for large libraries

## 🖼️ Screenshots

<details>
<summary>Download list</summary>

![Main window and download list](Images/MainWindowAndDownloadListWindow.png)

</details>

<details>
<summary>VPK conflict list</summary>

![VPK conflict list](Images/VpkConflictListWindow.png)

</details>

## 📦 Download

Get the latest build from [Releases](https://github.com/HadwinOFE/Fireaxe-Next/releases), unzip, and run the single `FireAxeNext.exe` (verify integrity with the `.sha256` file alongside it).

### Quick start

1. Prepare a folder for your addons (not `left4dead2/addons`)
2. Open it via File → Open Directory, then set the game path in File → Settings
3. Add addons: drag local VPKs into the window, or right-click → New → Workshop Addon and paste an ID or link
4. Organize into groups, enable what you want, and click **Push**

> Push links addons into the game with NTFS symlinks, so the app requests administrator rights; enabling Windows Developer Mode works too.

## ❓ FAQ

<details>
<summary><strong>Why can't I see my addons in the game?</strong></summary>

Make sure the addon and all its parent groups are enabled, and that you clicked Push. If the game was already running, refresh addons from the game menu.

</details>

<details>
<summary><strong>How do I migrate my subscribed Workshop addons?</strong></summary>

Use the Workshop VPK finder in the Tools menu. Afterwards, unsubscribe from those Workshop items — FireAxe Next does not manage subscriptions.

</details>

<details>
<summary><strong>What if push fails?</strong></summary>

Make sure the game folder is on NTFS or another filesystem with symlink support, and run as administrator (or enable Developer Mode). For details, open Help → Open Log Directory (`Documents/FireAxe/Logs`).

</details>

<details>
<summary><strong>How does priority work?</strong></summary>

When the same file exists in multiple VPKs, the game loads the one with the highest global priority: the addon's own priority plus all its parent groups'.

</details>

<details>
<summary><strong>How do reference addons work?</strong></summary>

A reference addon points at another addon with its own enabled state and priority. Reference a batch of addons to form an alternate play scheme you can switch to instantly.

</details>

<details>
<summary><strong>What is <code>.addonroot</code> for?</strong></summary>

It stores addon information such as enabled states and Workshop IDs. Export a set of addons and share it; friends can import it in one click.

</details>

## 🧑‍💻 Development

- Install the .NET 10 SDK
- Build: `dotnet build FireAxe.sln`
- Run: `dotnet run --project FireAxe.GUI`
- Test: `dotnet test FireAxe.Core.Tests -c Release`

The UI is built with Avalonia 12.1.6, Semi.Avalonia, and Irihi.Ursa, with ReactiveUI for the reactive layer.

## 😘 Acknowledgements

- [FireAxe](https://github.com/ktxiaok/FireAxe) — the upstream project; thanks to ktxiaok and all contributors

## 📜 License

Licensed under the [Apache License 2.0](LICENSE).

## ⭐ Star History

[![Star History Chart](https://api.star-history.com/svg?repos=HadwinOFE/Fireaxe-Next&type=Date)](https://star-history.com/#HadwinOFE/Fireaxe-Next&Date)
