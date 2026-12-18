<div align="center">
<h2>FireAxe Next</h2>
<img src="Images/AppLogo.png" alt="FireAxe Next icon" width="96" height="96" />
<p>A simple mod manager for Left 4 Dead 2</p>

[Download latest](https://github.com/HadwinOFE/Fireaxe-Next/releases/latest) | [All releases](https://github.com/HadwinOFE/Fireaxe-Next/releases) | [Issues](https://github.com/HadwinOFE/Fireaxe-Next/issues) | [Upstream FireAxe](https://github.com/ktxiaok/FireAxe)

<br />

[![Stars](https://img.shields.io/github/stars/HadwinOFE/Fireaxe-Next?style=flat)](https://github.com/HadwinOFE/Fireaxe-Next)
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
- Workshop checks cache preview images. Automatic mod downloads are off by default. You can enable **Auto download on check** in Settings
- Single executable for Windows x64 with .NET included. No installation required

## System requirements

- Windows 10 or Windows 11 (x64). We recommend a supported Windows 11 release. [Microsoft’s .NET 10 support](https://learn.microsoft.com/en-us/dotnet/core/install/windows) on Windows 10 covers only certain Enterprise and LTSC releases. [Avalonia](https://docs.avaloniaui.net/docs/supported-platforms) lists Windows 10 builds before 22H2 as Tier 3. We have not tested each of these builds.
- Starting with v0.8.5, you can launch the app, browse mods, download files and check for updates as a standard user.
- Push creates symbolic links in the game's `left4dead2/addons` folder. Make sure you can write to that folder and `left4dead2/addonlist.txt` and that the file system supports symbolic links. NTFS is recommended.

## Migrating from FireAxe

Both FireAxe and Next store mod information in `.addonroot`. Close FireAxe and back up your entire library and `FireAxe/Settings.json` in your Windows Documents folder. Next uses the same settings path. Choose **File → Open Directory** and open a **copy of the library** containing `.addonroot`. Check your groups, enabled mods and game path before pushing.

Next asks for confirmation before opening a library saved by a newer version. If you proceed, or if loading the library requires potentially lossy changes, Next backs up the original save in `.addonrootdir/backups` inside the library before rewriting it. If the backup fails, the library won't open. Keep the original copy because opening an older library doesn't always trigger a backup.

| Common tasks when moving from FireAxe | What you can do in Next |
| --- | --- |
| Copy VPKs into the library and use File → Import | Start the app as a standard user to drag local VPKs or archives from Explorer. Extract virtual files to disk first. Elevated windows may block drops from Explorer. You can still import VPKs from the menu |
| Download Workshop items automatically after adding them | Check first and download on demand by default, or enable automatic downloads in Settings |
| Complete a multi-part map | Review dependencies declared by the author, reuse existing items and download only missing parts |
| Switch setups | Toggle groups while preserving individual selections. Undo within 8 seconds from the top-right notification |
| Manage Workshop updates | Update all, defer or ignore a version in the summary. Manage ignored updates under Tools |
| Keep a specific version | Convert a downloaded Workshop addon to a local one in place, keeping its group and preview |
| Investigate conflicts | Check for files with the same name across VPKs before starting the game |

## 🎉 Features

- 📁 Nested groups with tags, priorities, and dependencies
- ↩️ Toggle groups recursively while preserving individual mod selections, with an 8-second undo window
- 🔀 Reference addons to switch whole play schemes in one click
- ⬇️ Workshop item and collection downloads, parallel chunks with resume
- 🧩 Review required Workshop items, reuse installed mods, and download missing map parts
- 🔍 See the status of each Workshop item and download mod updates manually
- 🔔 Update summary prompt: update all, later, or ignore this version
- 🌐 Switch between direct, system and custom HTTP proxy settings without restarting. Three rows test the Steam API, previews and mod files separately
- 🔎 Optional third-party lookup for public Workshop details when Steam API access is limited
- 🎞️ GIF and animated WebP playback in the properties panel, with Workshop artwork preserved on local conversion
- 🚦 Push shows synced, pending, in progress or failed and checks for recovery after an interruption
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

Download the Windows x64 `.zip` and its matching `.zip.sha256` from the [latest release](https://github.com/HadwinOFE/Fireaxe-Next/releases/latest). Verify the archive as described in the FAQ below, extract it and run `FireAxeNext.exe`.

### Quick start

1. Prepare a folder for your addons (not `left4dead2/addons`)
2. Open it via File → Open Directory, then set the game path in File → Settings
3. Add addons: drag local VPKs into the window, or right-click → New → Workshop Addon and paste an ID or link
4. Organize into groups, enable what you want, and click **Push**

## Privacy and security

- The app collects no usage telemetry and does not automatically upload logs. Logs are written to `Documents/FireAxe/Logs`. When reporting an issue, share only relevant excerpts and redact usernames, full paths, keys and proxy details.
- Workshop features query the Steam API and Workshop pages. Preview images and mod files come from URLs supplied by Steam. App update checks use the GitHub Releases API.
- The third-party Workshop source is off by default. When enabled, it queries only public Workshop information and receives no Steam API key or other personal data. Missing details or failed requests fall back to the official API. Mod files still download exclusively from official Steam CDNs.
- The optional Steam API key and proxy password are encrypted for the current Windows user using DPAPI. The key is sent only in an HTTPS request header to `api.steampowered.com`. Requests carrying the key do not automatically follow redirects.

## ❓ FAQ

<details>
<summary><strong>What should I do if SmartScreen warns me or Windows asks for administrator privileges?</strong></summary>

The v0.8.6 release workflow has no code signing step. If SmartScreen displays a warning, first confirm that the files came from this project's GitHub Releases. Open PowerShell in your download folder and run this command, adjusting the version number as needed.

```powershell
Get-FileHash .\FireAxe-Next-0.8.6-win-x64.zip -Algorithm SHA256
```

Compare the full Hash value with the first field in the matching `.zip.sha256` file, ignoring letter case. If they differ or you are unsure of the source, do not run the app. The checksum verifies file contents only. It cannot establish publisher identity.

Starting with v0.8.5, FireAxe Next inherits the privileges of the launching process. When Push needs new symbolic links, it tests link creation before moving existing links. If access is denied, check folder permissions, follow [Microsoft’s guide](https://learn.microsoft.com/en-us/windows/advanced-settings/developer-mode) to enable Developer Mode and retry, or select **Restart as administrator**. Declining UAC keeps the original window open. Restarting reopens your library without restoring the selection. Click **Push** again.

</details>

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

Right-click the group and choose **Enable groups only** or **Disable groups only** from the recursive actions. Choose **Enable all items** or **Disable all items** to include mods. To reverse the last change, click **Undo** in the top-right notification within 8 seconds.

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

Check the game path, write access to `left4dead2/addons` and file system support for symbolic links. Open **Help → Open Log Directory** to see which files failed and why.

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
