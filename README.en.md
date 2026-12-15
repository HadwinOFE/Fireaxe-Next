<div align="center">
<h2>FireAxe Next</h2>
<img src="Images/AppLogo.png" alt="FireAxe Next icon" width="96" height="96" />
<p>A simple mod manager for Left 4 Dead 2</p>

[Download latest](https://github.com/HadwinOFE/Fireaxe-Next/releases/latest) | [All releases](https://github.com/HadwinOFE/Fireaxe-Next/releases) | [Issues](https://github.com/HadwinOFE/Fireaxe-Next/issues) | [Upstream FireAxe](https://github.com/ktxiaok/FireAxe)

<br />

[![Stars](https://img.shields.io/github/stars/HadwinOFE/Fireaxe-Next?style=flat)](https://github.com/HadwinOFE/Fireaxe-Next/stargazers)
[![Version](https://img.shields.io/github/v/release/HadwinOFE/Fireaxe-Next)](https://github.com/HadwinOFE/Fireaxe-Next/releases)
[![CI](https://github.com/HadwinOFE/Fireaxe-Next/actions/workflows/ci.yml/badge.svg)](https://github.com/HadwinOFE/Fireaxe-Next/actions/workflows/ci.yml)
[![License](https://img.shields.io/github/license/HadwinOFE/Fireaxe-Next)](LICENSE)
[![Issues](https://img.shields.io/github/issues/HadwinOFE/Fireaxe-Next)](https://github.com/HadwinOFE/Fireaxe-Next/issues)

[简体中文](README.md) · **English**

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
- ↩️ Toggle groups recursively while preserving individual mod selections, with an 8-second undo window
- 🔀 Reference addons to switch whole play schemes in one click
- ⬇️ Workshop item and collection downloads, parallel chunks with resume
- 🧩 Review required Workshop items, reuse installed mods, and download missing map parts
- 🔍 Read-only update checks with clear per-item status; downloads are always manual
- 🔔 Update summary prompt: update all, later, or ignore this version
- 🔑 Optional Steam API key for more reliable checks, stored DPAPI-encrypted
- 🔄 Convert Workshop addons to local in place, even if the author deletes the post
- ⚔️ VPK conflict detection before you launch the game
- 🖱️ Drag-and-drop import for `.vpk` files and archives, box selection for batches
- 🚀 One-click push via symlinks — no copying gigabytes
- 📦 `.addonroot` import/export to share a whole setup with friends
- ✨ Modern rounded UI with smooth animations, virtualized for large libraries
- 💡 Icons for property panel actions and help for settings when you hover over a question mark or focus it with Tab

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
<summary><strong>How do I get all parts of a Workshop map?</strong></summary>

FireAxe Next checks for required items when you add a map. For an existing map, click **Check Workshop dependencies** in the properties panel. Select the parts you need and click **Add and download missing files**. Existing items keep their location and enabled state. Before pushing, check that each part and its parent groups are enabled.

If the list is incomplete or reaches the lookup limit, click a Workshop ID to check the original page. Add any parts the author did not declare manually.

</details>

<details>
<summary><strong>How do I toggle nested groups without changing individual mods?</strong></summary>

Right-click the group and choose **Enable groups only** or **Disable groups only** from the recursive actions. Choose **Enable all items** or **Disable all items** to include mods. To reverse the last change, click **Undo** in the notification or status bar within 8 seconds.

</details>

<details>
<summary><strong>Can I undo a deletion?</strong></summary>

**Delete** moves files to the Windows Recycle Bin immediately after confirmation. To recover a file, open the Recycle Bin.

**Shift+Delete** hides the items after confirmation and gives you 8 seconds to click **Undo**. The deletion becomes permanent when the timer expires, you dismiss the notification, switch libraries or quit. Closing the mod picker also commits deletions started there.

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
