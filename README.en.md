<p align="center">
  <img src="Images/AppLogo.png" width="72" height="72" alt="FireAxe Next">
</p>
<h1 align="center">FireAxe Next</h1>
<p align="center"><strong>Manage Left 4 Dead 2 mods hierarchically by group.</strong><br>
Drop in VPKs and archives, switch mod groups, and handle Workshop updates in one place.</p>
<p align="center">
  <a href="https://github.com/HadwinOFE/Fireaxe-Next/releases/latest"><img src="Images/button-download.svg" width="168" height="45" alt="Download for Windows x64"></a>
</p>
<p align="center">
  <a href="#quick-start">Quick start</a> · <a href="https://github.com/ktxiaok/FireAxe">Upstream (ktxiaok/FireAxe)</a> · <a href="README.md">简体中文</a>
</p>
<p align="center">
  <img src="https://img.shields.io/badge/Windows-x64-8CA7FF?labelColor=101725" alt="Windows x64"> <a href="https://github.com/HadwinOFE/Fireaxe-Next/releases/latest"><img src="https://img.shields.io/github/v/release/HadwinOFE/Fireaxe-Next?label=Release&amp;color=68E0CB&amp;labelColor=101725" alt="Latest release"></a> <a href="https://github.com/HadwinOFE/Fireaxe-Next/actions/workflows/ci.yml"><img src="https://github.com/HadwinOFE/Fireaxe-Next/actions/workflows/ci.yml/badge.svg?branch=main" alt="CI"></a> <img src="https://img.shields.io/badge/.NET-10.0-512BD4?labelColor=101725" alt=".NET 10.0"> <img src="https://img.shields.io/badge/Avalonia-12.2.2-8CA7FF?labelColor=101725" alt="Avalonia 12.2.2">
</p>

![FireAxe Next main window](Images/MainWindow.png)

## Drag-and-drop import

Drop a `.vpk`, `.zip`, `.rar`, or `.7z` file into the window. FireAxe Next extracts the VPKs from archives for you.

![Drag and drop VPK files and archives to import them](Images/vpk-import.gif)

## What's different from the original FireAxe?

| Feature | Original FireAxe | FireAxe Next |
| --- | --- | --- |
| Interface | Classic layout | Redesigned tiles and details, light/dark themes |
| Local import | VPK drag and drop was requested | Drop VPKs or ZIP, RAR and 7z archives |
| Workshop updates | Update rules | Review updates together: update all, later, or skip this version |
| Push feedback | Dismiss the success dialog | Manual Push offers preview and rollback. Optional Auto Push groups rapid enable and disable actions |
| Filtering & batch controls | No quick filter bar or batch panel | Quick filter bar, live match counts, and multi-select batch panel (state, priority, tags, move, conflict ignore, etc.) |
| Dependencies & conflicts | Basic conflict listing | Workshop dependency checks, bidirectional dependency tree, VPK conflict ignore rules and content comparison, duplicate detection, and resource usage analysis |
| Proxy & app updates | No hot-swappable proxy or in-app updater | Hot-swappable proxies with 3-way tests, verified in-app updates (optional mirrors), and announcements |

