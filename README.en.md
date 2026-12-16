# FireAxe Next

**A Windows mod manager for Left 4 Dead 2.** FireAxe Next builds on the original FireAxe with a redesigned interface, drag-and-drop import for local VPKs and archives, and a Workshop update summary that lets you update everything, come back later, or skip a specific version.

**[Download the latest release (Windows x64)](https://github.com/HadwinOFE/Fireaxe-Next/releases/latest)** · [Quick start](#quick-start) · [简体中文](README.md)

![Windows x64](https://img.shields.io/badge/Windows-x64-8CA7FF?labelColor=101725) [![Latest release](https://img.shields.io/github/v/release/HadwinOFE/Fireaxe-Next?label=Release&color=68E0CB&labelColor=101725)](https://github.com/HadwinOFE/Fireaxe-Next/releases/latest) [![CI](https://github.com/HadwinOFE/Fireaxe-Next/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/HadwinOFE/Fireaxe-Next/actions/workflows/ci.yml) ![.NET 10.0](https://img.shields.io/badge/.NET-10.0-512BD4?labelColor=101725) ![Avalonia 12.1.6](https://img.shields.io/badge/Avalonia-12.1.6-8CA7FF?labelColor=101725)

Extract and run. No separate .NET installation is required. Starting with v0.8.5, the app no longer requests administrator privileges at launch.

![FireAxe Next main window](Images/MainWindow.png)

## Download and install

1. Open [GitHub Releases](https://github.com/HadwinOFE/Fireaxe-Next/releases/latest). Under **Assets**, download `FireAxe-Next-<version>-win-x64.zip` and its matching `.zip.sha256`. The **Source code** downloads are not the Windows app.
2. Verify the archive, extract it, and run `FireAxeNext.exe`.

<details>
<summary>How do I verify the download? What if SmartScreen appears?</summary>

The release is not code-signed, so Windows may show a SmartScreen warning. Check that the download came from this project's GitHub Releases. In PowerShell, run the following in your download folder, replacing the filename with the one you downloaded:

```powershell
Get-FileHash .\FireAxe-Next-0.8.5-win-x64.zip -Algorithm SHA256
```

Compare the full hash with the first value in the matching `.zip.sha256` file, ignoring case. Do not run the app if the values differ. A matching checksum verifies the download against the published hash; it does not establish publisher identity.

</details>

**System requirements:** Windows x64. We recommend a supported Windows 11 release. If you use Windows 10, check [Microsoft's .NET 10 compatibility list](https://learn.microsoft.com/en-us/dotnet/core/install/windows). Windows 7 and 8.1 are not supported. Push needs write access to `left4dead2/addons` and `left4dead2/addonlist.txt`, plus permission to create symbolic links. NTFS is recommended. If link creation is blocked, follow the prompt to enable [Windows Developer Mode](https://learn.microsoft.com/en-us/windows/advanced-settings/developer-mode) or restart as administrator and try Push again.

## Quick start

1. **Create a mod library.** Use a separate folder, such as `D:\L4D2-Mods`. Do not use the game's `left4dead2/addons` folder as your library.
2. **Open the library and set the game path.** Pick the library under **File → Open Directory**, then set the L4D2 path in **File → Settings**.
3. **Add mods.** Drag a `.vpk`, `.zip`, `.rar`, or `.7z` from File Explorer into the app. To add a Workshop item, right-click and choose **New → Workshop Addon**, then paste its link or ID.
4. **Enable and push.** Enable the mods and their parent groups, then click **Push**. If the game is already running, open its **Add-ons** menu to refresh the list.

![Drag and drop VPK files and archives to import them](Images/vpk-import.gif)

## What's different from the original FireAxe?

| Feature | Original FireAxe | FireAxe Next |
| --- | --- | --- |
| Interface | A simple management interface | Redesigned tiles and properties panel, with light and dark themes and optional animations |
| Local import | Dragging in VPK files was requested in [upstream #36](https://github.com/ktxiaok/FireAxe/issues/36) | Drop VPKs directly into the app, or extract VPKs from ZIP, RAR, and 7z archives |
| Steam Workshop mod updates | Existing Workshop update rules; users requested a summary and more control in [upstream #52](https://github.com/ktxiaok/FireAxe/issues/52) | See available updates in one place, update all, come back later, or skip that version |
| Push feedback | The success dialog had to be dismissed manually ([upstream #46](https://github.com/ktxiaok/FireAxe/issues/46)) | A success notification shows the file count and total size; partial failures still show details |

Groups, references, priorities, and VPK conflict detection carry over from the original. See [Migrating from FireAxe](#migrating-from-fireaxe) if you already have a library.

## Three ways to use it

### Keep different setups ready to play

Group campaigns, weapon skins, and just-for-fun mods separately. Switch groups while keeping your individual selections, or reference an existing mod from another group without keeping a second copy. Push links the chosen files into the game rather than copying your whole library.

### Fill in missing map parts and update on your schedule

FireAxe Next checks dependencies declared by the Workshop author. It reuses parts already in your library and downloads missing ones after you confirm. If the author didn't declare a part, add it manually. You can also convert a downloaded Workshop item to a local mod.

### Check for conflicts before launching

The VPK conflict list flags files that share the same name across mods. Use it to see what may override what, then adjust mod or group priorities before pushing.

<details>
<summary>See the download list and VPK conflict list</summary>

![Main window and download list](Images/MainWindowAndDownloadListWindow.png)

![VPK conflict list](Images/VpkConflictListWindow.png)

</details>

## Migrating from FireAxe

FireAxe Next builds on [ktxiaok's FireAxe](https://github.com/ktxiaok/FireAxe). It uses the same `.addonroot` library format and `FireAxe/Settings.json` location under Documents. Close the original before launching Next; in most cases your existing library can be opened directly. **Back up the whole library and settings before saving with Next for the first time.** Do not manage the same library from both versions at the same time; use your backup if you switch back.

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
<summary>Do I need a Steam API key? Are logs uploaded?</summary>

A key is optional. The Steam API key and proxy password are encrypted locally using Windows DPAPI. Workshop features contact Steam, and the app checks GitHub for FireAxe Next releases. The app does not collect usage telemetry or upload logs automatically. Logs are stored under `FireAxe/Logs` in Documents.

</details>

## Feedback and contributing

- [Open an issue](https://github.com/HadwinOFE/Fireaxe-Next/issues) with your app version, Windows version, steps to reproduce, and a redacted log excerpt.
- [Report vulnerabilities privately](SECURITY.md). See the [contributing guide](CONTRIBUTING.md) for development setup.
- Thanks to ktxiaok and the contributors to [the original FireAxe](https://github.com/ktxiaok/FireAxe). FireAxe Next is released under the [Apache 2.0 License](LICENSE); see [NOTICE](NOTICE) for third-party acknowledgments.