Groups, references, priorities, and VPK conflict detection carry over from the original. See [Migrating from FireAxe](#migrating-from-fireaxe) if you already have a library.

Upstream discussions: [VPK drag and drop #36](https://github.com/ktxiaok/FireAxe/issues/36) · [Workshop updates #52](https://github.com/ktxiaok/FireAxe/issues/52) · [Push success #46](https://github.com/ktxiaok/FireAxe/issues/46)

## Download and install

1. Open [GitHub Releases](https://github.com/HadwinOFE/Fireaxe-Next/releases/latest). Under **Assets**, download `FireAxe-Next-<version>-win-x64.zip` and its matching `.zip.sha256`. The **Source code** downloads are not the Windows app.
2. Verify the archive, extract it, and run `FireAxeNext.exe`.

<details>
<summary>How do I verify the download? What if SmartScreen appears?</summary>

The release is not code-signed, so Windows may show a SmartScreen warning. Check that the download came from this project's GitHub Releases. In PowerShell, run the following in your download folder, replacing the filename with the one you downloaded:

```powershell
Get-FileHash .\FireAxe-Next-0.8.8-win-x64.zip -Algorithm SHA256
```

Compare the full hash with the first value in the matching `.zip.sha256` file, ignoring case. Do not run the app if the values differ. A matching checksum verifies the download against the published hash; it does not establish publisher identity.

</details>

Since v0.8.7, the app can download updates, verify SHA-256 checksums, replace the executable, and restart. In v0.8.8, downloads can continue in the background. Reopen the update window to check progress or restart when ready. GitHub build provenance attestations are available for stable release ZIPs.

**System requirements:** Windows x64. We recommend a supported Windows 11 release. If you use Windows 10, check [Microsoft's .NET 10 compatibility list](https://learn.microsoft.com/en-us/dotnet/core/install/windows). Windows 7 and 8.1 are not supported. Push needs write access to `left4dead2/addons` and `left4dead2/addonlist.txt`, plus permission to create symbolic links. NTFS is recommended. If link creation is blocked, follow the prompt to enable [Windows Developer Mode](https://learn.microsoft.com/en-us/windows/advanced-settings/developer-mode) or restart as administrator and try Push again.

## Quick start

1. **Create a mod library.** Use a separate folder, such as `D:\L4D2-Mods`. Do not use the game's `left4dead2/addons` folder as your library.
2. **Open the library and set the game path.** Pick the library under **File → Open Directory**, then set the L4D2 path in **File → Settings**.
3. **Add mods.** Drag a `.vpk`, `.zip`, `.rar`, or `.7z` from File Explorer into the app. If a ZIP filename has several possible encodings, choose the one that displays the correct path in the preview. To add a Workshop item, right-click and choose **New → Workshop Addon**, then paste its link or ID.
4. **Enable and push.** Enable the mods and their parent groups, then click **Push** or press `Ctrl+P` in the main window. Review and confirm the changes in the preview, which is on by default. If the game is already running, open its **Add-ons** menu to refresh the list.

### Sync after enabling or disabling mods

Manual Push is the default. Review and push any outstanding changes before turning on **Auto Push** under **File → Settings**. When you enable or disable mods, groups or dependencies, FireAxe waits after your last action and deploys the combined changes. The recommended default is 2000 ms. To change it, enter a value from 200 to 5000 ms and click **Apply** or press Enter. Reversing all changes during the wait leaves the game directory untouched.

- **Pause or resume.** The circular arrows on the purple Push button rotate slowly while the main window has focus. Click the arrows to pause or the pause icon to resume. An active deployment finishes safely. While paused, pending changes turn the button orange.
- **Push now.** Click **Push** or press `Ctrl+P` to apply verified enable and disable changes immediately. A one-time push while paused leaves Auto Push paused. If nothing has changed, you still get a message even when success notifications are off. Auto Push notifications show the changes, total deployed mods and combined size.
- **Handle other changes.** Imports, renames, priority edits and background downloads never start a push. If a file is missing, download it and explicitly resume. For other pending changes, turn off Auto Push and review the deployment manually.

Deployment preview and manual rollback are unavailable while Auto Push is on, even when paused. Turning it off restores your preview preference and lets you roll back the latest deployment if a valid snapshot exists. A synced status refers to the files on disk. A running game may still need an in-game refresh.

## Three ways to use it

### Keep different setups ready to play

Group campaigns, weapon skins, and just-for-fun mods separately. Switch groups while keeping your individual selections, or reference an existing mod from another group without keeping a second copy. Push links the chosen files into the game rather than copying your whole library. Use the quick filter bar to find mods, then select several and use the batch panel to enable or disable them, change priorities, edit tags, or move them together.

### Fill in missing map parts and update on your schedule

FireAxe Next checks dependencies declared by the Workshop author. It reuses parts already in your library and downloads missing ones after you confirm. If the author didn't declare a part, add it manually. You can also convert a downloaded Workshop item to a local mod. Use the bidirectional Mod Dependency Tree to inspect required dependencies and dependents, locate linked mods, or clean up broken dependencies.

### Check for conflicts before launching

The VPK conflict list flags files that share the same path across mods. Check for identical content in bulk or select two entries to compare text side by side. Filter by file category, then mark a mod as preferred or disable it directly in the list. For expected conflicts, ignore an entire mod or define global path rules with wildcards.

<details>
<summary>See the download list and VPK conflict list</summary>

![Main window and download list](Images/MainWindowAndDownloadListWindow.png)

![VPK conflict list](Images/VpkConflictListWindow.png)

</details>

## Migrating from FireAxe

FireAxe Next builds on [ktxiaok's FireAxe](https://github.com/ktxiaok/FireAxe). It uses the same `.addonroot` library format. When you upgrade from the original FireAxe or FireAxe Next v0.8.6 or earlier, Next checks for `Documents\FireAxe Next\Settings.json` at startup. If it is missing, Next automatically copies `Settings.json` and VPK conflict ignore lists from `Documents\FireAxe` to `Documents\FireAxe Next`, leaving the original directory untouched. DPAPI-encrypted Steam API keys and proxy passwords carry over on the same PC under the same Windows account.

Close the original before launching Next; in most cases your existing library can be opened directly. **Back up the whole library and settings before saving with Next for the first time.** Do not manage the same library from both versions at the same time; use your backup if you switch back.

## FAQ

<details>
<summary>Do I need to unsubscribe from Steam Workshop items?</summary>

FireAxe Next does not unsubscribe for you. Use the Workshop VPK finder under **Tools** to bring subscribed items into your library. Once you've confirmed the import, you can unsubscribe in Steam so the game doesn't load both copies.

</details>

<details>
<summary>Why aren't my mods showing up after Push?</summary>

Check that the mod and every parent group are enabled, and that Push completed without errors. If the game was running, refresh the **Add-ons** list in-game. If Push failed, check the game path, directory access, and symbolic link support. The log is available under **Help → Open Log Directory**.

</details>

<details>
<summary>How do I share a setup or move my library?</summary>

An exported `.addonroot` contains your mod list and group settings, **not the VPK files**. The recipient needs to obtain those files separately. To move your own library, copy the whole folder, including `.addonroot` and the mod files.

</details>

<details>
<summary>Can I undo a deletion?</summary>

Regular deletion sends files to the Windows Recycle Bin. After confirming permanent deletion with **Shift+Delete**, you have eight seconds to click **Undo**. Letting the countdown expire, dismissing the notice, switching libraries, or quitting commits the deletion. A permanent deletion started in a mod picker also commits when the picker closes.

</details>

<details>
<summary>What if Steam Workshop or GitHub is slow or unreachable?</summary>

In Settings, switch between a direct connection, the system proxy, or a custom HTTP proxy with optional authentication without restarting. The connection test shows separate rows for the Steam API, preview CDN, and mod file CDN. You can also run `FireAxeNext.exe --diagnose-routes` to diagnose connection problems.

Workshop features contact Steam by default. If the public API misses unlisted items, enable anonymous Steam queries (SteamKit2) in Settings. No personal Steam account or API key is required. You can also enable a third-party metadata source that receives only Workshop item IDs. Both options are off by default. Mod files still download only from official Steam CDNs. For GitHub downloads, choose a direct connection, `gh-proxy.com`, `ghfast.top`, or a custom HTTPS mirror prefix.

</details>

<details>
<summary>Do I need a Steam API key? Are logs uploaded?</summary>

A key is optional. Windows DPAPI encrypts your Steam API key and proxy password locally. Workshop link detection runs locally and never uploads clipboard contents. The app does not collect usage telemetry or upload logs automatically. Logs are stored under `Documents\FireAxe Next\Logs`.

At startup, the app quietly checks GitHub Releases for updates and fetches announcements from a public GitHub Gist. You can disable these checks in Settings and still check for updates and announcements manually from the Help menu. Even with an optional GitHub download mirror, the app fetches release metadata and SHA-256 checksums from official GitHub sources first. It uses a mirror checksum only if the official source is unreachable and you explicitly confirm.

</details>

## Feedback and contributing

- [Open an issue](https://github.com/HadwinOFE/Fireaxe-Next/issues) with your app version, Windows version, steps to reproduce, and a redacted log excerpt.
- [Report vulnerabilities privately](SECURITY.md). See the [contributing guide](CONTRIBUTING.md) for development setup.
- Thanks to ktxiaok and the contributors to [the original FireAxe](https://github.com/ktxiaok/FireAxe). FireAxe Next is released under the [Apache 2.0 License](LICENSE); see [NOTICE](NOTICE) for third-party acknowledgments.
